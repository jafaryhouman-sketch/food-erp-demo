using System.Security.Cryptography;
using System.Text;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// رسید خرید (فاز B خرید و تأمین‌کنندگان؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md بخش ۲٫۳). رسید تنها راه ورود
// موجودی خرید است: سفارش خرید به‌تنهایی موجودی را زیاد نمی‌کند و رسید
// جزئی/کامل وضعیت سفارش را از مقدار دریافتی ردیف‌ها بازمحاسبه می‌کند.
// قواعد بچ/انقضا همان قواعد انبار است و موجودی از همان سازوکار قفل
// انبار+کالا، مانده و دفتر گردش غیرقابل ویرایش ساخته می‌شود.

public record PurchaseReceiptLineRequest(
    int? PurchaseOrderLineId = null,
    int? ProductId = null,
    decimal Quantity = 0,
    string? Unit = null,
    string? BatchCode = null,
    DateOnly? ProductionDate = null,
    DateOnly? ExpiryDate = null,
    decimal? UnitCost = null,
    int? WarehouseId = null,
    decimal RejectedQuantity = 0,
    string? RejectedDisposition = null,
    string? RejectionReason = null,
    int? QuarantineWarehouseId = null);

public record PurchaseReceiptRequest(
    int? PurchaseOrderId = null,
    int? SupplierId = null,
    int? WarehouseId = null,
    DateOnly? ReceiptDate = null,
    IReadOnlyList<PurchaseReceiptLineRequest>? Lines = null,
    string? Notes = null,
    string? OverReceiptReason = null,
    string? WithoutOrderReason = null,
    string? IdempotencyKey = null);

public record PurchaseReceiptResult(
    PurchasingStatus Status,
    PurchaseReceipt? Receipt = null,
    string? Error = null,
    PurchaseOrder? Order = null);

public static class PurchaseReceiptService
{
    // تلرانس گردکردن مقدار واحد پایه (دقت ستون ۳ رقم اعشار است).
    internal const decimal QuantityEpsilon = 0.0005m;

    private static PurchaseReceiptResult Bad(string error) =>
        new(PurchasingStatus.BadRequest, Error: error);

    private static PurchaseReceiptResult Conflict(string error) =>
        new(PurchasingStatus.Conflict, Error: error);

    private static PurchaseReceiptResult Forbidden(string error) =>
        new(PurchasingStatus.Forbidden, Error: error);

    private static PurchaseReceiptResult NotFound(string error) =>
        new(PurchasingStatus.NotFound, Error: error);

    internal static decimal RoundQuantity(decimal value) =>
        Math.Round(value, 3, MidpointRounding.AwayFromZero);

