using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// فاکتور خرید و تطبیق سه‌جانبه (فاز B خرید و تأمین‌کنندگان؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md بخش‌های ۲٫۴ و ۴). فاکتور هنگام
// ثبت نهایی می‌شود، حذف و ویرایش ندارد و اصلاحش فقط با سند برگشتی
// (بستانکاری) است. مانده‌ی تأمین‌کننده همیشه محاسبه‌ای است: جمع اسناد
// فاکتور نهایی منهای سندهای برگشتی؛ پرداخت در فاز C از آن کم می‌شود.

public record PurchaseInvoiceLineRequest(
    int PurchaseReceiptLineId,
    decimal Quantity,
    string? Unit = null,
    decimal? UnitCost = null,
    decimal DiscountPercent = 0,
    decimal? TaxRatePercent = null);

public record PurchaseInvoiceRequest(
    int? SupplierId = null,
    string? SupplierInvoiceNumber = null,
    DateOnly? IssueDate = null,
    IReadOnlyList<PurchaseInvoiceLineRequest>? Lines = null,
    string? Notes = null,
    string? MatchExceptionReason = null,
    string? IdempotencyKey = null);

public record PurchaseInvoiceResult(
    PurchasingStatus Status,
    PurchaseInvoice? Invoice = null,
    string? Error = null);

// یک ردیف تطبیق سه‌جانبه: سفارش، رسید و فاکتور کنار هم با مغایرت‌ها.
public record ThreeWayMatchLine(
    int? PurchaseOrderLineId,
    int ProductId,
    string? ProductCode,
    string? ProductName,
    string BaseUnit,
    decimal OrderedBaseQuantity,
    decimal ReceivedBaseQuantity,
    decimal InvoicedBaseQuantity,
    decimal QuantityVariance,
    decimal OrderedBaseUnitCost,
    decimal? LastInvoicedBaseUnitCost,
    decimal UnitCostVariancePercent,
    bool HasQuantityVariance,
    bool HasPriceVariance,
    bool HasVariance);

public record ThreeWayMatchSummary(
    int? PurchaseOrderId,
    string? OrderNumber,
    string MatchStatus,
    decimal PriceTolerancePercent,
    IReadOnlyList<ThreeWayMatchLine> Lines);

public record SupplierPayableSummary(
    int SupplierId,
    decimal TotalInvoiced,
    decimal TotalCreditNotes,
    decimal PayableBalance,
    int OpenInvoiceCount,
    decimal OpenInvoiceAmount,
    int OverdueInvoiceCount,
    decimal OverdueAmount,
    // فاز C: پرداخت‌های برگشت‌نخورده، بستانکاری برگشت‌های تأییدشده و
    // پیش‌پرداخت/بستانکاری مصرف‌نشده. مانده = فاکتورها − سندهای برگشتی
    // − بستانکاری برگشت − پرداخت‌ها و برابر مانده‌ی فاکتورهای باز منهای
    // بستانکاری مصرف‌نشده است.
    decimal TotalPayments = 0,
    decimal TotalReturnCredits = 0,
    decimal PrepaymentBalance = 0);

public static class PurchaseInvoiceService
{
    // فضای نام قفل سریالی‌کردن ثبت فاکتور هر تأمین‌کننده تا محاسبه‌ی
    // مقدار فاکتورشده‌ی تجمعی و شماره‌ی تکراری در مسابقه‌ی هم‌زمانی
    // درست بماند (شاخص یکتا پشتوانه است).
    private const int SupplierInvoiceLockNamespace = 727005;
    private const int InvoiceLockNamespace = 727006;

    private static PurchaseInvoiceResult Bad(string error) =>
        new(PurchasingStatus.BadRequest, Error: error);

    private static PurchaseInvoiceResult Conflict(string error) =>
        new(PurchasingStatus.Conflict, Error: error);

    private static PurchaseInvoiceResult Forbidden(string error) =>
        new(PurchasingStatus.Forbidden, Error: error);

    private static PurchaseInvoiceResult NotFound(string error) =>
        new(PurchasingStatus.NotFound, Error: error);

