using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// تأمین‌کننده و سفارش خرید (فاز A خرید و تأمین‌کنندگان؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md). منطق اینجا می‌ماند تا هم
// نقطه‌های پایانی نازک بمانند و هم تست‌ها مستقیم صدا بزنند. قاعده‌ی قطعی:
// هیچ عملیات این سرویس موجودی انبار را تغییر نمی‌دهد؛ رسید فاز B تنها
// راه ورود موجودی خرید است.

public enum PurchasingStatus { Created, Ok, Replayed, NotFound, BadRequest, Conflict, Forbidden }

// تنظیمات خرید از پیکربندی (Program.cs اعتبارسنجی می‌کند):
// Purchasing:TaxRatePercent پیش‌فرض ۱۰،
// Purchasing:DefaultPaymentTermsDays پیش‌فرض ۳۰،
// Purchasing:InvoicePriceTolerancePercent پیش‌فرض ۲ (تلرانس مغایرت بهای
// فاکتور خرید نسبت به سفارش در تطبیق سه‌جانبه‌ی فاز B).
public record PurchasingSettings(
    decimal TaxRatePercent = 10m,
    int DefaultPaymentTermsDays = 30,
    decimal InvoicePriceTolerancePercent = 2m);

public record SupplierRequest(
    string? Code, string? Name, string? ContactName = null,
    string? Phone = null, string? Email = null, string? City = null,
    string? Address = null, string? TaxId = null, string? EconomicCode = null,
    int? PaymentTermsDays = null, string? Notes = null, bool IsActive = true,
    string? IdempotencyKey = null);

public record SupplierResult(
    PurchasingStatus Status, Supplier? Supplier = null, string? Error = null);

public record PurchaseOrderLineRequest(
    int ProductId, decimal Quantity, string? Unit = null,
    decimal UnitCost = 0, decimal DiscountPercent = 0);

public record PurchaseOrderRequest(
    int SupplierId, int? WarehouseId,
    IReadOnlyList<PurchaseOrderLineRequest>? Lines,
    DateOnly? ExpectedDeliveryDate = null,
    decimal OrderDiscountPercent = 0, decimal OrderDiscountAmount = 0,
    string? Notes = null, string? IdempotencyKey = null);

public record PurchaseOrderActionRequest(
    string? Reason = null, string? IdempotencyKey = null);

public record PurchaseOrderResult(
    PurchasingStatus Status, PurchaseOrder? Order = null, string? Error = null);

public static class PurchasingService
{
    public const int MaxPaymentTermsDays = 365;

    // فضای نام قفل مشاوره‌ای سفارش خرید (جدا از قفل‌های انبار/سفارش فروش/
    // مشتری/ممیزی) تا تأیید/لغو/تکمیل هم‌زمان یک سند سریالی شود.
    private const int PurchaseOrderLockNamespace = 727004;

    internal static decimal Money(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    internal static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static PurchaseOrderResult Bad(string error) =>
        new(PurchasingStatus.BadRequest, Error: error);

    private static PurchaseOrderResult Conflict(
        string error, PurchaseOrder? order = null) =>
        new(PurchasingStatus.Conflict, order, error);

    private static string InvalidTransition(PurchaseOrder order, string action)
    {
        var allowed = PurchaseOrderStatuses.AllowedTransitions(order.Status);
        var allowedText = allowed.Length == 0
            ? "هیچ گذاری از این وضعیت مجاز نیست"
            : "گذارهای مجاز: " + string.Join("، ",
                allowed.Select(PurchaseOrderStatuses.Label));
        return $"سفارش خرید {order.OrderNumber} در وضعیت «{PurchaseOrderStatuses.Label(order.Status)}» است و {action} روی آن ممکن نیست؛ {allowedText}.";
    }

    // رسید خرید فاز B هم زیر همین قفل سفارش انجام می‌شود تا رسیدهای
    // هم‌زمان روی یک سفارش سریالی شوند و بیش‌دریافت از مسابقه درنیاید.
    internal static async Task LockOrderAsync(
        HasebDbContext db, int orderId, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { PurchaseOrderLockNamespace, orderId }, ct);
    }

    // ---- تأمین‌کننده ----

