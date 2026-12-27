using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// سفارش فروش و اتصال به رزرو موجودی (فاز B چرخه‌ی مشتری و سفارش؛ سند طراحی
// docs/design/customer-order-cycle-fa.md بخش‌های ۳ تا ۶). تأیید سفارش کنترل
// اعتبار و سقف تخفیف را زیر قفل مشتری انجام می‌دهد، بعد رزرو FEFO موجود را
// با ReferenceType=Order صدا می‌زند؛ کمبود موجودی سفارش را «تأییدشده بدون
// رزرو» نگه می‌دارد و رزرو نصفه‌ی بی‌صدا ساخته نمی‌شود.

public enum OrderResultStatus { Created, Ok, Replayed, NotFound, BadRequest, Conflict, Forbidden }

// تنظیمات فروش از پیکربندی (Program.cs اعتبارسنجی می‌کند):
// Sales:MaxDiscountPercent پیش‌فرض ۱۰، Sales:TaxRatePercent پیش‌فرض ۱۰.
public record SalesSettings(
    decimal MaxDiscountPercent = 10m,
    decimal TaxRatePercent = 10m,
    double ReservationLifetimeHours = 48);

public record OrderLineRequest(
    int ProductId, decimal Quantity, string? Unit = null,
    decimal? UnitPrice = null, decimal DiscountPercent = 0);

public record OrderRequest(
    int CustomerId, int? WarehouseId, IReadOnlyList<OrderLineRequest>? Lines,
    decimal OrderDiscountPercent = 0, decimal OrderDiscountAmount = 0,
    string? Notes = null, string? IdempotencyKey = null);

public record ConfirmOrderRequest(
    bool CreditApproved = false, string? CreditApprovalReason = null,
    bool DiscountApproved = false, string? DiscountApprovalReason = null,
    string? ApprovedBy = null, string? IdempotencyKey = null);

public record CancelOrderRequest(
    string? Reason = null, string? IdempotencyKey = null);

public record ReReserveOrderRequest(string? IdempotencyKey = null);

// کمبود موجودی یک کالا هنگام رزرو؛ برای نمایش دقیق به کاربر.
public record StockShortage(
    int ProductId, string ProductName, decimal NeededQuantity,
    decimal AvailableQuantity, string Unit);

public record OrderResult(
    OrderResultStatus Status, SalesOrder? Order = null, string? Error = null,
    IReadOnlyList<StockShortage>? Shortages = null,
    bool RequiresCreditApproval = false, bool RequiresDiscountApproval = false,
    decimal? CreditLimit = null, decimal? CreditExposure = null,
    decimal? MaxDiscountPercent = null);

public static class OrderService
{
    // فضای نام قفل‌های مشاوره‌ای سفارش/مشتری (جدا از قفل انبار+کالا).
    private const int OrderLockNamespace = 727002;
    private const int CustomerLockNamespace = 727003;

    // وضعیت‌هایی که در مواجهه‌ی اعتباری مشتری حساب می‌شوند: تأییدشده و هنوز
    // فاکتورنشده (فاز C با آمدن فاکتور این تعریف را دقیق‌تر می‌کند).
    public static readonly string[] ExposureStatuses =
    {
        SalesOrderStatuses.Confirmed, SalesOrderStatuses.Reserved,
        SalesOrderStatuses.Loaded, SalesOrderStatuses.PartiallyDelivered
    };

    private static decimal Money(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    // نمایش مبلغ/مقدار در پیام فارسی بدون صفرهای اضافی اعشار.
    private static string Fmt(decimal value) => value.ToString("0.##");

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static OrderResult Bad(string error) =>
        new(OrderResultStatus.BadRequest, Error: error);

    private static OrderResult Conflict(string error, SalesOrder? order = null) =>
        new(OrderResultStatus.Conflict, order, error);

    private static string InvalidTransition(SalesOrder order, string action)
    {
        var allowed = SalesOrderStatuses.AllowedTransitions(order.Status);
        var allowedText = allowed.Length == 0
            ? "هیچ گذاری از این وضعیت مجاز نیست"
            : "گذارهای مجاز: " + string.Join("، ",
                allowed.Select(SalesOrderStatuses.Label));
        return $"سفارش {order.OrderNumber} در وضعیت «{SalesOrderStatuses.Label(order.Status)}» است و {action} روی آن ممکن نیست؛ {allowedText}.";
    }

    public static async Task<SalesOrder?> LoadOrderAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.SalesOrders
            .Include(o => o.Customer)
            .Include(o => o.Warehouse)
            .Include(o => o.Reservation)
            .Include(o => o.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id))
                .ThenInclude(l => l.Product)
            .SingleOrDefaultAsync(o => o.Id == id, ct);