    private static async Task LockAsync(
        HasebDbContext db, int lockNamespace, int id, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { lockNamespace, id }, ct);
    }

    public static async Task<PurchaseInvoice?> LoadInvoiceAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.PurchaseInvoices
            .Include(i => i.Supplier)
            .Include(i => i.PurchaseOrder)
            .Include(i => i.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id))
                .ThenInclude(l => l.Product)
            .Include(i => i.Lines).ThenInclude(l => l.PurchaseReceiptLine)
                .ThenInclude(rl => rl!.PurchaseReceipt)
            .SingleOrDefaultAsync(i => i.Id == id, ct);

    // مقدار فاکتورشده‌ی تجمعی هر ردیف رسید از فاکتورهای نهاییِ
    // برگشت‌نخورده؛ فاکتور برگشت‌خورده با سند برگشتی خنثی شده و دوباره
    // قابل فاکتور است.
    private static async Task<Dictionary<int, decimal>> InvoicedByReceiptLineAsync(
        HasebDbContext db, IReadOnlyCollection<int> receiptLineIds,
        CancellationToken ct)
    {
        var rows = await db.PurchaseInvoiceLines.AsNoTracking()
            .Where(l => l.PurchaseReceiptLineId != null
                && receiptLineIds.Contains(l.PurchaseReceiptLineId.Value)
                && l.PurchaseInvoice!.DocumentType
                    == PurchaseInvoiceDocumentTypes.Invoice
                && l.PurchaseInvoice.Status
                    == PurchaseInvoiceStatuses.Finalized)
            .GroupBy(l => l.PurchaseReceiptLineId!.Value)
            .Select(g => new { Id = g.Key, Quantity = g.Sum(l => l.BaseQuantity) })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.Quantity);
    }

    public static async Task<PurchaseInvoiceResult> CreateAsync(
        HasebDbContext db, PurchaseInvoiceRequest input,
        PurchasingSettings settings,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var supplierInvoiceNumber =
            PurchasingService.Trimmed(input.SupplierInvoiceNumber);
        if (supplierInvoiceNumber is null || supplierInvoiceNumber.Length > 100)
            return Bad("شماره‌ی فاکتور نزد تأمین‌کننده الزامی است و حداکثر ۱۰۰ نویسه می‌تواند باشد.");
        if (input.Lines is null || input.Lines.Count == 0)
            return Bad("فاکتور خرید دست‌کم یک ردیف کالا می‌خواهد.");
        var notes = PurchasingService.Trimmed(input.Notes);
        var exceptionReason =
            PurchasingService.Trimmed(input.MatchExceptionReason);
        if ((notes?.Length ?? 0) > 1000)
            return Bad("یادداشت فاکتور خرید حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        if ((exceptionReason?.Length ?? 0) > 500)
            return Bad("دلیل استثنای تطبیق حداکثر ۵۰۰ نویسه می‌تواند باشد.");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var issueDate = input.IssueDate ?? today;
        if (issueDate > today)
            return Bad("تاریخ صدور فاکتور خرید نمی‌تواند در آینده باشد.");
        foreach (var item in input.Lines)
        {
            if (item.Quantity <= 0)
                return Bad("مقدار هر ردیف فاکتور خرید باید مثبت باشد.");
            if (item.UnitCost is < 0)
                return Bad("بهای واحد ردیف فاکتور خرید نمی‌تواند منفی باشد.");
            if (item.DiscountPercent is < 0 or > 100)
                return Bad("درصد تخفیف ردیف فاکتور باید بین ۰ تا ۱۰۰ باشد.");
            if (item.TaxRatePercent is < 0 or > 100)
                return Bad("نرخ مالیات ردیف فاکتور باید بین ۰ تا ۱۰۰ باشد.");
        }

        if (key is not null)
        {
            var replayId = await db.PurchaseInvoices.AsNoTracking()
                .Where(i => i.IdempotencyKey == key)
                .Select(i => (int?)i.Id)
                .SingleOrDefaultAsync(ct);
            if (replayId is not null)
                return new PurchaseInvoiceResult(PurchasingStatus.Replayed,
                    await LoadInvoiceAsync(db, replayId.Value, ct));
        }

        // مرجع ردیف‌ها پیش از قفل خوانده می‌شود تا قفل سفارش و تأمین‌کننده
        // با ترتیب ثابت گرفته شود.
        var receiptLineIds = input.Lines
            .Select(l => l.PurchaseReceiptLineId).Distinct().ToList();
        var references = await db.PurchaseReceiptLines.AsNoTracking()
            .Where(l => receiptLineIds.Contains(l.Id))
            .Select(l => new
            {
                l.Id,
                SupplierId = l.PurchaseReceipt!.SupplierId,
                PurchaseOrderId = l.PurchaseReceipt.PurchaseOrderId
            })
            .ToListAsync(ct);
        if (references.Count != receiptLineIds.Count)
            return NotFound("ردیف رسید یکی از ردیف‌های فاکتور پیدا نشد.");
        var supplierIds = references.Select(r => r.SupplierId).Distinct().ToList();
        if (supplierIds.Count != 1)
            return Bad("همه‌ی ردیف‌های فاکتور خرید باید از یک تأمین‌کننده باشند.");
        var supplierId = supplierIds[0];
        if (input.SupplierId is not null && input.SupplierId != supplierId)
            return Bad("تأمین‌کننده‌ی فاکتور با تأمین‌کننده‌ی رسیدها یکی نیست.");
        var orderIds = references.Select(r => r.PurchaseOrderId)
            .Distinct().ToList();
        if (orderIds.Count != 1)
            return Bad(
                "همه‌ی ردیف‌های یک فاکتور خرید باید از یک سفارش خرید باشند؛ برای سفارش دیگر فاکتور جدا ثبت کنید.");
        var purchaseOrderId = orderIds[0];

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (purchaseOrderId is not null)
                await PurchasingService.LockOrderAsync(db, purchaseOrderId.Value, ct);
            await LockAsync(db, SupplierInvoiceLockNamespace, supplierId, ct);

            if (key is not null)
            {
                var replayId = await db.PurchaseInvoices.AsNoTracking()
                    .Where(i => i.IdempotencyKey == key)
                    .Select(i => (int?)i.Id)
                    .SingleOrDefaultAsync(ct);
                if (replayId is not null)
                {
                    await tx.CommitAsync(ct);
                    db.ChangeTracker.Clear();
                    return new PurchaseInvoiceResult(PurchasingStatus.Replayed,
                        await LoadInvoiceAsync(db, replayId.Value, ct));
                }
            }

            var supplier = await db.Suppliers.SingleOrDefaultAsync(
                s => s.Id == supplierId, ct);
            if (supplier is null)
                return NotFound("تأمین‌کننده پیدا نشد.");

            // شماره‌ی فاکتور نزد تأمین‌کننده یکتاست؛ حتی فاکتور
            // برگشت‌خورده شماره‌اش را مصرف کرده و دوباره استفاده نمی‌شود.
            if (await db.PurchaseInvoices.AnyAsync(i =>
                    i.SupplierId == supplierId
                    && i.SupplierInvoiceNumber == supplierInvoiceNumber
                    && i.DocumentType == PurchaseInvoiceDocumentTypes.Invoice, ct))
                return Conflict(
                    $"فاکتور شماره‌ی «{supplierInvoiceNumber}» قبلاً برای این تأمین‌کننده ثبت شده است؛ شماره‌ی تکراری پذیرفته نمی‌شود.");

            var receiptLines = await db.PurchaseReceiptLines
                .Include(l => l.Product)
                .Include(l => l.PurchaseOrderLine)
                .Include(l => l.PurchaseReceipt)
                .Where(l => receiptLineIds.Contains(l.Id))
                .ToDictionaryAsync(l => l.Id, ct);
            var order = purchaseOrderId is null
                ? null
                : await PurchasingService.LoadOrderAsync(
                    db, purchaseOrderId.Value, ct);
            var alreadyInvoiced = await InvoicedByReceiptLineAsync(
                db, receiptLineIds, ct);

            // مقدار این سند به‌ازای هر ردیف رسید، برای سقف مقدار دریافتی.
            var thisByReceiptLine = new Dictionary<int, decimal>();
            var prepared = new List<(PurchaseInvoiceLineRequest Input,
                PurchaseReceiptLine ReceiptLine, string Unit, decimal Factor,
                decimal BaseQuantity, decimal UnitCost, decimal BaseUnitCost,
                decimal TaxRatePercent)>();
            foreach (var item in input.Lines)
            {
                var receiptLine = receiptLines[item.PurchaseReceiptLineId];
                var product = receiptLine.Product!;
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
                var unitCost = item.UnitCost
                    ?? (unit == receiptLine.Unit
                        ? receiptLine.UnitCost
                        : Math.Round(receiptLine.BaseUnitCost * factor, 2,
                            MidpointRounding.AwayFromZero));
                var baseUnitCost = Math.Round(unitCost / factor, 4,
                    MidpointRounding.AwayFromZero);
                var taxRate = item.TaxRatePercent
                    ?? receiptLine.PurchaseOrderLine?.TaxRatePercent
                    ?? product.TaxRatePercent
                    ?? settings.TaxRatePercent;
                prepared.Add((item, receiptLine, unit, factor, baseQuantity,
                    unitCost, baseUnitCost, taxRate));
                thisByReceiptLine[item.PurchaseReceiptLineId] =
                    thisByReceiptLine.GetValueOrDefault(
                        item.PurchaseReceiptLineId) + baseQuantity;
            }

            // مقدار فاکتور از مقدار دریافتیِ فاکتورنشده بیشتر نمی‌شود مگر
            // با دسترسی استثنای تطبیق و دلیل (سند طراحی بخش ۴).
            var quantityException = thisByReceiptLine.Any(pair =>
                alreadyInvoiced.GetValueOrDefault(pair.Key) + pair.Value
                    > receiptLines[pair.Key].BaseQuantity
                        + PurchaseReceiptService.QuantityEpsilon);
            if (quantityException)
            {
                if (actor?.HasPermission("purchase-invoices.match.approve")
                    != true)
                    return Forbidden(
                        "مقدار فاکتور از مقدار دریافتی بیشتر است و فقط با دسترسی «تأیید استثنای تطبیق سه‌جانبه» و دلیل ثبت می‌شود.");
                if (exceptionReason is null)
                    return Bad("استثنای مقدار فاکتور بیشتر از دریافتی دلیل می‌خواهد.");
            }

            // مقدار فاکتورشده‌ی تجمعی هر ردیف سفارش (با این سند) برای
            // عکس‌برداری تطبیق.
            var invoicedByOrderLine = new Dictionary<int, decimal>();
            if (order is not null)
            {
                var orderLineIds = order.Lines.Select(l => l.Id).ToList();
                var rows = await db.PurchaseInvoiceLines.AsNoTracking()
                    .Where(l => l.PurchaseOrderLineId != null
                        && orderLineIds.Contains(l.PurchaseOrderLineId.Value)
                        && l.PurchaseInvoice!.DocumentType
                            == PurchaseInvoiceDocumentTypes.Invoice
                        && l.PurchaseInvoice.Status
                            == PurchaseInvoiceStatuses.Finalized)
                    .GroupBy(l => l.PurchaseOrderLineId!.Value)
                    .Select(g => new
                    {
                        Id = g.Key,
                        Quantity = g.Sum(l => l.BaseQuantity)
                    })
                    .ToListAsync(ct);
                invoicedByOrderLine = rows.ToDictionary(r => r.Id, r => r.Quantity);
                foreach (var p in prepared)
                    if (p.ReceiptLine.PurchaseOrderLineId is not null)
                        invoicedByOrderLine[p.ReceiptLine.PurchaseOrderLineId.Value] =
                            invoicedByOrderLine.GetValueOrDefault(
                                p.ReceiptLine.PurchaseOrderLineId.Value)
                            + p.BaseQuantity;
            }

            var tolerance = settings.InvoicePriceTolerancePercent;
            var now = DateTime.UtcNow;
            var paymentTermsDays = order?.PaymentTermsDays
                ?? supplier.PaymentTermsDays;
            var invoice = new PurchaseInvoice
            {
                DocumentType = PurchaseInvoiceDocumentTypes.Invoice,
                SupplierId = supplierId,
                PurchaseOrderId = purchaseOrderId,
                SupplierInvoiceNumber = supplierInvoiceNumber,
                IssueDate = issueDate,
                PaymentTermsDays = paymentTermsDays,
                DueDate = issueDate.AddDays(paymentTermsDays),
                Status = PurchaseInvoiceStatuses.Finalized,
                PriceTolerancePercent = tolerance,
                MatchExceptionReason = quantityException ? exceptionReason : null,
                Notes = notes,
                CreatedByUserId = actor?.UserId,
                CreatedAt = now,
                IdempotencyKey = key
            };

            var sort = 0;
            foreach (var p in prepared)
            {
                var orderLine = p.ReceiptLine.PurchaseOrderLine;
                var orderedQuantity = orderLine?.BaseQuantity
                    ?? p.ReceiptLine.BaseQuantity;
                var receivedQuantity = orderLine?.ReceivedQuantity
                    ?? p.ReceiptLine.BaseQuantity;
                var invoicedQuantity = orderLine is not null
                    ? invoicedByOrderLine.GetValueOrDefault(orderLine.Id)
                    : alreadyInvoiced.GetValueOrDefault(p.ReceiptLine.Id)
                        + thisByReceiptLine[p.ReceiptLine.Id];
                var orderedBaseUnitCost = orderLine?.BaseUnitCost
                    ?? p.ReceiptLine.BaseUnitCost;
                var variancePercent = orderedBaseUnitCost == 0
                    ? (p.BaseUnitCost == 0 ? 0m : 100m)
                    : Math.Round(
                        (p.BaseUnitCost - orderedBaseUnitCost)
                            / orderedBaseUnitCost * 100m,
                        4, MidpointRounding.AwayFromZero);
                var quantityVariance = PurchaseReceiptService.RoundQuantity(
                    invoicedQuantity - receivedQuantity);
                var hasVariance = quantityVariance
                        > PurchaseReceiptService.QuantityEpsilon
                    || Math.Abs(variancePercent) > tolerance;

                var lineSubtotal = PurchasingService.Money(
                    p.Input.Quantity * p.UnitCost);
                var lineDiscount = PurchasingService.Money(
                    lineSubtotal * p.Input.DiscountPercent / 100m);
                var taxable = lineSubtotal - lineDiscount;
                var lineTax = PurchasingService.Money(
                    taxable * p.TaxRatePercent / 100m);
                invoice.Lines.Add(new PurchaseInvoiceLine
                {
                    PurchaseReceiptLineId = p.ReceiptLine.Id,
                    PurchaseOrderLineId = p.ReceiptLine.PurchaseOrderLineId,
                    ProductId = p.ReceiptLine.ProductId,
                    Quantity = p.Input.Quantity,
                    Unit = p.Unit,
                    ConversionFactorToBase = p.Factor,
                    BaseQuantity = p.BaseQuantity,
                    UnitCost = p.UnitCost,
                    BaseUnitCost = p.BaseUnitCost,
                    DiscountPercent = p.Input.DiscountPercent,
                    TaxRatePercent = p.TaxRatePercent,
                    LineSubtotal = lineSubtotal,
                    LineDiscountAmount = lineDiscount,
                    LineTaxAmount = lineTax,
                    LineTotal = taxable + lineTax,
                    OrderedBaseQuantity = orderedQuantity,
                    ReceivedBaseQuantity = receivedQuantity,
                    InvoicedBaseQuantity = invoicedQuantity,
                    QuantityVariance = quantityVariance,
                    OrderedBaseUnitCost = orderedBaseUnitCost,
                    UnitCostVariancePercent = variancePercent,
                    HasVariance = hasVariance,
                    SortOrder = sort++
                });
            }

            invoice.Subtotal = invoice.Lines.Sum(l => l.LineSubtotal);
            invoice.DiscountTotal = invoice.Lines.Sum(l => l.LineDiscountAmount);
            invoice.TaxTotal = invoice.Lines.Sum(l => l.LineTaxAmount);
            invoice.GrandTotal = invoice.Lines.Sum(l => l.LineTotal);
            invoice.MatchStatus = invoice.Lines.Any(l => l.HasVariance)
                ? PurchaseInvoiceMatchStatuses.Variance
                : order is not null && order.Lines.Any(l =>
                        invoicedByOrderLine.GetValueOrDefault(l.Id)
                            < l.ReceivedQuantity
                                - PurchaseReceiptService.QuantityEpsilon
                        || l.ReceivedQuantity
                            < l.BaseQuantity
                                - PurchaseReceiptService.QuantityEpsilon)
                    ? PurchaseInvoiceMatchStatuses.Partial
                    : PurchaseInvoiceMatchStatuses.Matched;

            db.PurchaseInvoices.Add(invoice);
            await db.SaveChangesAsync(ct);
            invoice.InvoiceNumber = $"PI-{invoice.Id:D6}";
            await db.SaveChangesAsync(ct);
            await AuditService.AppendAsync(db, actor,
                "purchase-invoices.finalize", "PurchaseInvoice",
                invoice.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    invoiceNumber = invoice.InvoiceNumber,
                    supplierInvoiceNumber,
                    supplierId,
                    purchaseOrderId,
                    grandTotal = invoice.GrandTotal,
                    dueDate = invoice.DueDate.ToString("yyyy-MM-dd"),
                    matchStatus = invoice.MatchStatus
                }), ct: ct);
            if (quantityException)
                await AuditService.AppendAsync(db, actor,
                    "purchase-invoices.match.approve", "PurchaseInvoice",
                    invoice.Id.ToString(),
                    afterJson: AuditService.Json(new
                    {
                        invoiceNumber = invoice.InvoiceNumber,
                        supplierInvoiceNumber
                    }),
                    reason: exceptionReason, ct: ct);

            // پیش‌پرداخت و بستانکاری مصرف‌نشده روی فاکتور تازه اعمال
            // می‌شود (فاز C)؛ فاکتور دارای مغایرت از اعمال خودکار کنار
            // می‌رود تا تأیید پرداخت مغایرت دور زده نشود.
            await SupplierFinanceService.LockSupplierAsync(
                db, supplierId, ct);
            await SupplierFinanceService.AutoApplyCreditAsync(
                db, supplierId, invoice.Id, ct, actor,
                onlyInvoiceId: invoice.Id);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return new PurchaseInvoiceResult(PurchasingStatus.Created,
                await LoadInvoiceAsync(db, invoice.Id, ct));
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (key is not null)
            {
                var replayId = await db.PurchaseInvoices.AsNoTracking()
                    .Where(i => i.IdempotencyKey == key)
                    .Select(i => (int?)i.Id)
                    .SingleOrDefaultAsync(ct);
                if (replayId is not null)
                    return new PurchaseInvoiceResult(PurchasingStatus.Replayed,
                        await LoadInvoiceAsync(db, replayId.Value, ct));
            }
            if (await db.PurchaseInvoices.AsNoTracking().AnyAsync(i =>
                    i.SupplierId == supplierId
                    && i.SupplierInvoiceNumber == supplierInvoiceNumber
                    && i.DocumentType == PurchaseInvoiceDocumentTypes.Invoice, ct))
                return Conflict(
                    $"فاکتور شماره‌ی «{supplierInvoiceNumber}» قبلاً برای این تأمین‌کننده ثبت شده است؛ شماره‌ی تکراری پذیرفته نمی‌شود.");
            throw;
        }
    }

    // اصلاح فاکتور نهایی فقط با سند برگشتی هم‌مبلغ و با دلیل؛ فاکتور اصلی
    // حذف یا ویرایش نمی‌شود و مانده‌ی تأمین‌کننده از جمع علامت‌دار اسناد
    // به صفر برمی‌گردد.
    public static async Task<PurchaseInvoiceResult> ReverseAsync(
        HasebDbContext db, int invoiceId, string? reason,
        string? idempotencyKey,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            idempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reversalReason = PurchasingService.Trimmed(reason);
        if ((reversalReason?.Length ?? 0) > 500)
            return Bad("دلیل برگشت فاکتور خرید حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, InvoiceLockNamespace, invoiceId, ct);
        var invoice = await LoadInvoiceAsync(db, invoiceId, ct);
        if (invoice is null)
            return NotFound("فاکتور خرید پیدا نشد.");
        if (invoice.DocumentType != PurchaseInvoiceDocumentTypes.Invoice)
            return Conflict("سند برگشتی خودش برگشت نمی‌خورد؛ اصلاح تازه با فاکتور تازه انجام می‌شود.");
        if (invoice.Status == PurchaseInvoiceStatuses.Reversed)
        {
            if (key is not null && invoice.ReverseIdempotencyKey == key)
            {
                var existing = await db.PurchaseInvoices.AsNoTracking()
                    .Where(i => i.ReversalOfInvoiceId == invoiceId)
                    .Select(i => (int?)i.Id)
                    .SingleOrDefaultAsync(ct);
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return new PurchaseInvoiceResult(PurchasingStatus.Replayed,
                    existing is null
                        ? null
                        : await LoadInvoiceAsync(db, existing.Value, ct));
            }
            return Conflict(
                $"فاکتور {invoice.InvoiceNumber} قبلاً برگشت خورده است و دوباره برگشت نمی‌خورد.");
        }
        if (reversalReason is null)
            return Bad("برگشت فاکتور خرید دلیل می‌خواهد.");
        // فاکتوری که پرداخت یا بستانکاری روی آن نشسته برگشت نمی‌خورد تا
        // مانده دوبار کم نشود؛ اول پرداخت برگشت بخورد (فاز C).
        var paidAmounts = await SupplierFinanceService
            .InvoicePaidAmountsAsync(db, new[] { invoice.Id }, ct);
        if (paidAmounts[invoice.Id] > 0)
            return Conflict(
                $"روی فاکتور {invoice.InvoiceNumber} مبلغ {paidAmounts[invoice.Id]:0.##} تومان پرداخت/بستانکاری نشسته است و برگشت آن ممکن نیست؛ اول پرداخت را برگشت بزنید.");

        var now = DateTime.UtcNow;
        var creditNote = new PurchaseInvoice
        {
            DocumentType = PurchaseInvoiceDocumentTypes.CreditNote,
            SupplierId = invoice.SupplierId,
            PurchaseOrderId = invoice.PurchaseOrderId,
            SupplierInvoiceNumber = invoice.SupplierInvoiceNumber,
            IssueDate = DateOnly.FromDateTime(now),
            DueDate = invoice.DueDate,
            PaymentTermsDays = invoice.PaymentTermsDays,
            Status = PurchaseInvoiceStatuses.Finalized,
            MatchStatus = invoice.MatchStatus,
            PriceTolerancePercent = invoice.PriceTolerancePercent,
            Notes = invoice.Notes,
            Subtotal = invoice.Subtotal,
            DiscountTotal = invoice.DiscountTotal,
            TaxTotal = invoice.TaxTotal,
            GrandTotal = invoice.GrandTotal,
            ReversalOfInvoiceId = invoice.Id,
            ReversalReason = reversalReason,
            CreatedByUserId = actor?.UserId,
            CreatedAt = now,
            Lines = invoice.Lines.Select(l => new PurchaseInvoiceLine
            {
                PurchaseReceiptLineId = l.PurchaseReceiptLineId,
                PurchaseOrderLineId = l.PurchaseOrderLineId,
                ProductId = l.ProductId,
                Quantity = l.Quantity,
                Unit = l.Unit,
                ConversionFactorToBase = l.ConversionFactorToBase,
                BaseQuantity = l.BaseQuantity,
                UnitCost = l.UnitCost,
                BaseUnitCost = l.BaseUnitCost,
                DiscountPercent = l.DiscountPercent,
                TaxRatePercent = l.TaxRatePercent,
                LineSubtotal = l.LineSubtotal,
                LineDiscountAmount = l.LineDiscountAmount,
                LineTaxAmount = l.LineTaxAmount,
                LineTotal = l.LineTotal,
                OrderedBaseQuantity = l.OrderedBaseQuantity,
                ReceivedBaseQuantity = l.ReceivedBaseQuantity,
                InvoicedBaseQuantity = l.InvoicedBaseQuantity,
                QuantityVariance = l.QuantityVariance,
                OrderedBaseUnitCost = l.OrderedBaseUnitCost,
                UnitCostVariancePercent = l.UnitCostVariancePercent,
                HasVariance = l.HasVariance,
                SortOrder = l.SortOrder
            }).ToList()
        };
        invoice.Status = PurchaseInvoiceStatuses.Reversed;
        invoice.ReverseIdempotencyKey = key;
        db.PurchaseInvoices.Add(creditNote);
        await db.SaveChangesAsync(ct);
        creditNote.InvoiceNumber = $"PI-{creditNote.Id:D6}";
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "purchase-invoices.reverse", "PurchaseInvoice",
            invoice.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                invoiceNumber = invoice.InvoiceNumber,
                creditNoteNumber = creditNote.InvoiceNumber,
                grandTotal = invoice.GrandTotal
            }),
            reason: reversalReason, ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new PurchaseInvoiceResult(PurchasingStatus.Created,
            await LoadInvoiceAsync(db, creditNote.Id, ct));
    }

    // تطبیق سه‌جانبه‌ی زنده‌ی یک سفارش خرید از روی اسناد فعلی؛ عکس‌برداری
    // لحظه‌ی ثبت روی ردیف‌های فاکتور می‌ماند و این نما وضعیت امروز است.
    public static async Task<ThreeWayMatchSummary?> ComputeOrderMatchAsync(
        HasebDbContext db, int purchaseOrderId, decimal tolerancePercent,
        CancellationToken ct = default)
    {
        var order = await PurchasingService.LoadOrderAsync(db, purchaseOrderId, ct);
        if (order is null)
            return null;
        var orderLineIds = order.Lines.Select(l => l.Id).ToList();
        var invoiceLines = await db.PurchaseInvoiceLines.AsNoTracking()
            .Include(l => l.PurchaseInvoice)
            .Where(l => l.PurchaseOrderLineId != null
                && orderLineIds.Contains(l.PurchaseOrderLineId.Value)
                && l.PurchaseInvoice!.DocumentType
                    == PurchaseInvoiceDocumentTypes.Invoice
                && l.PurchaseInvoice.Status
                    == PurchaseInvoiceStatuses.Finalized)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var lines = order.Lines.Select(line =>
        {
            var own = invoiceLines
                .Where(l => l.PurchaseOrderLineId == line.Id).ToList();
            var invoiced = own.Sum(l => l.BaseQuantity);
            var lastCost = own.LastOrDefault()?.BaseUnitCost;
            var variancePercent = lastCost is null
                ? 0m
                : line.BaseUnitCost == 0
                    ? (lastCost == 0 ? 0m : 100m)
                    : Math.Round((lastCost.Value - line.BaseUnitCost)
                        / line.BaseUnitCost * 100m, 4,
                        MidpointRounding.AwayFromZero);
            var quantityVariance = PurchaseReceiptService.RoundQuantity(
                invoiced - line.ReceivedQuantity);
            var hasQuantityVariance = quantityVariance
                > PurchaseReceiptService.QuantityEpsilon;
            var hasPriceVariance = own.Any(l =>
                Math.Abs(l.UnitCostVariancePercent) > tolerancePercent);
            return new ThreeWayMatchLine(
                line.Id, line.ProductId, line.Product?.Code,
                line.Product?.Name, line.Product?.Unit ?? line.Unit,
                line.BaseQuantity, line.ReceivedQuantity, invoiced,
                quantityVariance, line.BaseUnitCost, lastCost,
                variancePercent, hasQuantityVariance, hasPriceVariance,
                hasQuantityVariance || hasPriceVariance);
        }).ToList();

        var status = lines.Any(l => l.HasVariance)
            ? PurchaseInvoiceMatchStatuses.Variance
            : lines.Any(l => l.InvoicedBaseQuantity
                    < l.ReceivedBaseQuantity
                        - PurchaseReceiptService.QuantityEpsilon
                || l.ReceivedBaseQuantity
                    < l.OrderedBaseQuantity
                        - PurchaseReceiptService.QuantityEpsilon)
                ? PurchaseInvoiceMatchStatuses.Partial
                : PurchaseInvoiceMatchStatuses.Matched;
        return new ThreeWayMatchSummary(
            order.Id, order.OrderNumber, status, tolerancePercent, lines);
    }

    // مانده‌ی بدهی تأمین‌کننده محاسبه‌ای است و ستون دستی ندارد؛ از
    // فاز C پرداخت و بستانکاری برگشت هم از آن کم می‌شود و محاسبه در
    // SupplierFinanceService است.
    public static Task<SupplierPayableSummary?> ComputePayableAsync(
        HasebDbContext db, int supplierId, CancellationToken ct = default) =>
        SupplierFinanceService.ComputePayableAsync(db, supplierId, ct);
}