    private static string? ValidateSupplier(SupplierRequest input, int defaultTermsDays)
    {
        var code = Trimmed(input.Code);
        var name = Trimmed(input.Name);
        if (code is null || code.Length > 50)
            return "کد تأمین‌کننده الزامی است و حداکثر ۵۰ نویسه می‌تواند باشد.";
        if (name is null || name.Length > 200)
            return "نام تأمین‌کننده الزامی است و حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.ContactName)?.Length ?? 0) > 200)
            return "نام رابط تأمین‌کننده حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        var phone = Trimmed(input.Phone);
        if (phone is not null && (phone.Length > 30
            || phone.Any(ch => !(char.IsDigit(ch) || ch is '+' or '-' or ' ' or '(' or ')'))))
            return "شماره تماس تأمین‌کننده معتبر نیست؛ فقط رقم و نویسه‌های + - ( ) و فاصله مجاز است.";
        var email = Trimmed(input.Email);
        if (email is not null && (email.Length > 200
            || !email.Contains('@') || email.StartsWith('@') || email.EndsWith('@')
            || email.Any(char.IsWhiteSpace)))
            return "ایمیل تأمین‌کننده معتبر نیست.";
        if ((Trimmed(input.City)?.Length ?? 0) > 100)
            return "نام شهر حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.Address)?.Length ?? 0) > 500)
            return "نشانی تأمین‌کننده حداکثر ۵۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.TaxId)?.Length ?? 0) > 50)
            return "شناسه‌ی مالیاتی حداکثر ۵۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.EconomicCode)?.Length ?? 0) > 50)
            return "کد اقتصادی حداکثر ۵۰ نویسه می‌تواند باشد.";
        var terms = input.PaymentTermsDays ?? defaultTermsDays;
        if (terms is < 0 or > MaxPaymentTermsDays)
            return "مهلت پرداخت باید بین ۰ تا ۳۶۵ روز باشد.";
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return "یادداشت تأمین‌کننده حداکثر ۱۰۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.IdempotencyKey)?.Length ?? 0) > 100)
            return "کلید Idempotency حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        return null;
    }

    private static void ApplySupplier(
        Supplier supplier, SupplierRequest input, int defaultTermsDays)
    {
        supplier.Code = input.Code!.Trim();
        supplier.Name = input.Name!.Trim();
        supplier.ContactName = Trimmed(input.ContactName);
        supplier.Phone = Trimmed(input.Phone);
        supplier.Email = Trimmed(input.Email);
        supplier.City = Trimmed(input.City);
        supplier.Address = Trimmed(input.Address);
        supplier.TaxId = Trimmed(input.TaxId);
        supplier.EconomicCode = Trimmed(input.EconomicCode);
        supplier.PaymentTermsDays = input.PaymentTermsDays ?? defaultTermsDays;
        supplier.Notes = Trimmed(input.Notes);
        supplier.IsActive = input.IsActive;
        supplier.UpdatedAt = DateTime.UtcNow;
    }

