using System.Security.Cryptography;
using System.Text;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// برگشت کالا به تأمین‌کننده (فاز C خرید؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md بخش ۲٫۶). برگشت وصل به ردیف
// رسید و بچ اصلی است و هنگام ثبت با گردش دفتر از انبار اصلی یا قرنطینه
// خارج می‌شود؛ مقدار برگشتی از مقدار دریافتی همان ردیف و موجودی قابل
// خروج همان بچ بیشتر نمی‌شود. اثر مالی (بستانکاری) فقط پس از تأیید روی
// مانده‌ی تأمین‌کننده می‌نشیند و مقدار ردشده‌ی قرنطینه‌ی رسید هم
// برگشت‌پذیر است.

public record PurchaseReturnLineRequest(
    int PurchaseReceiptLineId,
    decimal Quantity,
    string? Unit = null,
    string? SourceKind = null,
    int? WarehouseId = null,
    int? PurchaseInvoiceLineId = null);

public record PurchaseReturnRequest(
    int? SupplierId = null,
    string? Reason = null,
    IReadOnlyList<PurchaseReturnLineRequest>? Lines = null,
    string? Notes = null,
    string? IdempotencyKey = null);

public record PurchaseReturnResult(
    PurchasingStatus Status,
    PurchaseReturn? Return = null,
    string? Error = null);

public static class PurchaseReturnService
{
    private static PurchaseReturnResult Bad(string error) =>
        new(PurchasingStatus.BadRequest, Error: error);

    private static PurchaseReturnResult Conflict(string error) =>
        new(PurchasingStatus.Conflict, Error: error);

    private static PurchaseReturnResult NotFound(string error) =>
        new(PurchasingStatus.NotFound, Error: error);