    private static async Task LockAsync(
        HasebDbContext db, int ns, int key, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { ns, key }, ct);
    }

    // مواجهه‌ی فاکتورنشده (فاز C): از هر سفارش تأییدشده فقط بخش هنوز
    // فاکتورنشده حساب می‌شود تا با صدور فاکتور تحویل، همان مبلغ از مواجهه‌ی
    // سفارش به مانده‌ی فاکتور منتقل شود و دوبار شمرده نشود. سفارش تکمیل‌شده
    // باقی‌مانده‌ی فاکتورنشده ندارد (لغو باقی‌مانده با سند تکمیل است).
    public static async Task<decimal> UninvoicedExposureAsync(
        HasebDbContext db, int customerId, int? exceptOrderId = null,
        CancellationToken ct = default)
    {
        var orders = await db.SalesOrders.AsNoTracking()
            .Where(o => o.CustomerId == customerId
                && o.Status != SalesOrderStatuses.Draft
                && o.Status != SalesOrderStatuses.Cancelled
                && o.Status != SalesOrderStatuses.Completed
                && (exceptOrderId == null || o.Id != exceptOrderId))
            .Select(o => new { o.Id, o.GrandTotal })
            .ToListAsync(ct);
        if (orders.Count == 0)
            return 0m;
        var invoiced = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId)
            .GroupBy(i => i.SalesOrderId)
            .Select(g => new { OrderId = g.Key, Total = g.Sum(i => i.GrandTotal) })
            .ToDictionaryAsync(g => g.OrderId, g => g.Total, ct);
        return orders.Sum(o => Math.Max(0m,
            o.GrandTotal - invoiced.GetValueOrDefault(o.Id)));
    }

    public static Task<decimal> ConfirmedExposureAsync(
        HasebDbContext db, int customerId, int? exceptOrderId = null,
        CancellationToken ct = default) =>
        UninvoicedExposureAsync(db, customerId, exceptOrderId, ct);

    // مانده‌ی بدهی مشتری از اسناد مالی: فاکتورها − بستانکاری مرجوعی
    // تأییدشده − دریافت‌های برگشت‌نخورده (سند طراحی بخش ۷).
    public static async Task<decimal> ReceivablesAsync(
        HasebDbContext db, int customerId, CancellationToken ct = default)
    {
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId)
            .SumAsync(i => (decimal?)i.GrandTotal, ct) ?? 0m;
        var credits = await db.SalesReturns.AsNoTracking()
            .Where(r => r.CustomerId == customerId
                && r.Status == SalesReturnStatuses.Approved)
            .SumAsync(r => (decimal?)r.CreditAmount, ct) ?? 0m;
        var payments = await db.CustomerPayments.AsNoTracking()
            .Where(p => p.CustomerId == customerId && !p.IsReversed)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        return invoices - credits - payments;
    }

    // فاکتور سررسیدگذشته‌ی تسویه‌نشده (سند طراحی بخش ۴): سفارش اعتباری
    // تازه برای چنین مشتری‌ای تأیید مدیر می‌خواهد.
    public static async Task<bool> HasOverdueInvoiceAsync(
        HasebDbContext db, int customerId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var overdueInvoices = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId && i.DueDate < now)
            .Select(i => new { i.Id, i.GrandTotal })
            .ToListAsync(ct);
        if (overdueInvoices.Count == 0)
            return false;
        var ids = overdueInvoices.Select(i => i.Id).ToList();
        var paid = await FulfillmentService.InvoicePaidAmountsAsync(db, ids, ct);
        return overdueInvoices.Any(i => i.GrandTotal - paid[i.Id] > 0);
    }

    // ---- ساخت و ویرایش پیش‌نویس ----

    private record BuiltOrder(
        Customer Customer, Warehouse Warehouse, List<SalesOrderLine> Lines,
        decimal Subtotal, decimal LineDiscountTotal, decimal OrderDiscountTotal,
        decimal TaxTotal, decimal GrandTotal);

    private static async Task<(BuiltOrder? Built, OrderResult? Error)> BuildAsync(
        HasebDbContext db, OrderRequest input, SalesSettings settings,
        CancellationToken ct)
    {
        if (input.Lines is null || input.Lines.Count == 0)
            return (null, Bad("سفارش دست‌کم یک ردیف کالا می‌خواهد."));
        if (input.OrderDiscountPercent is < 0 or > 100)
            return (null, Bad("درصد تخفیف کل سفارش باید بین ۰ تا ۱۰۰ باشد."));
        if (input.OrderDiscountAmount < 0)
            return (null, Bad("مبلغ تخفیف کل سفارش نمی‌تواند منفی باشد."));
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return (null, Bad("یادداشت سفارش حداکثر ۱۰۰۰ نویسه می‌تواند باشد."));

        var customer = await db.Customers.SingleOrDefaultAsync(
            c => c.Id == input.CustomerId, ct);
        if (customer is null)
            return (null, new OrderResult(OrderResultStatus.NotFound,
                Error: "مشتری پیدا نشد."));
        if (!customer.IsActive)
            return (null, Conflict(
                $"مشتری «{customer.Name}» غیرفعال است و سفارش تازه نمی‌گیرد؛ اول مشتری را فعال کنید."));

        var warehouse = await InventoryService.ResolveWarehouseAsync(
            db, input.WarehouseId, ct);
        if (warehouse is null)
            return (null, new OrderResult(OrderResultStatus.NotFound,
                Error: "انبار مبدأ سفارش پیدا نشد."));
        if (!warehouse.IsActive)
            return (null, Bad("انبار مبدأ سفارش غیرفعال است."));
        if (warehouse.Type != WarehouseTypes.Main)
            return (null, Bad(
                "سفارش فقط از انبار اصلی ثبت می‌شود؛ موجودی قرنطینه و در راه قابل فروش نیست."));
        if (customer.BranchId != warehouse.BranchId)
            return (null, Bad(
                "شعبه‌ی مشتری با شعبه‌ی انبار سفارش یکی نیست؛ سفارش بین‌شعبه‌ای ثبت نمی‌شود."));

        var lines = new List<SalesOrderLine>();
        var sort = 0;
        foreach (var item in input.Lines)
        {
            if (item.Quantity <= 0)
                return (null, Bad("مقدار هر ردیف سفارش باید مثبت باشد."));
            if (item.DiscountPercent is < 0 or > 100)
                return (null, Bad("درصد تخفیف ردیف باید بین ۰ تا ۱۰۰ باشد."));
            if (item.UnitPrice is < 0)
                return (null, Bad("قیمت واحد ردیف نمی‌تواند منفی باشد."));

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == item.ProductId, ct);
            if (product is null)
                return (null, new OrderResult(OrderResultStatus.NotFound,
                    Error: "کالای یکی از ردیف‌های سفارش پیدا نشد."));
            if (!product.IsActive)
                return (null, Conflict(
                    $"کالای «{product.Name}» غیرفعال است و در سفارش ثبت نمی‌شود."));

            var conversion = await InventoryService.ConvertToBaseAsync(
                db, product, item.Quantity, item.Unit, ct);
            if (conversion.Error is not null)
                return (null, Bad(conversion.Error));

            // قیمت مصوب همیشه از تعیین سه‌لایه‌ی فاز A عکس‌برداری می‌شود
            // تا قیمت دستی پایین‌تر از آن (از جمله صفر) در تأیید به‌عنوان
            // استثنای قیمتی نیازمند تأیید تخفیف با دلیل شناخته شود؛
            // پیش‌نویس ساخته می‌شود ولی بدون آن تأیید، تأیید نهایی نمی‌شود.
            var resolved = await CustomerService.ResolvePriceAsync(
                db, customer.Id, product.Id, ct: ct);
            if (resolved.Price is null)
                return (null, Bad(resolved.Error ?? "قیمت کالا تعیین نشد."));
            var approvedUnitPrice = resolved.Price.UnitPrice;
            decimal unitPrice;
            string priceSource;
            int? priceListId = resolved.Price.PriceListId;
            var overridden = item.UnitPrice is not null;
            if (overridden)
            {
                unitPrice = item.UnitPrice!.Value;
                priceSource = "ManualOverride";
            }
            else
            {
                unitPrice = approvedUnitPrice;
                priceSource = resolved.Price.Source;
            }

            var lineSubtotal = Money(conversion.BaseQuantity * unitPrice);
            var lineDiscount = Money(lineSubtotal * item.DiscountPercent / 100m);
            lines.Add(new SalesOrderLine
            {
                ProductId = product.Id,
                Product = product,
                Quantity = item.Quantity,
                Unit = Trimmed(item.Unit) ?? product.Unit,
                BaseQuantity = conversion.BaseQuantity,
                UnitPrice = unitPrice,
                ApprovedUnitPrice = approvedUnitPrice,
                PriceSource = priceSource,
                PriceListId = priceListId,
                IsPriceOverridden = overridden,
                DiscountPercent = item.DiscountPercent,
                // نرخ مالیات اختصاصی کالا (معاف = صفر) بر نرخ تنظیمات مقدم است.
                TaxRatePercent = product.TaxRatePercent ?? settings.TaxRatePercent,
                LineSubtotal = lineSubtotal,
                LineDiscountAmount = lineDiscount,
                SortOrder = sort++
            });
        }

        // تخفیف کل سفارش روی جمع پس از تخفیف ردیف‌ها؛ سهم هر ردیف متناسب با
        // مبلغش تقسیم می‌شود و باقی‌مانده‌ی گردکردن به آخرین ردیف می‌رسد تا
        // جمع سند دقیقاً جمع ردیف‌ها باشد.
        var subtotal = lines.Sum(l => l.LineSubtotal);
        var lineDiscountTotal = lines.Sum(l => l.LineDiscountAmount);
        var afterLineDiscount = subtotal - lineDiscountTotal;
        // مبلغ تخفیف کل بیشتر از مبلغ قابل تخفیف خطای ورودی است، نه
        // چیزی که بی‌صدا بریده شود (ممیزی امنیتی).
        if (input.OrderDiscountAmount > afterLineDiscount)
            return (null, Bad(
                "مبلغ تخفیف کل سفارش از جمع پس از تخفیف ردیف‌ها بیشتر است."));
        var orderDiscountTotal = input.OrderDiscountAmount > 0
            ? Money(input.OrderDiscountAmount)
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

        return (new BuiltOrder(customer, warehouse, lines, subtotal,
            lineDiscountTotal, orderDiscountTotal,
            lines.Sum(l => l.LineTaxAmount), lines.Sum(l => l.LineTotal)), null);
    }

    private static void ApplyBuilt(
        SalesOrder order, OrderRequest input, SalesSettings settings, BuiltOrder built)
    {
        order.CustomerId = built.Customer.Id;
        order.WarehouseId = built.Warehouse.Id;
        order.Notes = Trimmed(input.Notes);
        order.OrderDiscountPercent = input.OrderDiscountPercent;
        order.OrderDiscountAmount = input.OrderDiscountAmount;
        order.TaxRatePercent = settings.TaxRatePercent;
        order.Subtotal = built.Subtotal;
        order.LineDiscountTotal = built.LineDiscountTotal;
        order.OrderDiscountTotal = built.OrderDiscountTotal;
        order.TaxTotal = built.TaxTotal;
        order.GrandTotal = built.GrandTotal;
        order.UpdatedAt = DateTime.UtcNow;
    }

    public static async Task<OrderResult> CreateDraftAsync(
        HasebDbContext db, OrderRequest input, SalesSettings settings,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (key is not null)
        {
            var replay = await db.SalesOrders.AsNoTracking()
                .SingleOrDefaultAsync(o => o.IdempotencyKey == key, ct);
            if (replay is not null)
                return new OrderResult(OrderResultStatus.Replayed,
                    await LoadOrderAsync(db, replay.Id, ct));
        }

        var (built, error) = await BuildAsync(db, input, settings, ct);
        if (error is not null)
            return error;

        var now = DateTime.UtcNow;
        var order = new SalesOrder
        {
            Status = SalesOrderStatuses.Draft,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = actor?.UserId,
            IdempotencyKey = key,
            Lines = built!.Lines
        };
        ApplyBuilt(order, input, settings, built);
        db.SalesOrders.Add(order);
        try
        {
            await db.SaveChangesAsync(ct);
            // شماره‌ی سند از شناسه ساخته می‌شود تا یکتا و ترتیبی باشد.
            order.OrderNumber = $"SO-{order.Id:D6}";
            await db.SaveChangesAsync(ct);
            // قیمت دستی رویداد حساس است و همان لحظه‌ی ثبت ممیزی می‌شود.
            if (actor is not null && order.Lines.Any(l => l.IsPriceOverridden))
            {
                await AuditService.AppendAsync(db, actor,
                    "orders.price.override", "SalesOrder", order.Id.ToString(),
                    afterJson: AuditService.Json(new
                    {
                        orderNumber = order.OrderNumber,
                        customerId = order.CustomerId,
                        lines = order.Lines.Where(l => l.IsPriceOverridden)
                            .Select(l => new
                            {
                                l.ProductId, l.UnitPrice, l.ApprovedUnitPrice
                            }).ToArray()
                    }), ct: ct);
                await db.SaveChangesAsync(ct);
            }
        }
        catch (DbUpdateException) when (key is not null)
        {
            db.ChangeTracker.Clear();
            var replay = await db.SalesOrders.AsNoTracking()
                .SingleOrDefaultAsync(o => o.IdempotencyKey == key, ct);
            if (replay is not null)
                return new OrderResult(OrderResultStatus.Replayed,
                    await LoadOrderAsync(db, replay.Id, ct));
            throw;
        }
        return new OrderResult(OrderResultStatus.Created,
            await LoadOrderAsync(db, order.Id, ct));
    }

    public static async Task<OrderResult> UpdateDraftAsync(
        HasebDbContext db, int id, OrderRequest input, SalesSettings settings,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");
        if (order.Status != SalesOrderStatuses.Draft)
            return Conflict(
                $"فقط پیش‌نویس قابل ویرایش است؛ {InvalidTransition(order, "ویرایش")}", order);

        var (built, error) = await BuildAsync(db, input, settings, ct);
        if (error is not null)
            return error;

        db.SalesOrderLines.RemoveRange(order.Lines);
        order.Lines = built!.Lines;
        ApplyBuilt(order, input, settings, built);
        await db.SaveChangesAsync(ct);
        if (actor is not null && order.Lines.Any(l => l.IsPriceOverridden))
        {
            await AuditService.AppendAsync(db, actor,
                "orders.price.override", "SalesOrder", order.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    orderNumber = order.OrderNumber,
                    customerId = order.CustomerId,
                    lines = order.Lines.Where(l => l.IsPriceOverridden)
                        .Select(l => new
                        {
                            l.ProductId, l.UnitPrice, l.ApprovedUnitPrice
                        }).ToArray()
                }), ct: ct);
            await db.SaveChangesAsync(ct);
        }
        db.ChangeTracker.Clear();
        return new OrderResult(OrderResultStatus.Ok, await LoadOrderAsync(db, id, ct));
    }

    // ---- تأیید، رزرو، لغو ----

    // رزرو FEFO سفارش با سازوکار موجود انبار؛ کلید ضد تکرار قطعی است تا
    // ارسال دوباره‌ی همان عملیات رزرو دوم نسازد.
    private static async Task<ReservationResult> ReserveAsync(
        HasebDbContext db, SalesOrder order, SalesSettings settings,
        string reservationKey, CancellationToken ct)
    {
        // فقط باقی‌مانده‌ی بارگیری‌نشده رزرو می‌شود تا رزرو مجدد پس از
        // بارگیری جزئی/انقضا، مقدار تحویل‌شده را دوباره نگیرد.
        var items = order.Lines
            .GroupBy(l => l.ProductId)
            .Select(g => new ReservationItemRequest(
                g.Key,
                g.Sum(l => l.BaseQuantity - l.LoadedQuantity
                    - l.RemainingCancelledQuantity), null))
            .Where(i => i.Quantity > 0)
            .ToList();
        return await ReservationService.CreateAsync(db, new CreateReservationRequest(
            order.WarehouseId, "Order", order.Id, items, reservationKey,
            settings.ReservationLifetimeHours), ct);
    }

    private static List<StockShortage> ShortagesOf(
        SalesOrder order, ReservationResult result)
    {
        var shortages = new List<StockShortage>();
        if (result.ProductId is not null)
        {
            var lines = order.Lines.Where(l => l.ProductId == result.ProductId).ToList();
            if (lines.Count > 0)
                shortages.Add(new StockShortage(
                    result.ProductId.Value,
                    lines[0].Product?.Name ?? "",
                    lines.Sum(l => l.BaseQuantity),
                    result.Available ?? 0,
                    lines[0].Product?.Unit ?? lines[0].Unit));
        }
        return shortages;
    }

    // پس از ساخت رزرو، سفارش فقط وقتی «رزروشده» می‌شود که هنوز تأییدشده باشد؛
    // اگر در این فاصله لغو شده باشد، رزرو تازه آزاد می‌شود تا کالا گیر نکند.
    private static async Task<OrderResult> MarkReservedAsync(
        HasebDbContext db, int orderId, ReservationResult reservation,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, OrderLockNamespace, orderId, ct);
        db.ChangeTracker.Clear();
        var order = await LoadOrderAsync(db, orderId, ct);
        if (order is null)
            return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");
        if (order.Status == SalesOrderStatuses.Cancelled)
        {
            await tx.CommitAsync(ct);
            if (reservation.Reservation is not null)
                await ReservationService.ReleaseAsync(db, reservation.Reservation.Id,
                    new ReservationActionRequest(null, null, null,
                        $"order-{orderId}-release-after-cancel-{reservation.Reservation.Id}"), ct);
            return Conflict(
                $"سفارش {order.OrderNumber} لغو شده است و رزرو آن آزاد شد.", order);
        }
        order.ReservationId = reservation.Reservation!.Id;
        if (order.Status == SalesOrderStatuses.Confirmed)
            order.Status = SalesOrderStatuses.Reserved;
        order.NeedsReReservation = false;
        order.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new OrderResult(OrderResultStatus.Ok, await LoadOrderAsync(db, orderId, ct));
    }

    private static async Task<OrderResult> ReserveAndMarkAsync(
        HasebDbContext db, SalesOrder order, SalesSettings settings,
        string reservationKey, CancellationToken ct)
    {
        var reservation = await ReserveAsync(db, order, settings, reservationKey, ct);
        if (reservation.Status is ReservationStatus.Created or ReservationStatus.Replayed)
            return await MarkReservedAsync(db, order.Id, reservation, ct);

        // کمبود یا خطای رزرو: سفارش تأییدشده می‌ماند و نیازمند رزرو مجدد است؛
        // رزرو نصفه ساخته نشده است (سرویس رزرو کل درخواست را رد می‌کند).
        db.ChangeTracker.Clear();
        var fresh = await LoadOrderAsync(db, order.Id, ct);
        if (fresh is not null && fresh.Status is SalesOrderStatuses.Confirmed
                or SalesOrderStatuses.Loaded
                or SalesOrderStatuses.PartiallyDelivered)
        {
            fresh.NeedsReReservation = true;
            fresh.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            fresh = await LoadOrderAsync(db, order.Id, ct);
        }
        var shortages = ShortagesOf(order, reservation);
        var detail = shortages.Count > 0
            ? $" موجودی قابل فروش «{shortages[0].ProductName}» {Fmt(shortages[0].AvailableQuantity)} {shortages[0].Unit} است ولی سفارش {Fmt(shortages[0].NeededQuantity)} {shortages[0].Unit} می‌خواهد."
            : "";
        return new OrderResult(OrderResultStatus.Conflict, fresh,
            (reservation.Error ?? "رزرو موجودی انجام نشد.") + detail
            + " پس از تأمین موجودی با «رزرو مجدد» کامل می‌شود.",
            shortages);
    }


    // قواعد تأیید استثنا (فاز B، سند طراحی بخش ۸): دسترسی جدا برای هر
    // تأیید، دلیل اجباری، و تفکیک وظایف — سازنده‌ی سفارش نمی‌تواند
    // استثنای سفارش خودش را تأیید کند مگر مدیر سیستم باشد (و در ممیزی
    // علامت می‌خورد). سفارش‌های قدیمی بدون سازنده‌ی ثبت‌شده از قاعده‌ی
    // تفکیک وظایف معاف‌اند چون سازنده‌شان معلوم نیست.
    private static OrderResult? ValidateApproval(
        ConfirmOrderRequest input, ActorContext? actor, SalesOrder order)
    {
        if (!input.CreditApproved && !input.DiscountApproved)
            return null;
        if (input.CreditApproved
            && Trimmed(input.CreditApprovalReason) is null)
            return Bad("تأیید عبور از سقف اعتبار دلیل اجباری می‌خواهد.");
        if (input.DiscountApproved
            && Trimmed(input.DiscountApprovalReason) is null)
            return Bad("تأیید تخفیف بالاتر از سقف دلیل اجباری می‌خواهد.");
        if (actor is null)
            return new OrderResult(OrderResultStatus.Forbidden, order,
                "تأیید استثنا فقط با کاربر واردشده و دسترسی تأیید ممکن است.");
        if (input.CreditApproved
            && !actor.HasPermission("orders.credit.approve"))
            return new OrderResult(OrderResultStatus.Forbidden, order,
                "دسترسی تأیید عبور از سقف اعتبار (orders.credit.approve) را ندارید.");
        if (input.DiscountApproved
            && !actor.HasPermission("orders.discount.approve"))
            return new OrderResult(OrderResultStatus.Forbidden, order,
                "دسترسی تأیید تخفیف بالاتر از سقف (orders.discount.approve) را ندارید.");
        if (order.CreatedByUserId == actor.UserId && !actor.IsSystemAdmin)
            return new OrderResult(OrderResultStatus.Forbidden, order,
                "تفکیک وظایف: سازنده‌ی سفارش نمی‌تواند استثنای اعتبار/تخفیف سفارش خودش را تأیید کند؛ تأیید باید از کاربر دیگری با دسترسی تأیید باشد.");
        return null;
    }

    // فاز B: تأیید عبور از سقف اعتبار/تخفیف به هویت واقعی گره خورده است؛
    // پرچم بدون دسترسی تأیید، بدون دلیل، یا با تفکیک وظایف نقض‌شده رد
    // می‌شود و نام آزاد ApprovedBy در ورودی هیچ اعتباری ندارد.
    public static async Task<OrderResult> ConfirmAsync(
        HasebDbContext db, int id, ConfirmOrderRequest input,
        SalesSettings settings, CancellationToken ct = default,
        ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if ((Trimmed(input.ApprovedBy)?.Length ?? 0) > 200
            || (Trimmed(input.CreditApprovalReason)?.Length ?? 0) > 500
            || (Trimmed(input.DiscountApprovalReason)?.Length ?? 0) > 500)
            return Bad("نام تأییدکننده یا دلیل تأیید بیش از حد طولانی است.");

        await SyncExpiredOrderReservationsAsync(db, ct);
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");

        // ارسال دوباره‌ی همان تأیید، همان نتیجه را برمی‌گرداند.
        if (key is not null && order.ConfirmIdempotencyKey == key)
        {
            if (order.Status == SalesOrderStatuses.Reserved)
                return new OrderResult(OrderResultStatus.Replayed, order);
            if (order.Status == SalesOrderStatuses.Confirmed)
                return await ReserveAndMarkAsync(db, order, settings,
                    $"order-{id}-confirm-{key}", ct);
        }
        if (order.Status != SalesOrderStatuses.Draft)
            return Conflict(InvalidTransition(order, "تأیید"), order);

        if (ValidateApproval(input, actor, order) is { } approvalError)
            return approvalError;

        // کنترل اعتبار و تخفیف و گذار به تأییدشده در یک تراکنش زیر قفل سفارش
        // و مشتری انجام می‌شود تا دو تأیید هم‌زمان از سقف اعتبار رد نشوند.
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await LockAsync(db, OrderLockNamespace, id, ct);
            db.ChangeTracker.Clear();
            order = await LoadOrderAsync(db, id, ct);
            if (order is null)
                return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");
            if (key is not null && order.ConfirmIdempotencyKey == key
                && order.Status != SalesOrderStatuses.Draft)
            {
                await tx.CommitAsync(ct);
                return order.Status == SalesOrderStatuses.Reserved
                    ? new OrderResult(OrderResultStatus.Replayed, order)
                    : await ReserveAndMarkAsync(db, order, settings,
                        $"order-{id}-confirm-{key}", ct);
            }
            if (order.Status != SalesOrderStatuses.Draft)
                return Conflict(InvalidTransition(order, "تأیید"), order);
            if (ValidateApproval(input, actor, order) is { } lockedApprovalError)
                return lockedApprovalError;

            await LockAsync(db, CustomerLockNamespace, order.CustomerId, ct);
            var customer = await db.Customers.SingleAsync(
                c => c.Id == order.CustomerId, ct);
            if (!customer.IsActive)
                return Conflict(
                    $"مشتری «{customer.Name}» غیرفعال است و سفارش او تأیید نمی‌شود؛ اول مشتری را فعال کنید.",
                    order);

            // مواجهه = مانده‌ی بدهی فاکتورها + بخش فاکتورنشده‌ی سفارش‌های
            // دیگر؛ فاکتور سررسیدگذشته هم تأیید مدیر می‌خواهد (بخش ۴).
            var exposure = await ReceivablesAsync(db, customer.Id, ct)
                + await UninvoicedExposureAsync(db, customer.Id, id, ct);
            var hasOverdue = await HasOverdueInvoiceAsync(db, customer.Id, ct);
            var creditExceeded = exposure + order.GrandTotal > customer.CreditLimit
                || hasOverdue;
            var afterLineDiscount = order.Subtotal - order.LineDiscountTotal;
            var orderDiscountPercent = afterLineDiscount > 0
                ? order.OrderDiscountTotal / afterLineDiscount * 100m : 0m;
            // استثنای قیمتی: قیمت دستی پایین‌تر از قیمت مصوب عکس‌برداری‌شده
            // (صفر هم همین است) بدون تأیید تخفیف با دلیل مجاز نیست.
            // ردیف قدیمی بدون قیمت مصوب: قیمت دستی صفر استثناست.
            var priceExceptions = order.Lines.Where(l =>
                l.IsPriceOverridden
                && (l.ApprovedUnitPrice > 0
                    ? l.UnitPrice < l.ApprovedUnitPrice
                    : l.UnitPrice == 0)).ToList();
            // تخفیف مؤثر ترکیبی: کاهش قیمت دستی + تخفیف ردیف + تخفیف کل
            // نسبت به جمع با قیمت مصوب؛ جدا سنجیدن هرکدام راه دورزدن سقف بود.
            var approvedSubtotal = order.Lines.Sum(l => Money(
                l.BaseQuantity * (l.ApprovedUnitPrice > 0
                    ? l.ApprovedUnitPrice : l.UnitPrice)));
            var netBeforeTax = order.Subtotal - order.LineDiscountTotal
                - order.OrderDiscountTotal;
            var effectiveDiscountPercent = approvedSubtotal > 0
                ? Math.Max(0m, (approvedSubtotal - netBeforeTax)
                    / approvedSubtotal * 100m)
                : 0m;
            var discountExceeded = priceExceptions.Count > 0
                || effectiveDiscountPercent > settings.MaxDiscountPercent
                || order.Lines.Any(
                    l => l.DiscountPercent > settings.MaxDiscountPercent)
                || orderDiscountPercent > settings.MaxDiscountPercent;

            var creditApprovalOk = !creditExceeded
                || (input.CreditApproved
                    && Trimmed(input.CreditApprovalReason) is not null);
            var discountApprovalOk = !discountExceeded
                || (input.DiscountApproved
                    && Trimmed(input.DiscountApprovalReason) is not null);
            if (!creditApprovalOk || !discountApprovalOk)
            {
                var reasons = new List<string>();
                if (!creditApprovalOk)
                    reasons.Add(hasOverdue
                        && exposure + order.GrandTotal <= customer.CreditLimit
                        ? "مشتری فاکتور سررسیدگذشته‌ی تسویه‌نشده دارد و سفارش اعتباری تازه تأیید مدیر با دلیل می‌خواهد"
                        : customer.CreditLimit == 0
                        ? $"سقف اعتبار مشتری صفر است (فروش نقدی) و جمع سفارش {Fmt(order.GrandTotal)} تومان است؛ تأیید مدیر با دلیل لازم است"
                        : $"مواجهه‌ی اعتباری مشتری {Fmt(exposure)} تومان و جمع این سفارش {Fmt(order.GrandTotal)} تومان از سقف اعتبار {Fmt(customer.CreditLimit)} تومان رد می‌شود؛ تأیید مدیر با دلیل لازم است");
                if (!discountApprovalOk)
                    reasons.Add(priceExceptions.Count > 0
                        ? "قیمت دستی یک یا چند ردیف پایین‌تر از قیمت مصوب است (قیمت صفر هم همین حکم را دارد)؛ تأیید مدیر با دلیل لازم است"
                        : $"تخفیف مؤثر سفارش ({Fmt(effectiveDiscountPercent)}٪ از قیمت مصوب، شامل تخفیف ردیف و کل) از سقف بدون تأیید مدیر ({Fmt(settings.MaxDiscountPercent)}٪) بیشتر است؛ تأیید مدیر با دلیل لازم است");
                return new OrderResult(OrderResultStatus.Conflict, order,
                    string.Join("؛ ", reasons) + ".",
                    RequiresCreditApproval: !creditApprovalOk,
                    RequiresDiscountApproval: !discountApprovalOk,
                    CreditLimit: customer.CreditLimit,
                    CreditExposure: exposure,
                    MaxDiscountPercent: settings.MaxDiscountPercent);
            }

            order.Status = SalesOrderStatuses.Confirmed;
            order.ConfirmedAt = DateTime.UtcNow;
            order.ConfirmedByUserId = actor?.UserId;
            order.NeedsReReservation = true;
            order.ConfirmIdempotencyKey = key;
            if (input.CreditApproved)
            {
                order.CreditApproved = true;
                order.CreditApprovalReason = Trimmed(input.CreditApprovalReason);
                order.CreditApprovedByUserId = actor!.UserId;
            }
            if (input.DiscountApproved)
            {
                order.DiscountApproved = true;
                order.DiscountApprovalReason = Trimmed(input.DiscountApprovalReason);
                order.DiscountApprovedByUserId = actor!.UserId;
            }
            if (input.CreditApproved || input.DiscountApproved)
            {
                // عکس‌برداری نام نمایشی تأییدکننده‌ی واقعی از توکن؛ نام
                // آزادی که در بدنه آمده باشد نادیده گرفته می‌شود.
                order.ApprovedBy = actor!.DisplayName;
                order.ApprovedByUserId = actor.UserId;
                order.ApprovedAtUtc = DateTime.UtcNow;
            }
            order.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            // ممیزی در همان تراکنش تأیید: یا هر دو ثبت می‌شوند یا هیچ‌کدام.
            var selfApprovalException = actor is not null
                && order.CreatedByUserId == actor.UserId
                && actor.IsSystemAdmin
                && (input.CreditApproved || input.DiscountApproved);
            if (input.CreditApproved)
                await AuditService.AppendAsync(db, actor,
                    "orders.credit.approve", "SalesOrder", order.Id.ToString(),
                    afterJson: AuditService.Json(new
                    {
                        orderNumber = order.OrderNumber,
                        customerId = order.CustomerId,
                        creditLimit = customer.CreditLimit,
                        creditExposure = exposure,
                        grandTotal = order.GrandTotal,
                        selfApprovalException
                    }),
                    reason: Trimmed(input.CreditApprovalReason), ct: ct);
            if (input.DiscountApproved)
                await AuditService.AppendAsync(db, actor,
                    "orders.discount.approve", "SalesOrder", order.Id.ToString(),
                    afterJson: AuditService.Json(new
                    {
                        orderNumber = order.OrderNumber,
                        customerId = order.CustomerId,
                        maxDiscountPercent = settings.MaxDiscountPercent,
                        orderDiscountPercent,
                        effectiveDiscountPercent,
                        priceExceptions = priceExceptions.Select(l => new
                        {
                            l.ProductId, l.UnitPrice, l.ApprovedUnitPrice
                        }).ToArray(),
                        grandTotal = order.GrandTotal,
                        selfApprovalException
                    }),
                    reason: Trimmed(input.DiscountApprovalReason), ct: ct);
            await AuditService.AppendAsync(db, actor,
                "orders.confirm", "SalesOrder", order.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    orderNumber = order.OrderNumber,
                    customerId = order.CustomerId,
                    grandTotal = order.GrandTotal,
                    creditApproved = input.CreditApproved,
                    discountApproved = input.DiscountApproved,
                    effectiveDiscountPercent,
                    priceOverrides = order.Lines
                        .Where(l => l.IsPriceOverridden)
                        .Select(l => new
                        {
                            l.ProductId, l.UnitPrice, l.ApprovedUnitPrice
                        }).ToArray()
                }), ct: ct);
            await tx.CommitAsync(ct);
        }

        db.ChangeTracker.Clear();
        order = await LoadOrderAsync(db, id, ct);
        var reservationKey = key is not null
            ? $"order-{id}-confirm-{key}"
            : $"order-{id}-confirm-{order!.ConfirmedAt!.Value.Ticks}";
        return await ReserveAndMarkAsync(db, order!, settings, reservationKey, ct);
    }

    public static async Task<OrderResult> ReReserveAsync(
        HasebDbContext db, int id, ReReserveOrderRequest input,
        SalesSettings settings, CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);

        await SyncExpiredOrderReservationsAsync(db, ct);
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");
        if (order.Status == SalesOrderStatuses.Reserved
            && order.Reservation is { Status: ReservationStatuses.Active })
            return new OrderResult(OrderResultStatus.Replayed, order);
        if (order.Status is not (SalesOrderStatuses.Confirmed
                or SalesOrderStatuses.Loaded
                or SalesOrderStatuses.PartiallyDelivered))
            return Conflict(InvalidTransition(order, "رزرو مجدد"), order);
        var unloadedRemaining = order.Lines.Sum(l =>
            l.BaseQuantity - l.LoadedQuantity - l.RemainingCancelledQuantity);
        if (unloadedRemaining <= 0)
            return new OrderResult(OrderResultStatus.Replayed, order);
        // رزرو قبلیِ نیمه‌مصرف‌شده اول آزاد می‌شود تا رزرو تازه کل
        // باقی‌مانده‌ی بارگیری‌نشده را یکجا و FEFO بگیرد.
        if (order.ReservationId is not null
            && order.Reservation is { Status: ReservationStatuses.Active
                or ReservationStatuses.PartiallyConsumed })
        {
            var release = await ReservationService.ReleaseAsync(
                db, order.ReservationId.Value,
                new ReservationActionRequest(null, null, null,
                    $"order-{id}-rereserve-release-{order.ReservationId.Value}"), ct);
            if (release.Status is ReservationStatus.BadRequest
                or ReservationStatus.NotFound)
                return new OrderResult(
                    release.Status == ReservationStatus.NotFound
                        ? OrderResultStatus.NotFound : OrderResultStatus.BadRequest,
                    order, release.Error);
            db.ChangeTracker.Clear();
            order = await LoadOrderAsync(db, id, ct);
            if (order is null)
                return new OrderResult(OrderResultStatus.NotFound,
                    Error: "سفارش پیدا نشد.");
        }

        // کلید قطعی بر پایه‌ی آخرین رزرو و زمان ویرایش: دو رزرو مجدد هم‌زمان
        // با یک کلید به یک رزرو می‌رسند و موجودی دوبار گرفته نمی‌شود.
        var reservationKey = key is not null
            ? $"order-{id}-rereserve-{key}"
            : $"order-{id}-rereserve-{order.ReservationId ?? 0}-{order.UpdatedAt.Ticks}";
        return await ReserveAndMarkAsync(db, order, settings, reservationKey, ct);
    }

    public static async Task<OrderResult> CancelAsync(
        HasebDbContext db, int id, CancelOrderRequest input,
        CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = Trimmed(input.Reason);
        if (reason is null)
            return Bad("دلیل لغو سفارش الزامی است.");
        if (reason.Length > 500)
            return Bad("دلیل لغو سفارش حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await SyncExpiredOrderReservationsAsync(db, ct);
        var order = await LoadOrderAsync(db, id, ct);
        if (order is null)
            return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");
        if (order.Status == SalesOrderStatuses.Cancelled
            && key is not null && order.CancelIdempotencyKey == key)
            return new OrderResult(OrderResultStatus.Replayed, order);
        if (order.Status is not (SalesOrderStatuses.Draft
                or SalesOrderStatuses.Confirmed or SalesOrderStatuses.Reserved))
            return Conflict(
                InvalidTransition(order, "لغو")
                + " پس از بارگیری راه درست مرجوعی/برگشت است، نه لغو.", order);

        // اول رزرو آزاد می‌شود، بعد سفارش لغو؛ اگر در این فاصله رزرو تازه‌ای
        // وصل شده باشد، آن هم آزاد می‌شود تا موجودی گیر نکند.
        var releasedReservationIds = new HashSet<int>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            db.ChangeTracker.Clear();
            order = await LoadOrderAsync(db, id, ct);
            if (order is null)
                return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");
            if (order.Status == SalesOrderStatuses.Cancelled)
                return key is not null && order.CancelIdempotencyKey == key
                    ? new OrderResult(OrderResultStatus.Replayed, order)
                    : Conflict(InvalidTransition(order, "لغو"), order);
            if (order.ReservationId is not null
                && !releasedReservationIds.Contains(order.ReservationId.Value)
                && order.Reservation is { Status: ReservationStatuses.Active
                    or ReservationStatuses.PartiallyConsumed })
            {
                var release = await ReservationService.ReleaseAsync(
                    db, order.ReservationId.Value,
                    new ReservationActionRequest(null, null, null,
                        $"order-{id}-cancel-release-{order.ReservationId.Value}"), ct);
                releasedReservationIds.Add(order.ReservationId.Value);
                if (release.Status is ReservationStatus.BadRequest
                    or ReservationStatus.NotFound)
                    return new OrderResult(
                        release.Status == ReservationStatus.NotFound
                            ? OrderResultStatus.NotFound : OrderResultStatus.BadRequest,
                        order, release.Error);
                continue;
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockAsync(db, OrderLockNamespace, id, ct);
            db.ChangeTracker.Clear();
            order = await LoadOrderAsync(db, id, ct);
            if (order is null)
                return new OrderResult(OrderResultStatus.NotFound, Error: "سفارش پیدا نشد.");
            if (order.Status == SalesOrderStatuses.Cancelled)
            {
                await tx.CommitAsync(ct);
                return key is not null && order.CancelIdempotencyKey == key
                    ? new OrderResult(OrderResultStatus.Replayed, order)
                    : Conflict(InvalidTransition(order, "لغو"), order);
            }
            if (order.Status is not (SalesOrderStatuses.Draft
                    or SalesOrderStatuses.Confirmed or SalesOrderStatuses.Reserved))
                return Conflict(InvalidTransition(order, "لغو"), order);
            // رزرو فعال تازه‌ای در فاصله وصل شده؛ اول آن آزاد شود.
            if (order.ReservationId is not null
                && !releasedReservationIds.Contains(order.ReservationId.Value)
                && order.Reservation is { Status: ReservationStatuses.Active })
            {
                await tx.CommitAsync(ct);
                continue;
            }
            order.Status = SalesOrderStatuses.Cancelled;
            order.CancelledAt = DateTime.UtcNow;
            order.CancelReason = reason;
            order.CancelIdempotencyKey = key;
            order.NeedsReReservation = false;
            order.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return new OrderResult(OrderResultStatus.Ok,
                await LoadOrderAsync(db, id, ct));
        }
        return Conflict("لغو سفارش به‌دلیل تغییر هم‌زمان وضعیت کامل نشد؛ دوباره تلاش کنید.",
            order);
    }

    // انقضای رزرو سفارش را به «تأییدشده (بدون رزرو)» برمی‌گرداند و پرچم رزرو
    // مجدد می‌زند. هم در خواندن تنبل صدا زده می‌شود و هم کار پس‌زمینه‌ی
    // آزادسازی رزرو منقضی آن را صدا می‌زند.
    public static async Task<int> SyncExpiredOrderReservationsAsync(
        HasebDbContext db, CancellationToken ct = default)
    {
        await ReservationService.ExpireOverdueAsync(db, cancellationToken: ct);
        var orders = await db.SalesOrders
            .Include(o => o.Reservation)
            .Include(o => o.Lines)
            .Where(o => (o.Status == SalesOrderStatuses.Reserved
                    || o.Status == SalesOrderStatuses.Loaded
                    || o.Status == SalesOrderStatuses.PartiallyDelivered)
                && o.ReservationId != null)
            .ToListAsync(ct);
        var changed = 0;
        foreach (var order in orders)
        {
            if (order.Reservation is null
                || order.Reservation.Status is ReservationStatuses.Expired
                    or ReservationStatuses.Released
                    or ReservationStatuses.Consumed)
            {
                var unloadedRemaining = order.Lines.Sum(l =>
                    l.BaseQuantity - l.LoadedQuantity
                    - l.RemainingCancelledQuantity);
                if (order.Status == SalesOrderStatuses.Reserved
                    && order.Reservation?.Status != ReservationStatuses.Consumed)
                    order.Status = SalesOrderStatuses.Confirmed;
                var needs = unloadedRemaining > 0
                    && order.Status != SalesOrderStatuses.Delivered;
                if (needs != order.NeedsReReservation
                    || order.Status == SalesOrderStatuses.Confirmed)
                {
                    order.NeedsReReservation = needs;
                    order.UpdatedAt = DateTime.UtcNow;
                    changed++;
                }
            }
        }
        if (changed > 0)
            await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return changed;
    }
}