    public static async Task<SupplierResult> CreateSupplierAsync(
        HasebDbContext db, SupplierRequest input, int defaultTermsDays = 30,
        CancellationToken ct = default)
    {
        var error = ValidateSupplier(input, defaultTermsDays);
        if (error is not null)
            return new SupplierResult(PurchasingStatus.BadRequest, Error: error);

        var idempotencyKey = Trimmed(input.IdempotencyKey);
        if (idempotencyKey is not null)
        {
            var existing = await db.Suppliers.AsNoTracking()
                .SingleOrDefaultAsync(s => s.IdempotencyKey == idempotencyKey, ct);
            if (existing is not null)
                return new SupplierResult(PurchasingStatus.Replayed, existing);
        }

        var main = await InventoryService.EnsureDefaultWarehouseAsync(db, ct);
        var code = input.Code!.Trim();
        if (await db.Suppliers.AnyAsync(
                s => s.BranchId == main.BranchId && s.Code == code, ct))
            return new SupplierResult(PurchasingStatus.Conflict,
                Error: "کد تأمین‌کننده در این شعبه تکراری است.");

        var now = DateTime.UtcNow;
        var supplier = new Supplier
        {
            BranchId = main.BranchId,
            CreatedAt = now,
            IdempotencyKey = idempotencyKey
        };
        ApplySupplier(supplier, input, defaultTermsDays);
        db.Suppliers.Add(supplier);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // مسابقه‌ی هم‌زمانی روی کد یکتا یا کلید Idempotency.
            db.ChangeTracker.Clear();
            if (idempotencyKey is not null)
            {
                var replay = await db.Suppliers.AsNoTracking()
                    .SingleOrDefaultAsync(s => s.IdempotencyKey == idempotencyKey, ct);
                if (replay is not null)
                    return new SupplierResult(PurchasingStatus.Replayed, replay);
            }
            return new SupplierResult(PurchasingStatus.Conflict,
                Error: "کد تأمین‌کننده در این شعبه تکراری است.");
        }
        return new SupplierResult(PurchasingStatus.Created, supplier);
    }

    public static async Task<SupplierResult> UpdateSupplierAsync(
        HasebDbContext db, int id, SupplierRequest input,
        int defaultTermsDays = 30, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (supplier is null)
            return new SupplierResult(PurchasingStatus.NotFound,
                Error: "تأمین‌کننده پیدا نشد.");
        var error = ValidateSupplier(input, defaultTermsDays);
        if (error is not null)
            return new SupplierResult(PurchasingStatus.BadRequest, Error: error);

        var code = input.Code!.Trim();
        if (await db.Suppliers.AnyAsync(
                s => s.BranchId == supplier.BranchId && s.Code == code && s.Id != id, ct))
            return new SupplierResult(PurchasingStatus.Conflict,
                Error: "کد تأمین‌کننده در این شعبه تکراری است.");

        // مهلت پرداختِ نفرستاده در ویرایش، مقدار فعلی را نگه می‌دارد و به
        // پیش‌فرض تنظیمات برنمی‌گردد.
        ApplySupplier(supplier, input,
            input.PaymentTermsDays ?? supplier.PaymentTermsDays);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new SupplierResult(PurchasingStatus.Conflict,
                Error: "کد تأمین‌کننده در این شعبه تکراری است.");
        }
        return new SupplierResult(PurchasingStatus.Ok, supplier);
    }

    public static async Task<SupplierResult> SetSupplierActiveAsync(
        HasebDbContext db, int id, bool isActive, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (supplier is null)
            return new SupplierResult(PurchasingStatus.NotFound,
                Error: "تأمین‌کننده پیدا نشد.");
        supplier.IsActive = isActive;
        supplier.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return new SupplierResult(PurchasingStatus.Ok, supplier);
    }

    // تأمین‌کننده‌ی دارای سابقه‌ی خرید (سفارش خرید یا بچ) حذف فیزیکی نمی‌شود
    // و باید غیرفعال شود تا تاریخچه‌ی خرید حفظ شود.
    public static async Task<SupplierResult> DeleteSupplierAsync(
        HasebDbContext db, int id, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (supplier is null)
            return new SupplierResult(PurchasingStatus.NotFound,
                Error: "تأمین‌کننده پیدا نشد.");
        if (await db.PurchaseOrders.AnyAsync(o => o.SupplierId == id, ct)
            || await db.StockBatches.AnyAsync(b => b.SupplierId == id, ct)
            || await db.PurchaseReceipts.AnyAsync(r => r.SupplierId == id, ct)
            || await db.PurchaseInvoices.AnyAsync(i => i.SupplierId == id, ct)
            || await db.SupplierPayments.AnyAsync(p => p.SupplierId == id, ct)
            || await db.PurchaseReturns.AnyAsync(r => r.SupplierId == id, ct))
            return new SupplierResult(PurchasingStatus.Conflict,
                Error: "این تأمین‌کننده سابقه‌ی خرید دارد و قابل حذف نیست؛ به‌جای حذف، تأمین‌کننده را غیرفعال کنید.");
        db.Suppliers.Remove(supplier);
        await db.SaveChangesAsync(ct);
        return new SupplierResult(PurchasingStatus.Ok);
    }

    // ---- سفارش خرید ----

    public static async Task<PurchaseOrder?> LoadOrderAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.PurchaseOrders
            .Include(o => o.Supplier)
            .Include(o => o.Warehouse)
            .Include(o => o.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id))
                .ThenInclude(l => l.Product)
            .SingleOrDefaultAsync(o => o.Id == id, ct);

    private record BuiltOrder(
        Supplier Supplier, Warehouse Warehouse, List<PurchaseOrderLine> Lines,
        decimal Subtotal, decimal LineDiscountTotal, decimal OrderDiscountTotal,
        decimal TaxTotal, decimal GrandTotal);

    private static async Task<(BuiltOrder? Built, PurchaseOrderResult? Error)> BuildAsync(
        HasebDbContext db, PurchaseOrderRequest input,
        PurchasingSettings settings, CancellationToken ct)
    {
        if (input.Lines is null || input.Lines.Count == 0)
            return (null, Bad("سفارش خرید دست‌کم یک ردیف کالا می‌خواهد."));
        if (input.OrderDiscountPercent is < 0 or > 100)
            return (null, Bad("درصد تخفیف کل سفارش خرید باید بین ۰ تا ۱۰۰ باشد."));
        if (input.OrderDiscountAmount < 0)
            return (null, Bad("مبلغ تخفیف کل سفارش خرید نمی‌تواند منفی باشد."));
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return (null, Bad("یادداشت سفارش خرید حداکثر ۱۰۰۰ نویسه می‌تواند باشد."));

        var supplier = await db.Suppliers.SingleOrDefaultAsync(
            s => s.Id == input.SupplierId, ct);
        if (supplier is null)
            return (null, new PurchaseOrderResult(PurchasingStatus.NotFound,
                Error: "تأمین‌کننده پیدا نشد."));
        if (!supplier.IsActive)
            return (null, Conflict(
                $"تأمین‌کننده‌ی «{supplier.Name}» غیرفعال است و سفارش خرید تازه نمی‌گیرد؛ اول تأمین‌کننده را فعال کنید."));

        var warehouse = await InventoryService.ResolveWarehouseAsync(
            db, input.WarehouseId, ct);
        if (warehouse is null)
            return (null, new PurchaseOrderResult(PurchasingStatus.NotFound,
                Error: "انبار مقصد سفارش خرید پیدا نشد."));
        if (!warehouse.IsActive)
            return (null, Bad("انبار مقصد سفارش خرید غیرفعال است."));
        if (warehouse.Type != WarehouseTypes.Main)
            return (null, Bad(
                "سفارش خرید فقط برای انبار اصلی ثبت می‌شود؛ مقصد رسید خرید قرنطینه یا انبار در راه نیست."));
        if (supplier.BranchId != warehouse.BranchId)
            return (null, Bad(
                "شعبه‌ی تأمین‌کننده با شعبه‌ی انبار مقصد یکی نیست؛ سفارش خرید بین‌شعبه‌ای ثبت نمی‌شود."));

        var lines = new List<PurchaseOrderLine>();
        var sort = 0;
        foreach (var item in input.Lines)
        {
            if (item.Quantity <= 0)
                return (null, Bad("مقدار هر ردیف سفارش خرید باید مثبت باشد."));
            if (item.UnitCost < 0)
                return (null, Bad("بهای واحد ردیف سفارش خرید نمی‌تواند منفی باشد."));
            if (item.DiscountPercent is < 0 or > 100)
                return (null, Bad("درصد تخفیف ردیف باید بین ۰ تا ۱۰۰ باشد."));

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == item.ProductId, ct);
            if (product is null)
                return (null, new PurchaseOrderResult(PurchasingStatus.NotFound,
                    Error: "کالای یکی از ردیف‌های سفارش خرید پیدا نشد."));
            if (!product.IsActive)
                return (null, Conflict(
                    $"کالای «{product.Name}» غیرفعال است و در سفارش خرید ثبت نمی‌شود."));

            var conversion = await InventoryService.ConvertToBaseAsync(
                db, product, item.Quantity, item.Unit, ct);
            if (conversion.Error is not null)
                return (null, Bad(conversion.Error));
            var factor = conversion.BaseQuantity / item.Quantity;

            // جمع خام با مقدار و بهای همان واحد واردشده است (مثلاً کارتن)؛
            // بهای واحد پایه برای بچ و ارزش‌گذاری فاز B نگه داشته می‌شود.
            var lineSubtotal = Money(item.Quantity * item.UnitCost);
            var lineDiscount = Money(lineSubtotal * item.DiscountPercent / 100m);
            lines.Add(new PurchaseOrderLine
            {
                ProductId = product.Id,
                Product = product,
                Quantity = item.Quantity,
                Unit = Trimmed(item.Unit) ?? product.Unit,
                ConversionFactorToBase = factor,
                BaseQuantity = conversion.BaseQuantity,
                UnitCost = item.UnitCost,
                BaseUnitCost = factor == 0
                    ? 0
                    : Math.Round(item.UnitCost / factor, 4,
                        MidpointRounding.AwayFromZero),
                DiscountPercent = item.DiscountPercent,
                // نرخ مالیات اختصاصی کالا (معاف = صفر) بر نرخ تنظیمات خرید مقدم است.
                TaxRatePercent = product.TaxRatePercent ?? settings.TaxRatePercent,
                LineSubtotal = lineSubtotal,
                LineDiscountAmount = lineDiscount,
                SortOrder = sort++
            });
        }

        // تخفیف کل روی جمع پس از تخفیف ردیف‌ها؛ سهم هر ردیف متناسب با
        // مبلغش تقسیم می‌شود و باقی‌مانده‌ی گردکردن به آخرین ردیف می‌رسد تا
        // جمع سند دقیقاً جمع ردیف‌ها باشد (همان قاعده‌ی سفارش فروش).
        var subtotal = lines.Sum(l => l.LineSubtotal);
        var lineDiscountTotal = lines.Sum(l => l.LineDiscountAmount);
        var afterLineDiscount = subtotal - lineDiscountTotal;
        var orderDiscountTotal = input.OrderDiscountAmount > 0
            ? Money(Math.Min(input.OrderDiscountAmount, afterLineDiscount))
            : Money(afterLineDiscount * input.OrderDiscountPercent / 100m);

        var allocated = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var lineBase = line.LineSubtotal - line.LineDiscountAmount;
            line.OrderDiscountAllocated = i == lines.Count - 1
                ? orderDiscountTotal - allocated
                : afterLineDiscount == 0
                    ? 0m
                    : Money(orderDiscountTotal * lineBase / afterLineDiscount);
            allocated += line.OrderDiscountAllocated;
            var taxable = lineBase - line.OrderDiscountAllocated;
            line.LineTaxAmount = Money(taxable * line.TaxRatePercent / 100m);
            line.LineTotal = taxable + line.LineTaxAmount;
        }

        return (new BuiltOrder(supplier, warehouse, lines, subtotal,
            lineDiscountTotal, orderDiscountTotal,
            lines.Sum(l => l.LineTaxAmount), lines.Sum(l => l.LineTotal)), null);
    }

    private static void ApplyBuilt(
        PurchaseOrder order, PurchaseOrderRequest input,
        PurchasingSettings settings, BuiltOrder built)
    {
        order.SupplierId = built.Supplier.Id;
        order.WarehouseId = built.Warehouse.Id;
        order.ExpectedDeliveryDate = input.ExpectedDeliveryDate;
        order.Notes = Trimmed(input.Notes);
        order.OrderDiscountPercent = input.OrderDiscountPercent;
        order.OrderDiscountAmount = input.OrderDiscountAmount;
        order.TaxRatePercent = settings.TaxRatePercent;
        order.PaymentTermsDays = built.Supplier.PaymentTermsDays;
        order.Subtotal = built.Subtotal;
        order.LineDiscountTotal = built.LineDiscountTotal;
        order.OrderDiscountTotal = built.OrderDiscountTotal;
        order.TaxTotal = built.TaxTotal;
        order.GrandTotal = built.GrandTotal;
        order.UpdatedAt = DateTime.UtcNow;
    }

    public static async Task<PurchaseOrderResult> CreateDraftAsync(
        HasebDbContext db, PurchaseOrderRequest input,
        PurchasingSettings settings, CancellationToken ct = default,
        ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (key is not null)
        {
            var replay = await db.PurchaseOrders.AsNoTracking()
                .SingleOrDefaultAsync(o => o.IdempotencyKey == key, ct);
            if (replay is not null)
                return new PurchaseOrderResult(PurchasingStatus.Replayed,
                    await LoadOrderAsync(db, replay.Id, ct));
        }

        var (built, error) = await BuildAsync(db, input, settings, ct);
        if (error is not null)
            return error;

        var now = DateTime.UtcNow;
        var order = new PurchaseOrder
        {
            Status = PurchaseOrderStatuses.Draft,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = actor?.UserId,
            IdempotencyKey = key,
            Lines = built!.Lines
        };
        ApplyBuilt(order, input, settings, built);
        db.PurchaseOrders.Add(order);
        try
        {
            await db.SaveChangesAsync(ct);
            // شماره‌ی سند از شناسه ساخته می‌شود تا یکتا و ترتیبی باشد.
            order.OrderNumber = $"PO-{order.Id:D6}";
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (key is not null)
        {
            db.ChangeTracker.Clear();
            var replay = await db.PurchaseOrders.AsNoTracking()
                .SingleOrDefaultAsync(o => o.IdempotencyKey == key, ct);
            if (replay is not null)
                return new PurchaseOrderResult(PurchasingStatus.Replayed,
                    await LoadOrderAsync(db, replay.Id, ct));
            throw;
        }
        return new PurchaseOrderResult(PurchasingStatus.Created,
            await LoadOrderAsync(db, order.Id, ct));
    }

    public static async Task<PurchaseOrderResult> UpdateDraftAsync(
        HasebDbContext db, int id, PurchaseOrderRequest input,
        PurchasingSettings settings, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(db, id, ct);
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new PurchaseOrderResult(PurchasingStatus.NotFound,
                Error: "سفارش خرید پیدا نشد.");
        if (order.Status != PurchaseOrderStatuses.Draft)
            return Conflict(
                $"فقط پیش‌نویس سفارش خرید قابل ویرایش است؛ {InvalidTransition(order, "ویرایش")}",
                order);

        var (built, error) = await BuildAsync(db, input, settings, ct);
        if (error is not null)
            return error;

        db.PurchaseOrderLines.RemoveRange(order.Lines);
        order.Lines = built!.Lines;
        ApplyBuilt(order, input, settings, built);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new PurchaseOrderResult(PurchasingStatus.Ok,
            await LoadOrderAsync(db, id, ct));
    }

    // تأیید تعهد خرید است، نه ورود کالا: موجودی، مانده و دفتر گردش در این
    // عملیات دست نمی‌خورند و فقط رسید فاز B موجودی را زیاد می‌کند.
    public static async Task<PurchaseOrderResult> ConfirmAsync(
        HasebDbContext db, int id, PurchaseOrderActionRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(db, id, ct);
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new PurchaseOrderResult(PurchasingStatus.NotFound,
                Error: "سفارش خرید پیدا نشد.");
        if (key is not null && order.ConfirmIdempotencyKey == key
            && order.Status != PurchaseOrderStatuses.Draft)
        {
            await tx.CommitAsync(ct);
            return new PurchaseOrderResult(PurchasingStatus.Replayed, order);
        }
        if (order.Status != PurchaseOrderStatuses.Draft)
            return Conflict(InvalidTransition(order, "تأیید"), order);

        // غیرفعال‌شدن تأمین‌کننده/انبار/کالا بعد از پیش‌نویس، تأیید را می‌بندد.
        if (order.Supplier is null || !order.Supplier.IsActive)
            return Conflict(
                "تأمین‌کننده‌ی این سفارش خرید غیرفعال است و تأیید ممکن نیست؛ اول تأمین‌کننده را فعال کنید.",
                order);
        if (order.Warehouse is null || !order.Warehouse.IsActive
            || order.Warehouse.Type != WarehouseTypes.Main)
            return Conflict(
                "انبار مقصد این سفارش خرید فعال و اصلی نیست و تأیید ممکن نیست.", order);
        var inactiveLine = order.Lines.FirstOrDefault(
            l => l.Product is null || !l.Product.IsActive);
        if (inactiveLine is not null)
            return Conflict(
                $"کالای «{inactiveLine.Product?.Name}» غیرفعال شده است و تأیید سفارش خرید ممکن نیست؛ پیش‌نویس را اصلاح کنید.",
                order);

        order.Status = PurchaseOrderStatuses.Confirmed;
        order.ConfirmedAt = DateTime.UtcNow;
        order.ConfirmedByUserId = actor?.UserId;
        order.ConfirmIdempotencyKey = key;
        order.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "purchase-orders.confirm", "PurchaseOrder", id.ToString(),
            afterJson: AuditService.Json(new
            {
                orderNumber = order.OrderNumber,
                supplierId = order.SupplierId,
                grandTotal = order.GrandTotal
            }), ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new PurchaseOrderResult(PurchasingStatus.Ok,
            await LoadOrderAsync(db, id, ct));
    }

    // لغو فقط پیش از هر رسید است؛ پس از شروع رسید (فاز B) راه درست بستن
    // باقی‌مانده با دلیل است، نه لغو سندی که بخشی از آن وارد انبار شده.
    public static async Task<PurchaseOrderResult> CancelAsync(
        HasebDbContext db, int id, PurchaseOrderActionRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = Trimmed(input.Reason);
        if ((reason?.Length ?? 0) > 500)
            return Bad("دلیل لغو سفارش خرید حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(db, id, ct);
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new PurchaseOrderResult(PurchasingStatus.NotFound,
                Error: "سفارش خرید پیدا نشد.");
        if (order.Status == PurchaseOrderStatuses.Cancelled
            && key is not null && order.CancelIdempotencyKey == key)
        {
            await tx.CommitAsync(ct);
            return new PurchaseOrderResult(PurchasingStatus.Replayed, order);
        }
        if (order.Status is not (PurchaseOrderStatuses.Draft
                or PurchaseOrderStatuses.Confirmed)
            || order.Lines.Any(l => l.ReceivedQuantity > 0))
            return Conflict(
                order.Lines.Any(l => l.ReceivedQuantity > 0)
                    ? "برای این سفارش خرید رسید ثبت شده است و لغو کامل ممکن نیست؛ باقی‌مانده را با دلیل ببندید."
                    : InvalidTransition(order, "لغو"),
                order);
        if (order.Status == PurchaseOrderStatuses.Confirmed && reason is null)
            return Bad("لغو سفارش خرید تأییدشده دلیل می‌خواهد.");

        order.Status = PurchaseOrderStatuses.Cancelled;
        order.CancelledAt = DateTime.UtcNow;
        order.CancelledByUserId = actor?.UserId;
        order.CancelReason = reason;
        order.CancelIdempotencyKey = key;
        order.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "purchase-orders.cancel", "PurchaseOrder", id.ToString(),
            afterJson: AuditService.Json(new
            {
                orderNumber = order.OrderNumber,
                grandTotal = order.GrandTotal
            }),
            reason: reason, ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new PurchaseOrderResult(PurchasingStatus.Ok,
            await LoadOrderAsync(db, id, ct));
    }

    // تکمیل اداری سفارش رسیدکامل، یا بستن صریح باقی‌مانده‌ی سفارش
    // نیمه‌دریافت با دلیل؛ مقدار نرسیده‌ی هر ردیف ثبت می‌شود تا هیچ ردیفی
    // بی‌تعیین‌تکلیف نماند.
    public static async Task<PurchaseOrderResult> CompleteAsync(
        HasebDbContext db, int id, PurchaseOrderActionRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = Trimmed(input.Reason);
        if ((reason?.Length ?? 0) > 500)
            return Bad("دلیل تکمیل سفارش خرید حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(db, id, ct);
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new PurchaseOrderResult(PurchasingStatus.NotFound,
                Error: "سفارش خرید پیدا نشد.");
        if (order.Status == PurchaseOrderStatuses.Completed
            && key is not null && order.CompleteIdempotencyKey == key)
        {
            await tx.CommitAsync(ct);
            return new PurchaseOrderResult(PurchasingStatus.Replayed, order);
        }
        if (order.Status is not (PurchaseOrderStatuses.PartiallyReceived
                or PurchaseOrderStatuses.Received))
            return Conflict(InvalidTransition(order, "تکمیل"), order);
        if (order.Status == PurchaseOrderStatuses.PartiallyReceived && reason is null)
            return Bad("بستن باقی‌مانده‌ی سفارش خرید نیمه‌دریافت دلیل می‌خواهد.");

        foreach (var line in order.Lines)
        {
            var remaining = line.BaseQuantity - line.ReceivedQuantity
                - line.RemainingCancelledQuantity;
            if (remaining > 0)
                line.RemainingCancelledQuantity += remaining;
        }
        order.Status = PurchaseOrderStatuses.Completed;
        order.CompletedAt = DateTime.UtcNow;
        order.CompletedByUserId = actor?.UserId;
        order.CompletionReason = reason;
        order.CompleteIdempotencyKey = key;
        order.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "purchase-orders.complete", "PurchaseOrder", id.ToString(),
            afterJson: AuditService.Json(new
            {
                orderNumber = order.OrderNumber,
                grandTotal = order.GrandTotal,
                remainingCancelledQuantity = order.Lines.Sum(
                    l => l.RemainingCancelledQuantity)
            }),
            reason: reason, ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new PurchaseOrderResult(PurchasingStatus.Ok,
            await LoadOrderAsync(db, id, ct));
    }
}