    // کلید گردش دفتر از هش کلید سند ساخته می‌شود تا با کلید سندهای دیگر
    // تصادم نکند (همان الگوی رسید خرید).
    private static string? MovementKey(string? key, int lineIndex)
    {
        if (key is null)
            return null;
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes("purchase-return:" + key)))
            .ToLowerInvariant()[..32];
        return InventoryService.LineKey("PRT-" + hash, lineIndex);
    }

    public static async Task<PurchaseReturn?> LoadReturnAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.PurchaseReturns.AsNoTracking()
            .Include(r => r.Supplier)
            .Include(r => r.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id))
                .ThenInclude(l => l.Product)
            .Include(r => r.Lines).ThenInclude(l => l.Warehouse)
            .Include(r => r.Lines).ThenInclude(l => l.StockBatch)
            .Include(r => r.Lines).ThenInclude(l => l.PurchaseReceiptLine)
                .ThenInclude(rl => rl!.PurchaseReceipt)
            .SingleOrDefaultAsync(r => r.Id == id, ct);

    // مقدار برگشت‌خورده‌ی تجمعی هر ردیف رسید به تفکیک منشأ؛ هر سه وضعیت
    // شمرده می‌شوند چون کالا در هر حال از انبار خارج شده است.
    internal static async Task<Dictionary<(int ReceiptLineId, string SourceKind), decimal>>
        ReturnedByReceiptLineAsync(
            HasebDbContext db, IReadOnlyCollection<int> receiptLineIds,
            CancellationToken ct)
    {
        var rows = await db.PurchaseReturnLines.AsNoTracking()
            .Where(l => receiptLineIds.Contains(l.PurchaseReceiptLineId))
            .GroupBy(l => new { l.PurchaseReceiptLineId, l.SourceKind })
            .Select(g => new
            {
                g.Key.PurchaseReceiptLineId,
                g.Key.SourceKind,
                Quantity = g.Sum(l => l.BaseQuantity)
            })
            .ToListAsync(ct);
        return rows.ToDictionary(
            r => (r.PurchaseReceiptLineId, r.SourceKind), r => r.Quantity);
    }

    private record PreparedLine(
        PurchaseReturnLineRequest Input,
        PurchaseReceiptLine ReceiptLine,
        Warehouse SourceWarehouse,
        string SourceKind,
        string Unit,
        decimal Factor,
        decimal BaseQuantity,
        decimal TaxRatePercent,
        decimal CreditAmount);

    public static async Task<PurchaseReturnResult> CreateAsync(
        HasebDbContext db, PurchaseReturnRequest input,
        PurchasingSettings settings,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = PurchasingService.Trimmed(input.Reason);
        if (reason is null)
            return Bad("دلیل برگشت کالا به تأمین‌کننده الزامی است.");
        if (reason.Length > 500)
            return Bad("دلیل برگشت کالا حداکثر ۵۰۰ نویسه می‌تواند باشد.");
        var notes = PurchasingService.Trimmed(input.Notes);
        if ((notes?.Length ?? 0) > 1000)
            return Bad("یادداشت برگشت کالا حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        if (input.Lines is null || input.Lines.Count == 0)
            return Bad("برگشت کالا دست‌کم یک ردیف می‌خواهد.");
        foreach (var line in input.Lines)
        {
            if (line.PurchaseReceiptLineId <= 0)
                return Bad("هر ردیف برگشت باید به ردیف رسید خرید وصل باشد.");
            if (line.Quantity <= 0)
                return Bad("مقدار هر ردیف برگشت باید مثبت باشد.");
            var sourceKind = PurchasingService.Trimmed(line.SourceKind)
                ?? PurchaseReturnSourceKinds.Accepted;
            if (!PurchaseReturnSourceKinds.IsValid(sourceKind))
                return Bad("منشأ مقدار برگشتی معتبر نیست؛ پذیرفته‌شده یا ردشده‌ی قرنطینه باشد.");
        }

        if (key is not null)
        {
            var replayId = await db.PurchaseReturns.AsNoTracking()
                .Where(r => r.IdempotencyKey == key)
                .Select(r => (int?)r.Id)
                .SingleOrDefaultAsync(ct);
            if (replayId is not null)
                return new PurchaseReturnResult(PurchasingStatus.Replayed,
                    await LoadReturnAsync(db, replayId.Value, ct));
        }

        var receiptLineIds = input.Lines
            .Select(l => l.PurchaseReceiptLineId).Distinct().ToList();
        var references = await db.PurchaseReceiptLines.AsNoTracking()
            .Where(l => receiptLineIds.Contains(l.Id))
            .Select(l => new
            {
                l.Id,
                SupplierId = l.PurchaseReceipt!.SupplierId
            })
            .ToListAsync(ct);
        if (references.Count != receiptLineIds.Count)
            return NotFound("ردیف رسید یکی از ردیف‌های برگشت پیدا نشد.");
        var supplierIds = references.Select(r => r.SupplierId)
            .Distinct().ToList();
        if (supplierIds.Count != 1)
            return Bad("همه‌ی ردیف‌های برگشت باید از یک تأمین‌کننده باشند.");
        var supplierId = supplierIds[0];
        if (input.SupplierId is not null && input.SupplierId != supplierId)
            return Bad("تأمین‌کننده‌ی برگشت با تأمین‌کننده‌ی رسیدها یکی نیست.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await SupplierFinanceService.LockSupplierAsync(
                db, supplierId, ct);
            db.ChangeTracker.Clear();
            if (key is not null)
            {
                var replayId = await db.PurchaseReturns.AsNoTracking()
                    .Where(r => r.IdempotencyKey == key)
                    .Select(r => (int?)r.Id)
                    .SingleOrDefaultAsync(ct);
                if (replayId is not null)
                {
                    await tx.CommitAsync(ct);
                    db.ChangeTracker.Clear();
                    return new PurchaseReturnResult(
                        PurchasingStatus.Replayed,
                        await LoadReturnAsync(db, replayId.Value, ct));
                }
            }

            var supplier = await db.Suppliers.SingleOrDefaultAsync(
                s => s.Id == supplierId, ct);
            if (supplier is null)
                return NotFound("تأمین‌کننده پیدا نشد.");
            var receiptLines = await db.PurchaseReceiptLines
                .Include(l => l.Product)
                .Include(l => l.PurchaseOrderLine)
                .Include(l => l.PurchaseReceipt)
                .Include(l => l.StockBatch)
                .Where(l => receiptLineIds.Contains(l.Id))
                .ToDictionaryAsync(l => l.Id, ct);
            var invoiceLineIds = input.Lines
                .Where(l => l.PurchaseInvoiceLineId is not null)
                .Select(l => l.PurchaseInvoiceLineId!.Value)
                .Distinct().ToList();
            var invoiceLines = invoiceLineIds.Count == 0
                ? new Dictionary<int, PurchaseInvoiceLine>()
                : await db.PurchaseInvoiceLines.AsNoTracking()
                    .Where(l => invoiceLineIds.Contains(l.Id))
                    .ToDictionaryAsync(l => l.Id, ct);
            if (invoiceLines.Count != invoiceLineIds.Count)
                return NotFound("ردیف فاکتور یکی از ردیف‌های برگشت پیدا نشد.");

            var prepared = new List<PreparedLine>();
            foreach (var item in input.Lines)
            {
                var receiptLine = receiptLines[item.PurchaseReceiptLineId];
                var product = receiptLine.Product!;
                var sourceKind = PurchasingService.Trimmed(item.SourceKind)
                    ?? PurchaseReturnSourceKinds.Accepted;
                if (receiptLine.StockBatchId is null)
                    return Conflict(
                        "این ردیف رسید بچ و موجودی ندارد و برگشت‌پذیر نیست.");
                if (sourceKind
                        == PurchaseReturnSourceKinds.RejectedQuarantine
                    && (receiptLine.RejectedDisposition
                            != RejectedDispositions.Quarantine
                        || receiptLine.QuarantineWarehouseId is null
                        || receiptLine.RejectedBaseQuantity <= 0))
                    return Bad(
                        "این ردیف رسید مقدار ردشده‌ی قرنطینه ندارد؛ منشأ برگشت را پذیرفته‌شده انتخاب کنید.");

                var unit = PurchasingService.Trimmed(item.Unit)
                    ?? receiptLine.Unit;
                decimal factor;
                if (unit == receiptLine.Unit)
                    factor = receiptLine.ConversionFactorToBase;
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
                var baseQuantity = PurchaseReceiptService.RoundQuantity(
                    item.Quantity * factor);

                var sourceWarehouseId = item.WarehouseId
                    ?? (sourceKind
                            == PurchaseReturnSourceKinds.RejectedQuarantine
                        ? receiptLine.QuarantineWarehouseId!.Value
                        : receiptLine.WarehouseId);
                var sourceWarehouse = await db.Warehouses
                    .SingleOrDefaultAsync(w => w.Id == sourceWarehouseId, ct);
                if (sourceWarehouse is null)
                    return NotFound("انبار مبدأ برگشت پیدا نشد.");
                if (!sourceWarehouse.IsActive)
                    return Conflict(
                        $"انبار «{sourceWarehouse.Name}» غیرفعال است و برگشت از آن ممکن نیست.");
                if (sourceWarehouse.Type is not (WarehouseTypes.Main
                        or WarehouseTypes.Quarantine))
                    return Bad(
                        "برگشت به تأمین‌کننده فقط از انبار اصلی یا قرنطینه انجام می‌شود، نه انبار در راه.");

                PurchaseInvoiceLine? invoiceLine = null;
                if (item.PurchaseInvoiceLineId is not null)
                {
                    invoiceLine = invoiceLines[item.PurchaseInvoiceLineId.Value];
                    if (invoiceLine.PurchaseReceiptLineId
                        != receiptLine.Id)
                        return Bad(
                            "ردیف فاکتور انتخاب‌شده متعلق به این ردیف رسید نیست.");
                }
                var taxRate = invoiceLine?.TaxRatePercent
                    ?? receiptLine.PurchaseOrderLine?.TaxRatePercent
                    ?? product.TaxRatePercent
                    ?? settings.TaxRatePercent;
                var net = PurchasingService.Money(
                    baseQuantity * receiptLine.BaseUnitCost);
                var credit = net + PurchasingService.Money(
                    net * taxRate / 100m);
                prepared.Add(new PreparedLine(
                    item, receiptLine, sourceWarehouse, sourceKind, unit,
                    factor, baseQuantity, taxRate, credit));
            }

            // سقف مقدار برگشتی هر ردیف رسید و منشأ: از مقدار دریافتی
            // همان بخش بیشتر نمی‌شود، حتی اگر موجودی بچ از رسید دیگری
            // آمده باشد.
            var alreadyReturned = await ReturnedByReceiptLineAsync(
                db, receiptLineIds, ct);
            foreach (var group in prepared.GroupBy(
                         p => (p.ReceiptLine.Id, p.SourceKind)))
            {
                var receiptLine = group.First().ReceiptLine;
                var cap = group.Key.SourceKind
                        == PurchaseReturnSourceKinds.RejectedQuarantine
                    ? receiptLine.RejectedBaseQuantity
                    : receiptLine.BaseQuantity;
                var total = alreadyReturned.GetValueOrDefault(group.Key)
                    + group.Sum(p => p.BaseQuantity);
                if (total > cap + PurchaseReceiptService.QuantityEpsilon)
                    return Conflict(
                        $"مقدار برگشتی ردیف رسید {receiptLine.PurchaseReceipt!.ReceiptNumber} از مقدار دریافتی آن ({cap:0.###} {receiptLine.Product!.Unit}) بیشتر می‌شود؛ برگشت بیش از دریافتی مجاز نیست.");
            }

            await InventoryService.LockWarehouseProductsAsync(db,
                prepared.Select(p =>
                    (p.SourceWarehouse.Id, p.ReceiptLine.ProductId)), ct);

            // موجودی قابل خروج همان بچ در همان انبار (فیزیکی منهای
            // رزروشده) سقف دوم است؛ موجودی منفی هرگز ساخته نمی‌شود.
            var balanceGroups = prepared.GroupBy(p => (
                p.SourceWarehouse.Id, p.ReceiptLine.ProductId,
                p.ReceiptLine.StockBatchId!.Value));
            var balances = new Dictionary<(int, int, int), InventoryBalance>();
            foreach (var group in balanceGroups)
            {
                var (warehouseId, productId, batchId) = group.Key;
                var balance = await db.InventoryBalances
                    .Include(b => b.StockBatch)
                    .SingleOrDefaultAsync(b =>
                        b.WarehouseId == warehouseId
                        && b.ProductId == productId
                        && b.StockBatchId == batchId, ct);
                var needed = group.Sum(p => p.BaseQuantity);
                var available = balance is null
                    ? 0m
                    : balance.Quantity - balance.ReservedQuantity;
                if (needed > available
                        + PurchaseReceiptService.QuantityEpsilon)
                {
                    var first = group.First();
                    return Conflict(
                        $"موجودی قابل خروج بچ «{first.ReceiptLine.BatchCode ?? first.ReceiptLine.StockBatch?.BatchCode}» کالا «{first.ReceiptLine.Product!.Name}» در «{first.SourceWarehouse.Name}» {Math.Max(0, available):0.###} {first.ReceiptLine.Product.Unit} است و برگشت {needed:0.###} ممکن نیست.");
                }
                balances[group.Key] = balance!;
            }

            var now = DateTime.UtcNow;
            var purchaseReturn = new PurchaseReturn
            {
                SupplierId = supplierId,
                Status = PurchaseReturnStatuses.PendingApproval,
                Reason = reason,
                Notes = notes,
                TotalCreditAmount = prepared.Sum(p => p.CreditAmount),
                CreditAmount = 0,
                CreatedByUserId = actor?.UserId,
                CreatedAt = now,
                IdempotencyKey = key
            };
            var sort = 0;
            foreach (var p in prepared)
            {
                purchaseReturn.Lines.Add(new PurchaseReturnLine
                {
                    PurchaseReceiptLineId = p.ReceiptLine.Id,
                    PurchaseOrderLineId = p.ReceiptLine.PurchaseOrderLineId,
                    PurchaseInvoiceLineId = p.Input.PurchaseInvoiceLineId,
                    ProductId = p.ReceiptLine.ProductId,
                    WarehouseId = p.SourceWarehouse.Id,
                    StockBatchId = p.ReceiptLine.StockBatchId,
                    SourceKind = p.SourceKind,
                    Quantity = p.Input.Quantity,
                    Unit = p.Unit,
                    ConversionFactorToBase = p.Factor,
                    BaseQuantity = p.BaseQuantity,
                    BaseUnitCost = p.ReceiptLine.BaseUnitCost,
                    TaxRatePercent = p.TaxRatePercent,
                    CreditAmount = p.CreditAmount,
                    SortOrder = sort++
                });
            }
            db.PurchaseReturns.Add(purchaseReturn);
            await db.SaveChangesAsync(ct);
            purchaseReturn.ReturnNumber = $"PRT-{purchaseReturn.Id:D6}";

            var movementIndex = 0;
            for (var i = 0; i < prepared.Count; i++)
            {
                var p = prepared[i];
                var line = purchaseReturn.Lines[i];
                var balance = balances[(
                    p.SourceWarehouse.Id, p.ReceiptLine.ProductId,
                    p.ReceiptLine.StockBatchId!.Value)];
                balance.Quantity -= p.BaseQuantity;
                balance.UpdatedAt = now;
                var movement = InventoryService.NewMovement(
                    p.ReceiptLine.Product!, p.SourceWarehouse,
                    p.ReceiptLine.StockBatch!, "out",
                    MovementTypes.PurchaseReturn, p.BaseQuantity,
                    balance.Quantity,
                    $"برگشت {purchaseReturn.ReturnNumber} به تأمین‌کننده «{supplier.Name}» از رسید {p.ReceiptLine.PurchaseReceipt!.ReceiptNumber}: {reason}",
                    p.Input.Quantity, p.Unit,
                    MovementKey(key, movementIndex++));
                movement.ReferenceType = "PurchaseReturn";
                movement.ReferenceId = purchaseReturn.Id;
                movement.CreatedByUserId = actor?.UserId;
                db.StockMovements.Add(movement);
                await db.SaveChangesAsync(ct);
                line.StockMovementId = movement.Id;
            }
            foreach (var productId in prepared
                         .Select(p => p.ReceiptLine.ProductId).Distinct())
                await InventoryService.SyncLegacyInventoryAsync(
                    db, productId, ct);
            await db.SaveChangesAsync(ct);
            await AuditService.AppendAsync(db, actor,
                "purchase-returns.create", "PurchaseReturn",
                purchaseReturn.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    returnNumber = purchaseReturn.ReturnNumber,
                    supplierId,
                    totalCreditAmount = purchaseReturn.TotalCreditAmount,
                    lineCount = prepared.Count
                }),
                reason: reason, ct: ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return new PurchaseReturnResult(PurchasingStatus.Created,
                await LoadReturnAsync(db, purchaseReturn.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replayId = await db.PurchaseReturns.AsNoTracking()
                .Where(r => r.IdempotencyKey == key)
                .Select(r => (int?)r.Id)
                .SingleOrDefaultAsync(ct);
            if (replayId is not null)
                return new PurchaseReturnResult(PurchasingStatus.Replayed,
                    await LoadReturnAsync(db, replayId.Value, ct));
            throw;
        }
    }

    // تأیید یا رد بستانکاری برگشت؛ خروج انبار هنگام ثبت انجام شده و
    // این تصمیم فقط اثر مالی را تعیین می‌کند. پس از تأیید، بستانکاری
    // روی فاکتورهای باز (به‌جز دارای مغایرت) اعمال می‌شود.
    public static async Task<PurchaseReturnResult> DecideAsync(
        HasebDbContext db, int returnId, bool approve, string? notes,
        string? idempotencyKey,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            idempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var decisionNotes = PurchasingService.Trimmed(notes);
        if ((decisionNotes?.Length ?? 0) > 1000)
            return Bad("توضیح تصمیم برگشت حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        if (!approve && decisionNotes is null)
            return Bad("رد بستانکاری برگشت کالا دلیل می‌خواهد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.PurchaseReturns.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == returnId, ct);
        if (existing is null)
            return NotFound("سند برگشت کالا پیدا نشد.");
        await SupplierFinanceService.LockSupplierAsync(
            db, existing.SupplierId, ct);
        db.ChangeTracker.Clear();
        var purchaseReturn = await db.PurchaseReturns
            .SingleOrDefaultAsync(r => r.Id == returnId, ct);
        if (purchaseReturn is null)
            return NotFound("سند برگشت کالا پیدا نشد.");
        if (purchaseReturn.Status
            != PurchaseReturnStatuses.PendingApproval)
        {
            var sameDecision = approve
                ? purchaseReturn.Status == PurchaseReturnStatuses.Approved
                : purchaseReturn.Status == PurchaseReturnStatuses.Rejected;
            if (sameDecision && key is not null
                && purchaseReturn.DecideIdempotencyKey == key)
            {
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return new PurchaseReturnResult(PurchasingStatus.Replayed,
                    await LoadReturnAsync(db, returnId, ct));
            }
            return Conflict(
                $"برگشت {purchaseReturn.ReturnNumber} در وضعیت «{PurchaseReturnStatuses.Label(purchaseReturn.Status)}» است و تصمیم دوباره روی آن ممکن نیست.");
        }

        var now = DateTime.UtcNow;
        purchaseReturn.Status = approve
            ? PurchaseReturnStatuses.Approved
            : PurchaseReturnStatuses.Rejected;
        purchaseReturn.CreditAmount = approve
            ? purchaseReturn.TotalCreditAmount : 0m;
        purchaseReturn.DecidedByUserId = actor?.UserId;
        purchaseReturn.DecidedAt = now;
        purchaseReturn.DecisionNotes = decisionNotes;
        purchaseReturn.DecideIdempotencyKey = key;
        await db.SaveChangesAsync(ct);
        if (approve && purchaseReturn.CreditAmount > 0)
            await SupplierFinanceService.AutoApplyCreditAsync(
                db, purchaseReturn.SupplierId, null, ct, actor);
        await AuditService.AppendAsync(db, actor,
            approve ? "purchase-returns.approve" : "purchase-returns.reject",
            "PurchaseReturn", purchaseReturn.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                returnNumber = purchaseReturn.ReturnNumber,
                supplierId = purchaseReturn.SupplierId,
                creditAmount = purchaseReturn.CreditAmount
            }),
            reason: decisionNotes, ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new PurchaseReturnResult(PurchasingStatus.Ok,
            await LoadReturnAsync(db, returnId, ct));
    }
}

// پیشنهاد سفارش مجدد فقط‌خواندنی: کالاهایی که موجودی قابل فروششان
// (فیزیکی منهای رزروشده، بدون بچ منقضی، در انبار اصلی) به حداقل رسیده
// یا پایین‌تر است، با مقدار پیشنهادی تا پوشش چندبرابر حداقل و آخرین
// تأمین‌کننده و بهای خرید. هیچ سفارش خریدی خودکار ساخته نمی‌شود.
public record ReorderSuggestion(
    int ProductId,
    string ProductCode,
    string ProductName,
    string BaseUnit,
    int WarehouseId,
    string WarehouseName,
    decimal PhysicalQuantity,
    decimal ReservedQuantity,
    decimal ExpiredQuantity,
    decimal AvailableQuantity,
    decimal MinimumQuantity,
    decimal ShortageQuantity,
    decimal SuggestedQuantity,
    int? LastSupplierId,
    string? LastSupplierCode,
    string? LastSupplierName,
    decimal? LastBaseUnitCost,
    string? LastSourceNumber,
    DateOnly? LastSourceDate);

public static class ReorderSuggestionService
{
    public static async Task<(List<ReorderSuggestion>? Items, string? Error)>
        ListAsync(
            HasebDbContext db, int? warehouseId, decimal coverFactor,
            CancellationToken ct = default)
    {
        if (coverFactor is < 1 or > 10)
            return (null,
                "ضریب پوشش پیشنهاد سفارش باید بین ۱ تا ۱۰ باشد (پیش‌فرض ۲، یعنی رساندن موجودی به دو برابر حداقل).");
        var warehouses = await db.Warehouses.AsNoTracking()
            .Where(w => w.Type == WarehouseTypes.Main && w.IsActive
                && (warehouseId == null || w.Id == warehouseId))
            .ToListAsync(ct);
        if (warehouseId is not null && warehouses.Count == 0)
            return (null,
                "انبار انتخاب‌شده انبار اصلی فعال نیست؛ پیشنهاد سفارش فقط برای انبار اصلی است.");
        var warehouseIds = warehouses.Select(w => w.Id).ToList();

        var settings = await db.WarehouseProductSettings.AsNoTracking()
            .Include(s => s.Warehouse)
            .Include(s => s.Product)
            .Where(s => s.MinimumQuantity > 0
                && warehouseIds.Contains(s.WarehouseId)
                && s.Product!.IsActive)
            .ToListAsync(ct);
        // دوره گذار: حداقل جدول قدیمی موجودی برای انبار اصلی پیش‌فرض،
        // اگر تنظیم انباری ندارد (همان قاعده‌ی هشدار کمبود).
        var main = warehouses.FirstOrDefault(w => w.Code == "MAIN");
        if (main is not null)
        {
            var covered = settings
                .Select(s => (s.WarehouseId, s.ProductId)).ToHashSet();
            var legacy = await db.Inventories.AsNoTracking()
                .Include(i => i.Product)
                .Where(i => i.MinimumQuantity > 0 && i.Product!.IsActive)
                .ToListAsync(ct);
            foreach (var item in legacy.Where(
                         i => !covered.Contains((main.Id, i.ProductId))))
                settings.Add(new WarehouseProductSetting
                {
                    WarehouseId = main.Id,
                    ProductId = item.ProductId,
                    MinimumQuantity = item.MinimumQuantity,
                    Warehouse = main,
                    Product = item.Product
                });
        }
        if (settings.Count == 0)
            return (new List<ReorderSuggestion>(), null);

        var productIds = settings.Select(s => s.ProductId)
            .Distinct().ToList();
        var balances = await db.InventoryBalances.AsNoTracking()
            .Include(b => b.StockBatch)
            .Where(b => warehouseIds.Contains(b.WarehouseId)
                && productIds.Contains(b.ProductId))
            .ToListAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var suggestions = new List<ReorderSuggestion>();
        foreach (var setting in settings)
        {
            var own = balances.Where(b =>
                b.WarehouseId == setting.WarehouseId
                && b.ProductId == setting.ProductId).ToList();
            var sellable = own.Where(b =>
                b.StockBatch!.ExpiryDate is null
                || b.StockBatch.ExpiryDate >= today).ToList();
            var available = sellable.Sum(
                b => Math.Max(0, b.Quantity - b.ReservedQuantity));
            if (available > setting.MinimumQuantity)
                continue;
            var product = setting.Product!;
            suggestions.Add(new ReorderSuggestion(
                product.Id, product.Code, product.Name, product.Unit,
                setting.WarehouseId, setting.Warehouse!.Name,
                own.Sum(b => b.Quantity),
                sellable.Sum(b => b.ReservedQuantity),
                own.Where(b => b.StockBatch!.ExpiryDate is not null
                        && b.StockBatch.ExpiryDate < today)
                    .Sum(b => b.Quantity),
                available, setting.MinimumQuantity,
                PurchaseReceiptService.RoundQuantity(
                    setting.MinimumQuantity - available),
                PurchaseReceiptService.RoundQuantity(Math.Max(0,
                    setting.MinimumQuantity * coverFactor - available)),
                null, null, null, null, null, null));
        }

        // آخرین تأمین‌کننده و بها: تازه‌ترین ردیف رسید خرید، و اگر رسیدی
        // نیست تازه‌ترین ردیف سفارش خرید لغونشده.
        var result = new List<ReorderSuggestion>();
        foreach (var suggestion in suggestions)
        {
            var lastReceipt = await db.PurchaseReceiptLines.AsNoTracking()
                .Include(l => l.PurchaseReceipt)
                    .ThenInclude(r => r!.Supplier)
                .Where(l => l.ProductId == suggestion.ProductId
                    && l.BaseQuantity > 0)
                .OrderByDescending(l => l.PurchaseReceipt!.CreatedAt)
                .ThenByDescending(l => l.Id)
                .FirstOrDefaultAsync(ct);
            if (lastReceipt is not null)
            {
                result.Add(suggestion with
                {
                    LastSupplierId = lastReceipt.PurchaseReceipt!.SupplierId,
                    LastSupplierCode =
                        lastReceipt.PurchaseReceipt.Supplier?.Code,
                    LastSupplierName =
                        lastReceipt.PurchaseReceipt.Supplier?.Name,
                    LastBaseUnitCost = lastReceipt.BaseUnitCost,
                    LastSourceNumber =
                        lastReceipt.PurchaseReceipt.ReceiptNumber,
                    LastSourceDate = lastReceipt.PurchaseReceipt.ReceiptDate
                });
                continue;
            }
            var lastOrder = await db.PurchaseOrderLines.AsNoTracking()
                .Include(l => l.PurchaseOrder)
                    .ThenInclude(o => o!.Supplier)
                .Where(l => l.ProductId == suggestion.ProductId
                    && l.PurchaseOrder!.Status
                        != PurchaseOrderStatuses.Cancelled)
                .OrderByDescending(l => l.PurchaseOrder!.CreatedAt)
                .ThenByDescending(l => l.Id)
                .FirstOrDefaultAsync(ct);
            result.Add(lastOrder is null
                ? suggestion
                : suggestion with
                {
                    LastSupplierId = lastOrder.PurchaseOrder!.SupplierId,
                    LastSupplierCode = lastOrder.PurchaseOrder.Supplier?.Code,
                    LastSupplierName = lastOrder.PurchaseOrder.Supplier?.Name,
                    LastBaseUnitCost = lastOrder.BaseUnitCost,
                    LastSourceNumber = lastOrder.PurchaseOrder.OrderNumber,
                    LastSourceDate = DateOnly.FromDateTime(
                        lastOrder.PurchaseOrder.CreatedAt)
                });
        }
        return (result
            .OrderBy(s => s.MinimumQuantity == 0
                ? 0
                : s.AvailableQuantity / s.MinimumQuantity)
            .ThenBy(s => s.ProductCode)
            .ToList(), null);
    }
}