    // کلید گردش دفتر از هش کلید سند ساخته می‌شود تا با کلید رسید دستی
    // انبار تصادم نکند و طولش هم همیشه در سقف ستون بماند.
    private static string? MovementKey(string? key, int lineIndex)
    {
        if (key is null)
            return null;
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes("purchase-receipt:" + key)))
            .ToLowerInvariant()[..32];
        return InventoryService.LineKey("GR-" + hash, lineIndex);
    }

    public static async Task<PurchaseReceipt?> LoadReceiptAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.PurchaseReceipts
            .Include(r => r.Supplier)
            .Include(r => r.Warehouse)
            .Include(r => r.PurchaseOrder)
            .Include(r => r.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id))
                .ThenInclude(l => l.Product)
            .Include(r => r.Lines).ThenInclude(l => l.Warehouse)
            .Include(r => r.Lines).ThenInclude(l => l.StockBatch)
            .SingleOrDefaultAsync(r => r.Id == id, ct);

    private record PreparedLine(
        PurchaseReceiptLineRequest Input,
        PurchaseOrderLine? OrderLine,
        Product Product,
        Warehouse Destination,
        Warehouse? QuarantineWarehouse,
        decimal Factor,
        decimal BaseQuantity,
        decimal RejectedBaseQuantity,
        string Disposition,
        decimal UnitCost,
        decimal BaseUnitCost,
        decimal OrderedBaseUnitCost);

    public static async Task<PurchaseReceiptResult> CreateAsync(
        HasebDbContext db, PurchaseReceiptRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (input.Lines is null || input.Lines.Count == 0)
            return Bad("رسید خرید دست‌کم یک ردیف کالا می‌خواهد.");
        var notes = PurchasingService.Trimmed(input.Notes);
        var overReason = PurchasingService.Trimmed(input.OverReceiptReason);
        var withoutOrderReason =
            PurchasingService.Trimmed(input.WithoutOrderReason);
        if ((notes?.Length ?? 0) > 1000)
            return Bad("یادداشت رسید خرید حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        if ((overReason?.Length ?? 0) > 500
            || (withoutOrderReason?.Length ?? 0) > 500)
            return Bad("دلیل بیش‌دریافت یا رسید بدون سفارش حداکثر ۵۰۰ نویسه می‌تواند باشد.");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var receiptDate = input.ReceiptDate ?? today;
        if (receiptDate > today)
            return Bad("تاریخ رسید خرید نمی‌تواند در آینده باشد.");

        if (key is not null)
        {
            var replayId = await db.PurchaseReceipts.AsNoTracking()
                .Where(r => r.IdempotencyKey == key)
                .Select(r => (int?)r.Id)
                .SingleOrDefaultAsync(ct);
            if (replayId is not null)
                return await ReplayAsync(db, replayId.Value, ct);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            PurchaseOrder? order = null;
            Supplier supplier;
            Warehouse headerWarehouse;

            if (input.PurchaseOrderId is not null)
            {
                // قفل سفارش: رسیدهای هم‌زمان روی یک سفارش (و لغو/تکمیل
                // هم‌زمان) سریالی می‌شوند تا بیش‌دریافت از مسابقه درنیاید.
                await PurchasingService.LockOrderAsync(
                    db, input.PurchaseOrderId.Value, ct);
                if (key is not null)
                {
                    var replayId = await db.PurchaseReceipts.AsNoTracking()
                        .Where(r => r.IdempotencyKey == key)
                        .Select(r => (int?)r.Id)
                        .SingleOrDefaultAsync(ct);
                    if (replayId is not null)
                    {
                        await tx.CommitAsync(ct);
                        db.ChangeTracker.Clear();
                        return await ReplayAsync(db, replayId.Value, ct);
                    }
                }
                order = await PurchasingService.LoadOrderAsync(
                    db, input.PurchaseOrderId.Value, ct);
                if (order is null)
                    return NotFound("سفارش خرید پیدا نشد.");
                if (order.Status is not (PurchaseOrderStatuses.Confirmed
                        or PurchaseOrderStatuses.PartiallyReceived
                        or PurchaseOrderStatuses.Received))
                    return Conflict(
                        $"رسید خرید فقط برای سفارش تأییدشده ثبت می‌شود؛ سفارش {order.OrderNumber} در وضعیت «{PurchaseOrderStatuses.Label(order.Status)}» است.");
                if (input.SupplierId is not null
                    && input.SupplierId != order.SupplierId)
                    return Bad("تأمین‌کننده‌ی رسید با تأمین‌کننده‌ی سفارش خرید یکی نیست.");
                supplier = order.Supplier!;
                headerWarehouse = order.Warehouse!;
                if (input.WarehouseId is not null
                    && input.WarehouseId != order.WarehouseId)
                {
                    var chosen = await db.Warehouses.SingleOrDefaultAsync(
                        w => w.Id == input.WarehouseId, ct);
                    if (chosen is null)
                        return NotFound("انبار مقصد رسید پیدا نشد.");
                    if (!chosen.IsActive || chosen.Type != WarehouseTypes.Main)
                        return Bad("انبار مقصد رسید خرید باید انبار اصلی فعال باشد.");
                    headerWarehouse = chosen;
                }
                else if (!headerWarehouse.IsActive)
                    return Conflict(
                        "انبار مقصد سفارش خرید غیرفعال است و رسید روی آن ثبت نمی‌شود.");
            }
            else
            {
                // رسید بدون سفارش استثناست: دسترسی ویژه و دلیل الزامی،
                // وگرنه صریح رد می‌شود (سند طراحی بخش ۲٫۳).
                if (actor?.HasPermission("purchase-receipts.without-order")
                    != true)
                    return Forbidden(
                        "رسید خرید بدون سفارش خرید مجاز نیست؛ برای آن دسترسی ویژه‌ی «رسید بدون سفارش» لازم است.");
                if (withoutOrderReason is null)
                    return Bad("رسید خرید بدون سفارش دلیل می‌خواهد.");
                if (input.SupplierId is null)
                    return Bad("در رسید بدون سفارش، تأمین‌کننده الزامی است.");
                var foundSupplier = await db.Suppliers.SingleOrDefaultAsync(
                    s => s.Id == input.SupplierId, ct);
                if (foundSupplier is null)
                    return NotFound("تأمین‌کننده پیدا نشد.");
                if (!foundSupplier.IsActive)
                    return Conflict(
                        $"تأمین‌کننده‌ی «{foundSupplier.Name}» غیرفعال است و رسید تازه نمی‌گیرد؛ اول تأمین‌کننده را فعال کنید.");
                supplier = foundSupplier;
                var warehouse = await InventoryService.ResolveWarehouseAsync(
                    db, input.WarehouseId, ct);
                if (warehouse is null)
                    return NotFound("انبار مقصد رسید پیدا نشد.");
                if (!warehouse.IsActive || warehouse.Type != WarehouseTypes.Main)
                    return Bad("انبار مقصد رسید خرید باید انبار اصلی فعال باشد.");
                headerWarehouse = warehouse;
            }

            // آماده‌سازی و اعتبارسنجی همه‌ی ردیف‌ها پیش از هر تغییر موجودی.
            var prepared = new List<PreparedLine>();
            foreach (var item in input.Lines)
            {
                if (item.Quantity < 0 || item.RejectedQuantity < 0)
                    return Bad("مقدار پذیرفته و ردشده‌ی رسید نمی‌تواند منفی باشد.");
                if (item.Quantity == 0 && item.RejectedQuantity == 0)
                    return Bad("هر ردیف رسید دست‌کم مقدار پذیرفته یا ردشده‌ی مثبت می‌خواهد.");
                if (item.UnitCost is < 0)
                    return Bad("بهای واحد رسید نمی‌تواند منفی باشد.");
                if (item.ProductionDate is not null && item.ExpiryDate is not null
                    && item.ProductionDate > item.ExpiryDate)
                    return Bad("تاریخ تولید نمی‌تواند بعد از تاریخ انقضا باشد.");
                var rejectionReason = PurchasingService.Trimmed(item.RejectionReason);
                if ((rejectionReason?.Length ?? 0) > 500)
                    return Bad("دلیل رد یا قرنطینه حداکثر ۵۰۰ نویسه می‌تواند باشد.");
                var disposition = PurchasingService.Trimmed(item.RejectedDisposition)
                    ?? RejectedDispositions.None;
                if (!RejectedDispositions.IsValid(disposition))
                    return Bad("سرنوشت مقدار ردشده معتبر نیست.");
                if (item.RejectedQuantity > 0)
                {
                    if (disposition == RejectedDispositions.None)
                        return Bad(
                            "برای مقدار ردشده باید مشخص شود تحویل گرفته نشده یا به قرنطینه رفته است؛ مقدار ردشده بی‌صدا وارد موجودی اصلی نمی‌شود.");
                    if (rejectionReason is null)
                        return Bad("مقدار ردشده دلیل می‌خواهد.");
                }
                else if (disposition != RejectedDispositions.None)
                    return Bad("وقتی مقدار ردشده صفر است، سرنوشت رد ثبت نمی‌شود.");

                PurchaseOrderLine? orderLine = null;
                Product product;
                if (order is not null)
                {
                    if (item.PurchaseOrderLineId is null)
                        return Bad("هر ردیف رسید باید به ردیف سفارش خرید وصل باشد.");
                    orderLine = order.Lines.SingleOrDefault(
                        l => l.Id == item.PurchaseOrderLineId);
                    if (orderLine is null)
                        return NotFound("ردیف سفارش خرید این رسید پیدا نشد.");
                    product = orderLine.Product!;
                    if (item.ProductId is not null
                        && item.ProductId != product.Id)
                        return Bad("کالای ردیف رسید با کالای ردیف سفارش خرید یکی نیست.");
                }
                else
                {
                    if (item.PurchaseOrderLineId is not null)
                        return Bad("رسید بدون سفارش نمی‌تواند به ردیف سفارش خرید وصل باشد.");
                    if (item.ProductId is null)
                        return Bad("در رسید بدون سفارش، کالای هر ردیف الزامی است.");
                    var found = await db.Products.SingleOrDefaultAsync(
                        p => p.Id == item.ProductId, ct);
                    if (found is null)
                        return NotFound("کالای یکی از ردیف‌های رسید پیدا نشد.");
                    product = found;
                    if (item.UnitCost is null)
                        return Bad("در رسید بدون سفارش، بهای واحد هر ردیف الزامی است.");
                }
                if (!product.IsActive)
                    return Conflict(
                        $"کالای «{product.Name}» غیرفعال است و قابل رسید نیست؛ ابتدا آن را فعال کنید.");

                // واحد و ضریب: واحد خود سفارش با ضریب عکس‌برداری‌شده‌ی
                // سفارش حساب می‌شود تا تغییر بعدی تبدیل واحد سند را عوض نکند.
                var unit = PurchasingService.Trimmed(item.Unit)
                    ?? orderLine?.Unit ?? product.Unit;
                decimal factor;
                if (orderLine is not null && unit == orderLine.Unit)
                    factor = orderLine.ConversionFactorToBase;
                else
                {
                    var conversion = await InventoryService.ConvertToBaseAsync(
                        db, product, 1m, unit, ct);
                    if (conversion.Error is not null)
                        return Bad(conversion.Error);
                    factor = conversion.BaseQuantity;
                }
                if (factor <= 0)
                    return Bad("ضریب تبدیل واحد این کالا معتبر نیست.");

                // مقصد مقدار پذیرفته‌شده: پیش‌فرض انبار سفارش؛ قرنطینه
                // فقط با دلیل (کالای منقضی/آسیب‌دیده).
                var destination = headerWarehouse;
                if (item.WarehouseId is not null
                    && item.WarehouseId != headerWarehouse.Id)
                {
                    var chosen = await db.Warehouses.SingleOrDefaultAsync(
                        w => w.Id == item.WarehouseId, ct);
                    if (chosen is null)
                        return NotFound("انبار مقصد ردیف رسید پیدا نشد.");
                    destination = chosen;
                }
                if (!destination.IsActive)
                    return Bad("انبار مقصد ردیف رسید غیرفعال است.");
                if (destination.Type == WarehouseTypes.Transit)
                    return Bad("رسید مستقیم به انبار در راه مجاز نیست؛ کالا اول وارد انبار اصلی یا قرنطینه می‌شود.");

                var expired = item.ExpiryDate is not null
                    && item.ExpiryDate < today;
                if (item.Quantity > 0 && expired
                    && destination.Type != WarehouseTypes.Quarantine)
                    return Bad(
                        $"کالای «{product.Name}» منقضی است و رسید آن به انبار اصلی ممنوع است؛ فقط با دلیل به قرنطینه وارد می‌شود.");
                if (item.Quantity > 0
                    && destination.Type == WarehouseTypes.Quarantine
                    && rejectionReason is null)
                    return Bad("ورود مقدار پذیرفته‌شده به قرنطینه دلیل می‌خواهد.");

                Warehouse? quarantineWarehouse = null;
                if (disposition == RejectedDispositions.Quarantine)
                {
                    quarantineWarehouse =
                        await InventoryService.ResolveTypedWarehouseAsync(
                            db, item.QuarantineWarehouseId,
                            WarehouseTypes.Quarantine, "QUARANTINE", ct);
                    if (quarantineWarehouse is null)
                        return NotFound("انبار قرنطینه پیدا نشد.");
                    if (!quarantineWarehouse.IsActive)
                        return Bad("انبار قرنطینه غیرفعال است.");
                }

                // قواعد بچ/انقضا همان قواعد رسید دستی انبار است؛ برای ردیف
                // کاملاً ردشده و تحویل‌نگرفته بچ ساخته نمی‌شود.
                var needsBatch = item.Quantity > 0
                    || disposition == RejectedDispositions.Quarantine;
                if (needsBatch)
                {
                    if (product.TrackBatch)
                    {
                        var batchCode = PurchasingService.Trimmed(item.BatchCode);
                        if (batchCode is null)
                            return Bad(
                                $"کالای «{product.Name}» بچ‌محور است و کد بچ در رسید الزامی است.");
                        if (batchCode.Length > 100)
                            return Bad("کد بچ نمی‌تواند بیشتر از ۱۰۰ نویسه باشد.");
                        if (product.TrackExpiry && item.ExpiryDate is null)
                            return Bad(
                                $"کالای «{product.Name}» تاریخ‌دار است و تاریخ انقضا در رسید الزامی است.");
                    }
                    else if (!string.IsNullOrWhiteSpace(item.BatchCode)
                        || item.ExpiryDate is not null)
                        return Bad(
                            $"کالای «{product.Name}» بچ‌محور نیست؛ کد بچ و تاریخ انقضا برای آن ثبت نمی‌شود.");
                }

                var unitCost = item.UnitCost
                    ?? (orderLine is not null && unit == orderLine.Unit
                        ? orderLine.UnitCost
                        : Math.Round((orderLine?.BaseUnitCost ?? 0m) * factor, 2,
                            MidpointRounding.AwayFromZero));
                var baseUnitCost = Math.Round(unitCost / factor, 4,
                    MidpointRounding.AwayFromZero);
                // رسید بدون سفارش بهای سفارش ندارد؛ مغایرت بها صفر است.
                var orderedBaseUnitCost = orderLine?.BaseUnitCost
                    ?? baseUnitCost;

                prepared.Add(new PreparedLine(
                    item, orderLine, product, destination, quarantineWarehouse,
                    factor,
                    RoundQuantity(item.Quantity * factor),
                    RoundQuantity(item.RejectedQuantity * factor),
                    disposition, unitCost, baseUnitCost, orderedBaseUnitCost));
            }

            // بیش‌دریافت روی مجموع پذیرفته‌ی هر ردیف سفارش سنجیده می‌شود؛
            // مقدار ردشده مقدار دریافتی را پر نمی‌کند.
            var isOverReceipt = false;
            if (order is not null)
            {
                foreach (var group in prepared
                    .Where(p => p.OrderLine is not null)
                    .GroupBy(p => p.OrderLine!.Id))
                {
                    var line = group.First().OrderLine!;
                    var accepted = group.Sum(p => p.BaseQuantity);
                    if (line.ReceivedQuantity + accepted
                        > line.BaseQuantity + QuantityEpsilon)
                        isOverReceipt = true;
                }
                if (isOverReceipt)
                {
                    if (actor?.HasPermission("purchase-orders.over-receive")
                        != true)
                        return Forbidden(
                            "این رسید از مقدار سفارش خرید بیشتر است و بیش‌دریافت بدون دسترسی ویژه‌ی «تأیید بیش‌دریافت» مجاز نیست.");
                    if (overReason is null)
                        return Bad("بیش‌دریافت سفارش خرید دلیل می‌خواهد.");
                }
            }

            // قفل انبار+کالای همه‌ی مقصدها با ترتیب ثابت تا با خروج FEFO و
            // رسید هم‌زمان تداخل و بن‌بست نسازد.
            await InventoryService.LockWarehouseProductsAsync(db,
                prepared.SelectMany(p => new[]
                {
                    (p.Destination.Id, p.Product.Id),
                    (p.QuarantineWarehouse?.Id ?? p.Destination.Id, p.Product.Id)
                }), ct);

            var now = DateTime.UtcNow;
            var receipt = new PurchaseReceipt
            {
                PurchaseOrderId = order?.Id,
                SupplierId = supplier.Id,
                WarehouseId = headerWarehouse.Id,
                ReceiptDate = receiptDate,
                Notes = notes,
                IsOverReceipt = isOverReceipt,
                OverReceiptReason = isOverReceipt ? overReason : null,
                WithoutOrderReason = order is null ? withoutOrderReason : null,
                CreatedByUserId = actor?.UserId,
                CreatedAt = now,
                IdempotencyKey = key
            };
            var sort = 0;
            foreach (var p in prepared)
            {
                receipt.Lines.Add(new PurchaseReceiptLine
                {
                    PurchaseOrderLineId = p.OrderLine?.Id,
                    ProductId = p.Product.Id,
                    Quantity = p.Input.Quantity,
                    Unit = PurchasingService.Trimmed(p.Input.Unit)
                        ?? p.OrderLine?.Unit ?? p.Product.Unit,
                    ConversionFactorToBase = p.Factor,
                    BaseQuantity = p.BaseQuantity,
                    RejectedQuantity = p.Input.RejectedQuantity,
                    RejectedBaseQuantity = p.RejectedBaseQuantity,
                    RejectedDisposition = p.Disposition,
                    RejectionReason =
                        PurchasingService.Trimmed(p.Input.RejectionReason),
                    QuarantineWarehouseId = p.QuarantineWarehouse?.Id,
                    WarehouseId = p.Destination.Id,
                    BatchCode = PurchasingService.Trimmed(p.Input.BatchCode),
                    ProductionDate = p.Input.ProductionDate,
                    ExpiryDate = p.Input.ExpiryDate,
                    UnitCost = p.UnitCost,
                    BaseUnitCost = p.BaseUnitCost,
                    OrderedBaseUnitCost = p.OrderedBaseUnitCost,
                    CostVarianceAmount = PurchasingService.Money(
                        (p.BaseUnitCost - p.OrderedBaseUnitCost) * p.BaseQuantity),
                    SortOrder = sort++
                });
            }
            db.PurchaseReceipts.Add(receipt);
            await db.SaveChangesAsync(ct);
            receipt.ReceiptNumber = $"GR-{receipt.Id:D6}";

            // ساخت بچ و موجودی با همان سازوکار رسید انبار؛ تأمین‌کننده‌ی
            // بچ از سفارش (یا رسید بدون سفارش) می‌آید و گردش دفتر به سند
            // رسید و سفارش ارجاع می‌دهد.
            var movementIndex = 0;
            for (var i = 0; i < prepared.Count; i++)
            {
                var p = prepared[i];
                var line = receipt.Lines[i];
                var needsBatch = p.Input.Quantity > 0
                    || p.Disposition == RejectedDispositions.Quarantine;
                if (!needsBatch)
                    continue;

                var batch = await ResolveBatchAsync(db, p, supplier.Id, ct);
                line.StockBatchId = batch.Id;

                if (p.BaseQuantity > 0)
                {
                    var balance = await InventoryService.EnsureBalanceAsync(
                        db, p.Destination.Id, p.Product.Id, batch.Id, ct);
                    balance.Quantity += p.BaseQuantity;
                    balance.UpdatedAt = now;
                    var movement = InventoryService.NewMovement(
                        p.Product, p.Destination, batch, "in",
                        MovementTypes.PurchaseReceipt, p.BaseQuantity,
                        balance.Quantity,
                        order is null
                            ? $"رسید خرید {receipt.ReceiptNumber} بدون سفارش از «{supplier.Name}»"
                            : $"رسید خرید {receipt.ReceiptNumber} برای سفارش {order.OrderNumber}",
                        p.Input.Quantity, line.Unit,
                        MovementKey(key, movementIndex++));
                    movement.ReferenceType = "PurchaseReceipt";
                    movement.ReferenceId = receipt.Id;
                    movement.CreatedByUserId = actor?.UserId;
                    db.StockMovements.Add(movement);
                    await db.SaveChangesAsync(ct);
                    line.StockMovementId = movement.Id;
                }

                if (p.Disposition == RejectedDispositions.Quarantine
                    && p.RejectedBaseQuantity > 0)
                {
                    var balance = await InventoryService.EnsureBalanceAsync(
                        db, p.QuarantineWarehouse!.Id, p.Product.Id, batch.Id, ct);
                    balance.Quantity += p.RejectedBaseQuantity;
                    balance.UpdatedAt = now;
                    var movement = InventoryService.NewMovement(
                        p.Product, p.QuarantineWarehouse, batch, "in",
                        MovementTypes.PurchaseReceipt, p.RejectedBaseQuantity,
                        balance.Quantity,
                        $"مقدار ردشده‌ی رسید {receipt.ReceiptNumber} به قرنطینه: {line.RejectionReason}",
                        p.Input.RejectedQuantity, line.Unit,
                        MovementKey(key, movementIndex++));
                    movement.ReferenceType = "PurchaseReceipt";
                    movement.ReferenceId = receipt.Id;
                    movement.CreatedByUserId = actor?.UserId;
                    db.StockMovements.Add(movement);
                    await db.SaveChangesAsync(ct);
                    line.RejectedStockMovementId = movement.Id;
                }
            }

            foreach (var productId in prepared.Select(p => p.Product.Id).Distinct())
                await InventoryService.SyncLegacyInventoryAsync(db, productId, ct);

            // به‌روزرسانی مقدار دریافتی و وضعیت سفارش از روی ردیف‌ها.
            if (order is not null)
            {
                foreach (var group in prepared
                    .Where(p => p.OrderLine is not null)
                    .GroupBy(p => p.OrderLine!.Id))
                    group.First().OrderLine!.ReceivedQuantity +=
                        group.Sum(p => p.BaseQuantity);
                var allReceived = order.Lines.All(l =>
                    l.ReceivedQuantity >= l.BaseQuantity - QuantityEpsilon);
                var anyReceived = order.Lines.Any(l => l.ReceivedQuantity > 0);
                order.Status = allReceived
                    ? PurchaseOrderStatuses.Received
                    : anyReceived
                        ? PurchaseOrderStatuses.PartiallyReceived
                        : PurchaseOrderStatuses.Confirmed;
                order.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            await AuditService.AppendAsync(db, actor,
                "purchase-receipts.create", "PurchaseReceipt",
                receipt.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    receiptNumber = receipt.ReceiptNumber,
                    purchaseOrderId = order?.Id,
                    orderNumber = order?.OrderNumber,
                    supplierId = supplier.Id,
                    acceptedBaseQuantity = receipt.Lines.Sum(l => l.BaseQuantity),
                    rejectedBaseQuantity =
                        receipt.Lines.Sum(l => l.RejectedBaseQuantity),
                    orderStatus = order?.Status
                }), ct: ct);
            if (isOverReceipt)
                await AuditService.AppendAsync(db, actor,
                    "purchase-orders.over-receive", "PurchaseReceipt",
                    receipt.Id.ToString(),
                    afterJson: AuditService.Json(new
                    {
                        receiptNumber = receipt.ReceiptNumber,
                        orderNumber = order?.OrderNumber
                    }),
                    reason: overReason, ct: ct);
            if (order is null)
                await AuditService.AppendAsync(db, actor,
                    "purchase-receipts.without-order", "PurchaseReceipt",
                    receipt.Id.ToString(),
                    afterJson: AuditService.Json(new
                    {
                        receiptNumber = receipt.ReceiptNumber,
                        supplierId = supplier.Id
                    }),
                    reason: withoutOrderReason, ct: ct);

            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            var loaded = await LoadReceiptAsync(db, receipt.Id, ct);
            var loadedOrder = order is null
                ? null
                : await PurchasingService.LoadOrderAsync(db, order.Id, ct);
            return new PurchaseReceiptResult(
                PurchasingStatus.Created, loaded, Order: loadedOrder);
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replayId = await db.PurchaseReceipts.AsNoTracking()
                .Where(r => r.IdempotencyKey == key)
                .Select(r => (int?)r.Id)
                .SingleOrDefaultAsync(ct);
            if (replayId is not null)
                return await ReplayAsync(db, replayId.Value, ct);
            throw;
        }
    }

    private static async Task<PurchaseReceiptResult> ReplayAsync(
        HasebDbContext db, int receiptId, CancellationToken ct)
    {
        var receipt = await LoadReceiptAsync(db, receiptId, ct);
        var order = receipt?.PurchaseOrderId is null
            ? null
            : await PurchasingService.LoadOrderAsync(
                db, receipt.PurchaseOrderId.Value, ct);
        return new PurchaseReceiptResult(
            PurchasingStatus.Replayed, receipt, Order: order);
    }

    // بچ رسید: همان قاعده‌ی رسید دستی انبار (بچ با کالا+کد+انقضا یکی
    // است)؛ هزینه و تأمین‌کننده‌ی بچ موجود فقط اگر خالی باشند کامل
    // می‌شوند تا سابقه‌ی بچ عوض نشود و بهای واقعی هر رسید روی ردیف خودش
    // می‌ماند.
    private static async Task<StockBatch> ResolveBatchAsync(
        HasebDbContext db, PreparedLine p, int supplierId, CancellationToken ct)
    {
        if (!p.Product.TrackBatch)
        {
            var system = await InventoryService.EnsureSystemBatchAsync(
                db, p.Product, ct);
            system.SupplierId ??= supplierId;
            system.UnitCost ??= p.BaseUnitCost;
            return system;
        }

        var batchCode = PurchasingService.Trimmed(p.Input.BatchCode)!;
        var batch = await db.StockBatches.SingleOrDefaultAsync(
            b => b.ProductId == p.Product.Id && b.BatchCode == batchCode
                && b.ExpiryDate == p.Input.ExpiryDate, ct);
        if (batch is null)
        {
            batch = new StockBatch
            {
                ProductId = p.Product.Id,
                BatchCode = batchCode,
                ProductionDate = p.Input.ProductionDate,
                ExpiryDate = p.Input.ExpiryDate,
                SupplierId = supplierId,
                ReceivedAt = DateTime.UtcNow,
                UnitCost = p.BaseUnitCost
            };
            db.StockBatches.Add(batch);
            await db.SaveChangesAsync(ct);
            return batch;
        }
        batch.UnitCost ??= p.BaseUnitCost;
        batch.SupplierId ??= supplierId;
        batch.ProductionDate ??= p.Input.ProductionDate;
        batch.IsActive = true;
        return batch;
    }
}
