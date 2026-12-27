using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// بارگیری، تحویل، فاکتور، مرجوعی، دریافت و مانده‌ی واقعی مشتری (فاز C
// چرخه‌ی مشتری و سفارش؛ سند طراحی docs/design/customer-order-cycle-fa.md
// بخش‌های ۳، ۶ و ۷). قاعده‌های کلیدی:
// - بارگیری رزرو را مصرف می‌کند و کالا به انبار در راهِ خودرو می‌رود؛
//   تحویل از همان‌جا خارج می‌شود و همان لحظه فاکتور خودش را صادر می‌کند.
// - فاکتور فقط از تحویل صادر می‌شود (به‌ازای هر تحویل یک فاکتور) تا
//   مواجهه‌ی اعتباری دوبار شمرده نشود: بخش فاکتورشده در مانده‌ی فاکتور
//   است و بخش فاکتورنشده در مواجهه‌ی سفارش.
// - مرجوعی اول به قرنطینه می‌رود و بستانکاری فقط پس از تأیید بررسی و به
//   مقدار پذیرفته‌شده صادر می‌شود.
// - مانده‌ی مشتری همیشه از جمع اسناد محاسبه می‌شود، نه فیلد دستی:
//   مانده = فاکتورها − بستانکاری مرجوعی‌های تأییدشده − دریافت‌ها.
// - اضافه‌پرداخت و بستانکاری مصرف‌نشده «پیش‌دریافت/بستانکاری مشتری» است
//   و خودکار روی فاکتورهای بعدی اعمال می‌شود.

public enum FulfillmentStatus { Created, Ok, Replayed, NotFound, BadRequest, Conflict, Forbidden }

// مقدارها در همه‌ی درخواست‌های این فاز در واحد پایه‌ی کالا هستند.
public record FulfillmentLineRequest(int OrderLineId, decimal Quantity);

public record LoadOrderRequest(
    IReadOnlyList<FulfillmentLineRequest>? Lines = null,
    string? Notes = null, string? IdempotencyKey = null,
    // بارگیری سفر توزیع (فاز B): مقصد انبار در راه اختصاصی خودروی
    // سفر است و سند به سفر/توقف وصل می‌شود؛ خالی یعنی بارگیری بدون
    // سفر روی انبار در راه عمومی.
    int? TransitWarehouseId = null, int? DistributionTripId = null,
    int? TripStopId = null);

public record DeliverOrderRequest(
    IReadOnlyList<FulfillmentLineRequest>? Lines = null,
    string? ReceiverName = null, string? Notes = null,
    string? IdempotencyKey = null,
    // تحویل در توقف سفر توزیع (فاز B).
    int? DistributionTripId = null, int? TripStopId = null);

public record CompleteOrderRequest(
    string? Reason = null, string? IdempotencyKey = null);

public record CreateReturnRequest(
    IReadOnlyList<FulfillmentLineRequest>? Lines = null,
    int? InvoiceId = null, string? Reason = null, string? Notes = null,
    string? IdempotencyKey = null,
    // مرجوعی روی مسیر (فاز B): کالا اول روی خودرو می‌نشیند
    // (OnVehicle) و با برگشت خودرو به قرنطینه منتقل می‌شود.
    int? DistributionTripId = null, int? TripStopId = null,
    int? VehicleWarehouseId = null);

public record ApproveReturnLineRequest(int ReturnLineId, decimal AcceptedQuantity);

public record ApproveReturnRequest(
    IReadOnlyList<ApproveReturnLineRequest>? Lines = null,
    string? InspectedBy = null, string? Notes = null,
    string? IdempotencyKey = null);

public record PaymentAllocationRequest(int InvoiceId, decimal Amount);

public record CreatePaymentRequest(
    int CustomerId, decimal Amount, string? Method = null,
    DateTime? PaymentDate = null, string? Reference = null,
    string? Notes = null,
    IReadOnlyList<PaymentAllocationRequest>? Allocations = null,
    string? IdempotencyKey = null,
    // حساب خزانه‌ی دریافت (فاز A مالی)؛ خالی یعنی حساب پیش‌فرض فعال.
    // برای روش چک حساب تا وصول چک خالی می‌ماند و انتخاب حساب در این
    // مرحله معنا ندارد.
    int? TreasuryAccountId = null,
    // مشخصات چک دریافتی (فاز B مالی)؛ برای روش چک الزامی است و ردیف
    // دفتر فقط هنگام وصول چک ساخته می‌شود.
    ChequeDetails? Cheque = null,
    // وصول راننده (فاز B توزیع): وجه نزد راننده است و تا تحویل به
    // خزانه (فاز C) حساب و ردیف دفتر ندارد، ولی مانده‌ی مشتری کم
    // می‌شود.
    bool PendingTreasuryHandover = false,
    int? DistributionTripId = null, int? DriverId = null);

public record ReversePaymentRequest(
    string? Reason = null, string? IdempotencyKey = null);

public record ApplyCreditRequest(
    int InvoiceId, decimal? Amount = null, string? IdempotencyKey = null);

public record FulfillmentResult(
    FulfillmentStatus Status, SalesOrder? Order = null,
    SalesLoading? Loading = null, SalesDelivery? Delivery = null,
    SalesInvoice? Invoice = null, SalesReturn? Return = null,
    CustomerPayment? Payment = null, string? Error = null);

// وضعیت پرداخت فاکتور محاسبه‌ای است: پرداخت‌شده از تخصیص دریافت‌های
// برگشت‌نخورده + بستانکاری‌های اعمال‌شده (پیش‌دریافت/مرجوعی) می‌آید.
public record InvoiceSummary(
    SalesInvoice Invoice, decimal AmountPaid, decimal AmountRemaining,
    string Status)
{
    public string StatusLabel => InvoiceStatuses.Label(Status);
}

public record CustomerFinancials(
    decimal InvoiceTotal, decimal ReturnCreditTotal, decimal PaymentTotal,
    decimal Balance, decimal UninvoicedExposure, decimal CreditExposure,
    decimal UnappliedCredit, decimal OverdueTotal, int OverdueCount);

public record StatementEntry(
    DateTime Date, string Type, string TypeLabel, string DocumentNumber,
    string? Description, decimal Debit, decimal Credit, decimal RunningBalance,
    int? OrderId = null, int? InvoiceId = null);

public record OrderTimelineEvent(
    DateTime At, string Type, string Title, string? Description,
    string? DocumentNumber = null);

public static class FulfillmentService
{
    // همان فضای نام قفل‌های سفارش/مشتری در OrderService تا عملیات هم‌زمان
    // روی یک سفارش یا مشتری پشت سر هم اجرا شوند.
    private const int OrderLockNamespace = 727002;
    private const int CustomerLockNamespace = 727003;

    private static decimal Money(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Fmt(decimal value) => value.ToString("0.##");

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static FulfillmentResult Bad(string error) =>
        new(FulfillmentStatus.BadRequest, Error: error);

    private static FulfillmentResult Conflict(string error, SalesOrder? order = null) =>
        new(FulfillmentStatus.Conflict, order, Error: error);

    private static FulfillmentResult NotFound(string error) =>
        new(FulfillmentStatus.NotFound, Error: error);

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

    private static string InvalidTransition(SalesOrder order, string action)
    {
        var allowed = SalesOrderStatuses.AllowedTransitions(order.Status);
        var allowedText = allowed.Length == 0
            ? "هیچ گذاری از این وضعیت مجاز نیست"
            : "گذارهای مجاز: " + string.Join("، ",
                allowed.Select(SalesOrderStatuses.Label));
        return $"سفارش {order.OrderNumber} در وضعیت «{SalesOrderStatuses.Label(order.Status)}» است و {action} روی آن ممکن نیست؛ {allowedText}.";
    }

    // سهم تجمعی یک مبلغ ردیف برای مقدار تجمعی مشخص؛ اختلاف دو سهم تجمعی
    // مبلغ همین سند است و در تحویل/مرجوعی آخر دقیقاً به جمع ردیف می‌رسد.
    private static decimal CumulativeShare(
        decimal totalAmount, decimal cumulativeQuantity, decimal baseQuantity) =>
        baseQuantity <= 0 ? 0m
            : Money(totalAmount * Math.Min(cumulativeQuantity, baseQuantity) / baseQuantity);

    // ---- بارگذاری اسناد برای نمایش ----

    public static async Task<SalesLoading?> LoadLoadingAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.SalesLoadings.AsNoTracking()
            .Include(l => l.SalesOrder)
            .Include(l => l.FromWarehouse).Include(l => l.TransitWarehouse)
            .Include(l => l.Lines).ThenInclude(x => x.Product)
            .Include(l => l.Lines).ThenInclude(x => x.StockBatch)
            .SingleOrDefaultAsync(l => l.Id == id, ct);

    public static async Task<SalesDelivery?> LoadDeliveryAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.SalesDeliveries.AsNoTracking()
            .Include(d => d.SalesOrder).Include(d => d.Customer)
            .Include(d => d.Invoice)
            .Include(d => d.Lines).ThenInclude(x => x.Product)
            .Include(d => d.Lines).ThenInclude(x => x.StockBatch)
            .SingleOrDefaultAsync(d => d.Id == id, ct);

    public static async Task<SalesInvoice?> LoadInvoiceAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.SalesInvoices.AsNoTracking()
            .Include(i => i.Customer).Include(i => i.SalesOrder)
            .Include(i => i.SalesDelivery)
            .Include(i => i.Lines).ThenInclude(x => x.Product)
            .SingleOrDefaultAsync(i => i.Id == id, ct);

    public static async Task<SalesReturn?> LoadReturnAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.SalesReturns.AsNoTracking()
            .Include(r => r.Customer).Include(r => r.SalesOrder)
            .Include(r => r.SalesInvoice).Include(r => r.QuarantineWarehouse)
            .Include(r => r.Lines).ThenInclude(x => x.Product)
            .Include(r => r.Lines).ThenInclude(x => x.StockBatch)
            .SingleOrDefaultAsync(r => r.Id == id, ct);

    public static async Task<CustomerPayment?> LoadPaymentAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.CustomerPayments.AsNoTracking()
            .Include(p => p.Customer)
            .Include(p => p.TreasuryAccount)
            .Include(p => p.Allocations).ThenInclude(a => a.SalesInvoice)
            .SingleOrDefaultAsync(p => p.Id == id, ct);

    // ---- محاسبه‌های مالی ----

    // مبلغ پرداخت‌شده‌ی هر فاکتور: تخصیص دریافت‌های برگشت‌نخورده +
    // بستانکاری‌های اعمال‌شده‌ای که منبعشان هنوز معتبر است.
    public static async Task<Dictionary<int, decimal>> InvoicePaidAmountsAsync(
        HasebDbContext db, IReadOnlyCollection<int> invoiceIds,
        CancellationToken ct = default)
    {
        var paid = invoiceIds.ToDictionary(id => id, _ => 0m);
        if (invoiceIds.Count == 0)
            return paid;

        var allocations = await db.PaymentAllocations.AsNoTracking()
            .Where(a => invoiceIds.Contains(a.SalesInvoiceId)
                && !a.CustomerPayment!.IsReversed)
            .GroupBy(a => a.SalesInvoiceId)
            .Select(g => new { InvoiceId = g.Key, Total = g.Sum(a => a.Amount) })
            .ToListAsync(ct);
        foreach (var row in allocations)
            paid[row.InvoiceId] += row.Total;

        // بستانکاری اعمال‌شده فقط وقتی منبعش دریافت برگشت‌خورده نباشد؛
        // فیلتر اعتبار منبع داخل همان کوئری تجمیعی انجام می‌شود تا فهرست
        // همه‌ی دریافت‌های برگشت‌خورده در هر فراخوانی خوانده نشود.
        var applications = await db.CustomerCreditApplications.AsNoTracking()
            .Where(a => invoiceIds.Contains(a.SalesInvoiceId)
                && (a.SourceType != "Payment"
                    || !db.CustomerPayments.Any(p => p.Id == a.SourceId
                        && p.IsReversed)))
            .GroupBy(a => a.SalesInvoiceId)
            .Select(g => new
            {
                InvoiceId = g.Key,
                Total = g.Sum(a => a.Amount)
            })
            .ToListAsync(ct);
        foreach (var row in applications)
            paid[row.InvoiceId] += row.Total;
        return paid;
    }

    public static string InvoiceStatusOf(
        SalesInvoice invoice, decimal amountPaid, DateTime? nowUtc = null)
    {
        var remaining = invoice.GrandTotal - amountPaid;
        if (remaining <= 0)
            return InvoiceStatuses.Paid;
        if (invoice.DueDate < (nowUtc ?? DateTime.UtcNow))
            return InvoiceStatuses.Overdue;
        return amountPaid > 0
            ? InvoiceStatuses.PartiallyPaid
            : InvoiceStatuses.Unpaid;
    }

    public static async Task<InvoiceSummary> SummarizeInvoiceAsync(
        HasebDbContext db, SalesInvoice invoice, CancellationToken ct = default)
    {
        var paid = await InvoicePaidAmountsAsync(db, new[] { invoice.Id }, ct);
        var amountPaid = Math.Min(paid[invoice.Id], invoice.GrandTotal);
        return new InvoiceSummary(invoice, amountPaid,
            invoice.GrandTotal - amountPaid,
            InvoiceStatusOf(invoice, amountPaid));
    }

    public static async Task<List<InvoiceSummary>> SummarizeInvoicesAsync(
        HasebDbContext db, IReadOnlyList<SalesInvoice> invoices,
        CancellationToken ct = default)
    {
        var paid = await InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);
        return invoices.Select(invoice =>
        {
            var amountPaid = Math.Min(paid[invoice.Id], invoice.GrandTotal);
            return new InvoiceSummary(invoice, amountPaid,
                invoice.GrandTotal - amountPaid,
                InvoiceStatusOf(invoice, amountPaid));
        }).ToList();
    }

    // بستانکاری مصرف‌نشده‌ی مشتری به ترتیب قدیمی‌ترین منبع: پیش‌دریافت
    // (دریافت تخصیص‌نیافته و برگشت‌نخورده) و بستانکاری مرجوعی تأییدشده.
    private record CreditSource(
        string SourceType, int SourceId, DateTime Date, decimal Available);

    private static async Task<List<CreditSource>> UnappliedCreditSourcesAsync(
        HasebDbContext db, int customerId, CancellationToken ct)
    {
        var sources = new List<CreditSource>();
        var payments = await db.CustomerPayments.AsNoTracking()
            .Include(p => p.Allocations)
            .Where(p => p.CustomerId == customerId && !p.IsReversed)
            .OrderBy(p => p.PaymentDate).ThenBy(p => p.Id)
            .ToListAsync(ct);
        var returns = await db.SalesReturns.AsNoTracking()
            .Where(r => r.CustomerId == customerId
                && r.Status == SalesReturnStatuses.Approved
                && r.CreditAmount > 0)
            .OrderBy(r => r.InspectedAt).ThenBy(r => r.Id)
            .ToListAsync(ct);
        var applications = await db.CustomerCreditApplications.AsNoTracking()
            .Where(a => a.CustomerId == customerId)
            .ToListAsync(ct);

        foreach (var payment in payments)
        {
            var used = payment.Allocations.Sum(a => a.Amount)
                + applications.Where(a => a.SourceType == "Payment"
                    && a.SourceId == payment.Id).Sum(a => a.Amount);
            if (payment.Amount - used > 0)
                sources.Add(new CreditSource("Payment", payment.Id,
                    payment.PaymentDate, payment.Amount - used));
        }
        foreach (var salesReturn in returns)
        {
            var used = applications.Where(a => a.SourceType == "SalesReturn"
                && a.SourceId == salesReturn.Id).Sum(a => a.Amount);
            if (salesReturn.CreditAmount - used > 0)
                sources.Add(new CreditSource("SalesReturn", salesReturn.Id,
                    salesReturn.InspectedAt ?? salesReturn.CreatedAt,
                    salesReturn.CreditAmount - used));
        }
        return sources.OrderBy(s => s.Date).ThenBy(s => s.SourceId).ToList();
    }

    // اعمال خودکار بستانکاری مصرف‌نشده روی فاکتورهای باز مشتری (فاکتور
    // ترجیحی اول، بعد قدیمی‌ترین سررسید). داخل تراکنش جاری و پس از
    // SaveChanges سند تازه صدا زده می‌شود.
    private static async Task<decimal> AutoApplyCreditAsync(
        HasebDbContext db, int customerId, int? preferredInvoiceId,
        CancellationToken ct, decimal? maxAmount = null,
        int? onlyInvoiceId = null)
    {
        var sources = await UnappliedCreditSourcesAsync(db, customerId, ct);
        if (sources.Count == 0)
            return 0m;
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId
                && (onlyInvoiceId == null || i.Id == onlyInvoiceId))
            .OrderBy(i => i.DueDate).ThenBy(i => i.Id)
            .ToListAsync(ct);
        if (preferredInvoiceId is not null)
            invoices = invoices
                .OrderByDescending(i => i.Id == preferredInvoiceId)
                .ThenBy(i => i.DueDate).ThenBy(i => i.Id).ToList();
        var paid = await InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);

        var budget = maxAmount ?? decimal.MaxValue;
        var appliedTotal = 0m;
        var sourceIndex = 0;
        foreach (var invoice in invoices)
        {
            var remaining = invoice.GrandTotal - paid[invoice.Id];
            while (remaining > 0 && sourceIndex < sources.Count && budget > 0)
            {
                var source = sources[sourceIndex];
                var amount = Math.Min(
                    Math.Min(remaining, source.Available), budget);
                if (amount <= 0)
                {
                    sourceIndex++;
                    continue;
                }
                db.CustomerCreditApplications.Add(new CustomerCreditApplication
                {
                    CustomerId = customerId,
                    SourceType = source.SourceType,
                    SourceId = source.SourceId,
                    SalesInvoiceId = invoice.Id,
                    Amount = amount,
                    CreatedAt = DateTime.UtcNow
                });
                remaining -= amount;
                budget -= amount;
                appliedTotal += amount;
                sources[sourceIndex] = source with
                {
                    Available = source.Available - amount
                };
                if (sources[sourceIndex].Available <= 0)
                    sourceIndex++;
            }
            if (budget <= 0 || sourceIndex >= sources.Count)
                break;
        }
        if (appliedTotal > 0)
            await db.SaveChangesAsync(ct);
        return appliedTotal;
    }

    // مانده و مواجهه‌ی واقعی مشتری از جمع اسناد (سند طراحی بخش‌های ۴ و ۷).
    public static async Task<CustomerFinancials> ComputeFinancialsAsync(
        HasebDbContext db, int customerId, CancellationToken ct = default)
    {
        var invoiceTotal = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId)
            .SumAsync(i => (decimal?)i.GrandTotal, ct) ?? 0m;
        var returnCreditTotal = await db.SalesReturns.AsNoTracking()
            .Where(r => r.CustomerId == customerId
                && r.Status == SalesReturnStatuses.Approved)
            .SumAsync(r => (decimal?)r.CreditAmount, ct) ?? 0m;
        var paymentTotal = await db.CustomerPayments.AsNoTracking()
            .Where(p => p.CustomerId == customerId && !p.IsReversed)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var balance = invoiceTotal - returnCreditTotal - paymentTotal;

        var uninvoiced = await OrderService.UninvoicedExposureAsync(
            db, customerId, ct: ct);
        var unapplied = (await UnappliedCreditSourcesAsync(db, customerId, ct))
            .Sum(s => s.Available);

        var invoices = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId).ToListAsync(ct);
        var summaries = await SummarizeInvoicesAsync(db, invoices, ct);
        var overdue = summaries
            .Where(s => s.Status == InvoiceStatuses.Overdue).ToList();

        return new CustomerFinancials(invoiceTotal, returnCreditTotal,
            paymentTotal, balance, uninvoiced, balance + uninvoiced,
            unapplied, overdue.Sum(s => s.AmountRemaining), overdue.Count);
    }

    // ---- بارگیری ----

    // بارگیری کامل یا جزئی سفارش رزروشده: رزرو به تفکیک بچ مصرف می‌شود،
    // خروج فروش از انبار اصلی و ورود به انبار در راهِ خودرو ثبت می‌شود.
    // باقی‌مانده‌ی بارگیری‌نشده صریح روی ردیف می‌ماند و بارگیری بعدی دارد.
    public static async Task<FulfillmentResult> LoadOrderAsync(
        HasebDbContext db, int orderId, LoadOrderRequest input,
        CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("یادداشت بارگیری حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        if (input.Lines is not null
            && (input.Lines.Count == 0
                || input.Lines.Any(l => l.OrderLineId <= 0 || l.Quantity <= 0)
                || input.Lines.GroupBy(l => l.OrderLineId).Any(g => g.Count() > 1)))
            return Bad("ردیف‌های بارگیری باید معتبر، مثبت و بدون تکرار باشند.");

        if (key is not null)
        {
            var replay = await db.SalesLoadings.AsNoTracking()
                .SingleOrDefaultAsync(l => l.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.SalesOrderId == orderId
                    ? new FulfillmentResult(FulfillmentStatus.Replayed,
                        await OrderService.LoadOrderAsync(db, orderId, ct),
                        await LoadLoadingAsync(db, replay.Id, ct))
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }

        await OrderService.SyncExpiredOrderReservationsAsync(db, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAsync(db, OrderLockNamespace, orderId, ct);
            db.ChangeTracker.Clear();
            var order = await OrderService.LoadOrderAsync(db, orderId, ct);
            if (order is null)
                return NotFound("سفارش پیدا نشد.");
            if (key is not null)
            {
                var replay = await db.SalesLoadings.AsNoTracking()
                    .SingleOrDefaultAsync(l => l.IdempotencyKey == key, ct);
                if (replay is not null)
                {
                    await tx.CommitAsync(ct);
                    return replay.SalesOrderId == orderId
                        ? new FulfillmentResult(FulfillmentStatus.Replayed,
                            await OrderService.LoadOrderAsync(db, orderId, ct),
                            await LoadLoadingAsync(db, replay.Id, ct))
                        : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                }
            }
            if (order.Status is not (SalesOrderStatuses.Reserved
                    or SalesOrderStatuses.Loaded
                    or SalesOrderStatuses.PartiallyDelivered))
                return Conflict(InvalidTransition(order, "بارگیری")
                    + (order.Status == SalesOrderStatuses.Confirmed
                        ? " اول سفارش باید رزرو شود." : ""), order);
            if (order.ReservationId is null)
                return Conflict(
                    "برای این سفارش رزرو فعالی وجود ندارد؛ اول «رزرو مجدد» را انجام دهید.",
                    order);

            var reservation = await ReservationService.LoadReservationAsync(
                db, order.ReservationId.Value, ct);
            if (reservation is null
                || reservation.Status is not (ReservationStatuses.Active
                    or ReservationStatuses.PartiallyConsumed))
            {
                order.NeedsReReservation = order.Lines.Any(l =>
                    l.BaseQuantity - l.LoadedQuantity
                        - l.RemainingCancelledQuantity > 0);
                order.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return Conflict(
                    "رزرو این سفارش دیگر فعال نیست (منقضی یا آزاد شده)؛ با «رزرو مجدد» موجودی تازه بگیرید و بعد بارگیری کنید.",
                    await OrderService.LoadOrderAsync(db, orderId, ct));
            }

            // مقدار درخواستی هر ردیف؛ بدون ردیف یعنی همه‌ی باقی‌مانده.
            var requested = new Dictionary<int, decimal>();
            foreach (var line in order.Lines)
            {
                var remaining = line.BaseQuantity - line.LoadedQuantity
                    - line.RemainingCancelledQuantity;
                var quantity = input.Lines?
                    .SingleOrDefault(l => l.OrderLineId == line.Id)?.Quantity
                    ?? (input.Lines is null ? remaining : 0m);
                if (quantity < 0 || quantity > remaining)
                    return Bad(
                        $"مقدار بارگیری ردیف «{line.Product?.Name}» نمی‌تواند از باقی‌مانده‌ی بارگیری‌نشده ({Fmt(remaining)} {line.Product?.Unit}) بیشتر باشد.");
                if (quantity > 0)
                    requested[line.Id] = quantity;
            }
            if (input.Lines is not null && input.Lines.Any(
                    l => order.Lines.All(o => o.Id != l.OrderLineId)))
                return Bad("یکی از ردیف‌های بارگیری متعلق به این سفارش نیست.");
            if (requested.Count == 0)
                return Bad("مقداری برای بارگیری باقی نمانده است.");

            // مصرف رزرو به تفکیک کالا؛ بچ منقضی هرگز بارگیری نمی‌شود.
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var allocationsByProduct = reservation.Allocations
                .Where(a => a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity > 0)
                .GroupBy(a => a.ProductId)
                .ToDictionary(g => g.Key, g => g
                    .OrderBy(a => a.StockBatch!.ExpiryDate is null)
                    .ThenBy(a => a.StockBatch!.ExpiryDate)
                    .ThenBy(a => a.Id).ToList());
            foreach (var group in requested
                         .GroupBy(r => order.Lines.Single(l => l.Id == r.Key).ProductId))
            {
                var reservedRemaining = allocationsByProduct
                    .GetValueOrDefault(group.Key)?
                    .Sum(a => a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity)
                    ?? 0m;
                if (group.Sum(r => r.Value) > reservedRemaining)
                {
                    order.NeedsReReservation = true;
                    order.UpdatedAt = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    db.ChangeTracker.Clear();
                    var productName = order.Lines
                        .First(l => l.ProductId == group.Key).Product?.Name;
                    return Conflict(
                        $"رزرو فعال «{productName}» فقط {Fmt(reservedRemaining)} است و برای بارگیری {Fmt(group.Sum(r => r.Value))} کافی نیست؛ اول «رزرو مجدد» را انجام دهید.",
                        await OrderService.LoadOrderAsync(db, orderId, ct));
                }
            }

            // مقصد بارگیری: انبار خودروی سفر (فاز B) یا انبار در راه
            // عمومی برای بارگیری بدون سفر.
            Warehouse? transit;
            if (input.TransitWarehouseId is not null)
            {
                transit = await db.Warehouses.SingleOrDefaultAsync(
                    w => w.Id == input.TransitWarehouseId, ct);
                if (transit is null
                    || transit.Type != WarehouseTypes.Transit
                    || !transit.IsActive)
                    return Bad(
                        "انبار در راهِ خودرو برای بارگیری معتبر یا فعال نیست.");
            }
            else
            {
                transit = await InventoryService.ResolveTypedWarehouseAsync(
                    db, null, WarehouseTypes.Transit, "TRANSIT", ct);
                if (transit is null || !transit.IsActive)
                    return Bad("انبار در راهِ فعالی برای بارگیری پیدا نشد.");
            }
            var productIds = requested.Keys
                .Select(id => order.Lines.Single(l => l.Id == id).ProductId)
                .Distinct().ToList();
            await InventoryService.LockWarehouseProductsAsync(db,
                productIds.SelectMany(pid => new[]
                {
                    (order.WarehouseId, pid), (transit.Id, pid)
                }), ct);
            // پس از قفل انبار، تخصیص‌ها تازه خوانده می‌شوند.
            db.ChangeTracker.Clear();
            order = await OrderService.LoadOrderAsync(db, orderId, ct);
            // انبار در راه پس از پاک‌کردن ردیاب دوباره خوانده می‌شود تا EF
            // موجودیت جداشده را رکورد تازه نبیند.
            transit = await db.Warehouses.SingleAsync(w => w.Id == transit.Id, ct);
            reservation = await ReservationService.LoadReservationAsync(
                db, order!.ReservationId!.Value, ct);
            allocationsByProduct = reservation!.Allocations
                .Where(a => a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity > 0)
                .GroupBy(a => a.ProductId)
                .ToDictionary(g => g.Key, g => g
                    .OrderBy(a => a.StockBatch!.ExpiryDate is null)
                    .ThenBy(a => a.StockBatch!.ExpiryDate)
                    .ThenBy(a => a.Id).ToList());

            var loading = new SalesLoading
            {
                SalesOrderId = order.Id,
                FromWarehouseId = order.WarehouseId,
                TransitWarehouseId = transit.Id,
                DistributionTripId = input.DistributionTripId,
                TripStopId = input.TripStopId,
                Notes = Trimmed(input.Notes),
                CreatedAt = DateTime.UtcNow,
                IdempotencyKey = key
            };
            var movements = new List<StockMovement>();
            var movementIndex = 0;
            string? MovementKey() => key is null
                ? null : $"load-{key}-{++movementIndex}";

            foreach (var line in order.Lines.Where(l => requested.ContainsKey(l.Id)))
            {
                var left = requested[line.Id];
                foreach (var allocation in allocationsByProduct[line.ProductId])
                {
                    if (left <= 0)
                        break;
                    var allocationRemaining = allocation.Quantity
                        - allocation.ConsumedQuantity - allocation.ReleasedQuantity;
                    if (allocationRemaining <= 0)
                        continue;
                    if (InventoryService.IsExpired(allocation.StockBatch!, today))
                    {
                        order.NeedsReReservation = true;
                        order.UpdatedAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(ct);
                        await tx.CommitAsync(ct);
                        db.ChangeTracker.Clear();
                        return Conflict(
                            $"بچ «{allocation.StockBatch!.BatchCode}» کالای «{line.Product?.Name}» منقضی شده و قابل بارگیری و فروش نیست؛ با «رزرو مجدد» بچ تازه بگیرید.",
                            await OrderService.LoadOrderAsync(db, orderId, ct));
                    }
                    var take = Math.Min(left, allocationRemaining);
                    left -= take;
                    allocation.ConsumedQuantity += take;

                    var mainBalance = await db.InventoryBalances.SingleAsync(
                        b => b.WarehouseId == order.WarehouseId
                            && b.ProductId == line.ProductId
                            && b.StockBatchId == allocation.StockBatchId, ct);
                    if (mainBalance.Quantity < take)
                        return Conflict(
                            $"موجودی فیزیکی «{line.Product?.Name}» برای بارگیری کافی نیست.",
                            order);
                    mainBalance.Quantity -= take;
                    mainBalance.ReservedQuantity = Math.Max(
                        0, mainBalance.ReservedQuantity - take);
                    mainBalance.UpdatedAt = DateTime.UtcNow;

                    var transitBalance = await InventoryService.EnsureBalanceAsync(
                        db, transit.Id, line.ProductId,
                        allocation.StockBatchId, ct);
                    transitBalance.Quantity += take;
                    transitBalance.UpdatedAt = DateTime.UtcNow;

                    var product = line.Product!;
                    var issue = InventoryService.NewMovement(product,
                        order.Warehouse!, allocation.StockBatch!, "out",
                        MovementTypes.SalesIssue, take, mainBalance.Quantity,
                        $"بارگیری سفارش {order.OrderNumber}", take, product.Unit,
                        MovementKey());
                    issue.ReferenceType = "SalesOrder";
                    issue.ReferenceId = order.Id;
                    issue.ReservationAllocationId = allocation.Id;
                    movements.Add(issue);
                    var transitIn = InventoryService.NewMovement(product,
                        transit, allocation.StockBatch!, "in",
                        MovementTypes.TransferIn, take, transitBalance.Quantity,
                        $"ورود به خودرو برای سفارش {order.OrderNumber}",
                        take, product.Unit, MovementKey());
                    transitIn.ReferenceType = "SalesOrder";
                    transitIn.ReferenceId = order.Id;
                    transitIn.ReservationAllocationId = allocation.Id;
                    movements.Add(transitIn);

                    loading.Lines.Add(new SalesLoadingLine
                    {
                        SalesOrderLineId = line.Id,
                        ProductId = line.ProductId,
                        StockBatchId = allocation.StockBatchId,
                        ReservationAllocationId = allocation.Id,
                        Quantity = take
                    });
                }
                if (left > 0)
                    return Conflict(
                        $"رزرو فعال «{line.Product?.Name}» برای بارگیری کافی نیست؛ اول «رزرو مجدد» را انجام دهید.",
                        order);
                line.LoadedQuantity += requested[line.Id];
            }

            // وضعیت رزرو و سفارش پس از مصرف.
            var reservationRemaining = reservation.Allocations.Sum(
                a => a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity);
            reservation.Status = reservationRemaining > 0
                ? ReservationStatuses.PartiallyConsumed
                : ReservationStatuses.Consumed;
            var unloadedRemaining = order.Lines.Sum(l =>
                l.BaseQuantity - l.LoadedQuantity - l.RemainingCancelledQuantity);
            order.NeedsReReservation = unloadedRemaining > reservationRemaining;
            order.Status = order.Lines.Sum(l => l.DeliveredQuantity) > 0
                    && order.Lines.Any(l => l.DeliveredQuantity
                        + l.RemainingCancelledQuantity < l.BaseQuantity)
                ? SalesOrderStatuses.PartiallyDelivered
                : SalesOrderStatuses.Loaded;
            order.UpdatedAt = DateTime.UtcNow;

            db.SalesLoadings.Add(loading);
            db.StockMovements.AddRange(movements);
            await db.SaveChangesAsync(ct);
            loading.LoadingNumber = $"LOAD-{loading.Id:D6}";
            foreach (var productId in productIds)
                await InventoryService.SyncLegacyInventoryAsync(db, productId, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            db.ChangeTracker.Clear();
            return new FulfillmentResult(FulfillmentStatus.Created,
                await OrderService.LoadOrderAsync(db, orderId, ct),
                await LoadLoadingAsync(db, loading.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.SalesLoadings.AsNoTracking()
                .SingleOrDefaultAsync(l => l.IdempotencyKey == key, ct);
            if (replay is not null && replay.SalesOrderId == orderId)
                return new FulfillmentResult(FulfillmentStatus.Replayed,
                    await OrderService.LoadOrderAsync(db, orderId, ct),
                    await LoadLoadingAsync(db, replay.Id, ct));
            throw;
        }
    }

    // ---- تحویل و فاکتور ----

    // تحویل کامل یا جزئی از موجودی بارگیری‌شده‌ی روی خودرو؛ فاکتور همان
    // تحویل در همان تراکنش صادر می‌شود و بستانکاری مشتری روی آن اعمال
    // می‌شود. تحویل بیش از بارگیری‌شده‌ی تحویل‌نشده ممنوع است.
    public static async Task<FulfillmentResult> DeliverOrderAsync(
        HasebDbContext db, int orderId, DeliverOrderRequest input,
        CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if ((Trimmed(input.ReceiverName)?.Length ?? 0) > 200
            || (Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("نام گیرنده یا یادداشت تحویل بیش از حد طولانی است.");
        if (input.Lines is not null
            && (input.Lines.Count == 0
                || input.Lines.Any(l => l.OrderLineId <= 0 || l.Quantity <= 0)
                || input.Lines.GroupBy(l => l.OrderLineId).Any(g => g.Count() > 1)))
            return Bad("ردیف‌های تحویل باید معتبر، مثبت و بدون تکرار باشند.");

        if (key is not null)
        {
            var replay = await db.SalesDeliveries.AsNoTracking()
                .SingleOrDefaultAsync(d => d.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.SalesOrderId == orderId
                    ? await DeliveryReplayAsync(db, replay, ct)
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAsync(db, OrderLockNamespace, orderId, ct);
            db.ChangeTracker.Clear();
            var order = await OrderService.LoadOrderAsync(db, orderId, ct);
            if (order is null)
                return NotFound("سفارش پیدا نشد.");
            await LockAsync(db, CustomerLockNamespace, order.CustomerId, ct);
            if (key is not null)
            {
                var replay = await db.SalesDeliveries.AsNoTracking()
                    .SingleOrDefaultAsync(d => d.IdempotencyKey == key, ct);
                if (replay is not null)
                {
                    await tx.CommitAsync(ct);
                    return replay.SalesOrderId == orderId
                        ? await DeliveryReplayAsync(db, replay, ct)
                        : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                }
            }
            if (order.Status is not (SalesOrderStatuses.Loaded
                    or SalesOrderStatuses.PartiallyDelivered))
                return Conflict(InvalidTransition(order, "تحویل")
                    + (order.Status == SalesOrderStatuses.Reserved
                        ? " اول سفارش باید بارگیری شود." : ""), order);

            var loadingLines = await db.SalesLoadingLines
                .Include(x => x.SalesLoading)
                .Include(x => x.StockBatch)
                .Where(x => x.SalesLoading!.SalesOrderId == orderId)
                .OrderBy(x => x.SalesLoadingId).ThenBy(x => x.Id)
                .ToListAsync(ct);
            decimal LoadedUndelivered(int orderLineId) => loadingLines
                .Where(x => x.SalesOrderLineId == orderLineId)
                .Sum(x => x.Quantity - x.DeliveredQuantity
                    - x.ReturnedToWarehouseQuantity);

            var requested = new Dictionary<int, decimal>();
            foreach (var line in order.Lines)
            {
                var available = LoadedUndelivered(line.Id);
                var quantity = input.Lines?
                    .SingleOrDefault(l => l.OrderLineId == line.Id)?.Quantity
                    ?? (input.Lines is null ? available : 0m);
                if (quantity < 0 || quantity > available)
                    return Bad(
                        $"مقدار تحویل ردیف «{line.Product?.Name}» نمی‌تواند از مقدار بارگیری‌شده‌ی تحویل‌نشده ({Fmt(available)} {line.Product?.Unit}) بیشتر باشد.");
                if (quantity > 0)
                    requested[line.Id] = quantity;
            }
            if (input.Lines is not null && input.Lines.Any(
                    l => order.Lines.All(o => o.Id != l.OrderLineId)))
                return Bad("یکی از ردیف‌های تحویل متعلق به این سفارش نیست.");
            if (requested.Count == 0)
                return Bad("مقدار بارگیری‌شده‌ی تحویل‌نشده‌ای برای تحویل وجود ندارد.");

            var customer = await db.Customers.SingleAsync(
                c => c.Id == order.CustomerId, ct);
            var delivery = new SalesDelivery
            {
                SalesOrderId = order.Id,
                CustomerId = order.CustomerId,
                ReceiverName = Trimmed(input.ReceiverName),
                DistributionTripId = input.DistributionTripId,
                TripStopId = input.TripStopId,
                Notes = Trimmed(input.Notes),
                DeliveredAt = DateTime.UtcNow,
                IdempotencyKey = key
            };
            var invoice = new SalesInvoice
            {
                CustomerId = order.CustomerId,
                SalesOrderId = order.Id,
                IssuedAt = DateTime.UtcNow,
                PaymentTermsDays = customer.PaymentTermsDays,
                DueDate = DateTime.UtcNow.AddDays(customer.PaymentTermsDays)
            };
            var movements = new List<StockMovement>();
            var movementIndex = 0;

            foreach (var line in order.Lines.Where(l => requested.ContainsKey(l.Id)))
            {
                var quantity = requested[line.Id];
                var left = quantity;
                foreach (var loadingLine in loadingLines
                             .Where(x => x.SalesOrderLineId == line.Id))
                {
                    if (left <= 0)
                        break;
                    var available = loadingLine.Quantity
                        - loadingLine.DeliveredQuantity
                        - loadingLine.ReturnedToWarehouseQuantity;
                    if (available <= 0)
                        continue;
                    var take = Math.Min(left, available);
                    left -= take;
                    loadingLine.DeliveredQuantity += take;

                    var transitBalance = await db.InventoryBalances.SingleAsync(
                        b => b.WarehouseId
                                == loadingLine.SalesLoading!.TransitWarehouseId
                            && b.ProductId == line.ProductId
                            && b.StockBatchId == loadingLine.StockBatchId, ct);
                    if (transitBalance.Quantity < take)
                        return Conflict(
                            $"موجودی در راه «{line.Product?.Name}» برای تحویل کافی نیست.",
                            order);
                    transitBalance.Quantity -= take;
                    transitBalance.UpdatedAt = DateTime.UtcNow;

                    var movement = InventoryService.NewMovement(line.Product!,
                        loadingLine.SalesLoading.TransitWarehouse
                            ?? await db.Warehouses.SingleAsync(
                                w => w.Id == loadingLine.SalesLoading
                                    .TransitWarehouseId, ct),
                        loadingLine.StockBatch!, "out",
                        MovementTypes.SalesIssue, take, transitBalance.Quantity,
                        $"تحویل سفارش {order.OrderNumber} به مشتری",
                        take, line.Product!.Unit,
                        key is null ? null : $"deliver-{key}-{++movementIndex}");
                    movement.ReferenceType = "SalesOrder";
                    movement.ReferenceId = order.Id;
                    movements.Add(movement);

                    delivery.Lines.Add(new SalesDeliveryLine
                    {
                        SalesOrderLineId = line.Id,
                        SalesLoadingLineId = loadingLine.Id,
                        ProductId = line.ProductId,
                        StockBatchId = loadingLine.StockBatchId,
                        Quantity = take
                    });
                }
                if (left > 0)
                    return Conflict(
                        $"مقدار بارگیری‌شده‌ی «{line.Product?.Name}» برای تحویل کافی نیست.",
                        order);

                // مبلغ فاکتور این تحویل از سهم تجمعی ردیف سفارش می‌آید تا
                // جمع فاکتورهای جزئی دقیقاً جمع سفارش شود.
                var before = line.DeliveredQuantity;
                var after = before + quantity;
                var subtotal = CumulativeShare(line.LineSubtotal, after, line.BaseQuantity)
                    - CumulativeShare(line.LineSubtotal, before, line.BaseQuantity);
                var lineDiscount = CumulativeShare(line.LineDiscountAmount, after, line.BaseQuantity)
                    - CumulativeShare(line.LineDiscountAmount, before, line.BaseQuantity);
                var orderDiscount = CumulativeShare(line.OrderDiscountAllocated, after, line.BaseQuantity)
                    - CumulativeShare(line.OrderDiscountAllocated, before, line.BaseQuantity);
                var tax = CumulativeShare(line.LineTaxAmount, after, line.BaseQuantity)
                    - CumulativeShare(line.LineTaxAmount, before, line.BaseQuantity);
                invoice.Lines.Add(new SalesInvoiceLine
                {
                    SalesOrderLineId = line.Id,
                    ProductId = line.ProductId,
                    Quantity = quantity,
                    UnitPrice = line.UnitPrice,
                    DiscountPercent = line.DiscountPercent,
                    TaxRatePercent = line.TaxRatePercent,
                    LineSubtotal = subtotal,
                    LineDiscountAmount = lineDiscount,
                    OrderDiscountAllocated = orderDiscount,
                    LineTaxAmount = tax,
                    LineTotal = subtotal - lineDiscount - orderDiscount + tax
                });
                line.DeliveredQuantity = after;
            }

            invoice.Subtotal = invoice.Lines.Sum(l => l.LineSubtotal);
            invoice.LineDiscountTotal = invoice.Lines.Sum(l => l.LineDiscountAmount);
            invoice.OrderDiscountTotal = invoice.Lines.Sum(l => l.OrderDiscountAllocated);
            invoice.TaxTotal = invoice.Lines.Sum(l => l.LineTaxAmount);
            invoice.GrandTotal = invoice.Lines.Sum(l => l.LineTotal);
            delivery.Invoice = invoice;

            order.Status = order.Lines.All(l => l.DeliveredQuantity
                    + l.RemainingCancelledQuantity >= l.BaseQuantity)
                ? SalesOrderStatuses.Delivered
                : SalesOrderStatuses.PartiallyDelivered;
            order.UpdatedAt = DateTime.UtcNow;

            db.SalesDeliveries.Add(delivery);
            db.StockMovements.AddRange(movements);
            await db.SaveChangesAsync(ct);
            delivery.DeliveryNumber = $"DLV-{delivery.Id:D6}";
            invoice.InvoiceNumber = $"INV-{invoice.Id:D6}";
            await db.SaveChangesAsync(ct);

            // پیش‌دریافت/بستانکاری مشتری خودکار روی این فاکتور اعمال می‌شود.
            await AutoApplyCreditAsync(db, order.CustomerId, invoice.Id, ct);
            await tx.CommitAsync(ct);

            db.ChangeTracker.Clear();
            return new FulfillmentResult(FulfillmentStatus.Created,
                await OrderService.LoadOrderAsync(db, orderId, ct),
                Delivery: await LoadDeliveryAsync(db, delivery.Id, ct),
                Invoice: await LoadInvoiceAsync(db, invoice.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.SalesDeliveries.AsNoTracking()
                .SingleOrDefaultAsync(d => d.IdempotencyKey == key, ct);
            if (replay is not null && replay.SalesOrderId == orderId)
                return await DeliveryReplayAsync(db, replay, ct);
            throw;
        }
    }

    private static async Task<FulfillmentResult> DeliveryReplayAsync(
        HasebDbContext db, SalesDelivery delivery, CancellationToken ct)
    {
        var loaded = await LoadDeliveryAsync(db, delivery.Id, ct);
        return new FulfillmentResult(FulfillmentStatus.Replayed,
            await OrderService.LoadOrderAsync(db, delivery.SalesOrderId, ct),
            Delivery: loaded,
            Invoice: loaded?.Invoice is null
                ? null : await LoadInvoiceAsync(db, loaded.Invoice.Id, ct));
    }

    // ---- تکمیل سفارش ----

    // تکمیل عملیاتی: از تحویل‌شده مستقیم؛ از بارگیری‌شده/تحویل جزئی فقط با
    // دلیل لغو باقی‌مانده، آزادسازی رزرو باقی‌مانده و برگشت کالای
    // تحویل‌نشده‌ی روی خودرو به انبار اصلی با سند گردش.
    public static async Task<FulfillmentResult> CompleteOrderAsync(
        HasebDbContext db, int orderId, CompleteOrderRequest input,
        CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = Trimmed(input.Reason);
        if ((reason?.Length ?? 0) > 500)
            return Bad("دلیل تکمیل سفارش حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await OrderService.SyncExpiredOrderReservationsAsync(db, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, OrderLockNamespace, orderId, ct);
        db.ChangeTracker.Clear();
        var order = await OrderService.LoadOrderAsync(db, orderId, ct);
        if (order is null)
            return NotFound("سفارش پیدا نشد.");
        if (order.Status == SalesOrderStatuses.Completed
            && key is not null && order.CompleteIdempotencyKey == key)
        {
            await tx.CommitAsync(ct);
            return new FulfillmentResult(FulfillmentStatus.Replayed, order);
        }
        if (order.Status is not (SalesOrderStatuses.Delivered
                or SalesOrderStatuses.Loaded
                or SalesOrderStatuses.PartiallyDelivered))
            return Conflict(InvalidTransition(order, "تکمیل"), order);
        var hasRemaining = order.Lines.Any(l => l.DeliveredQuantity
            + l.RemainingCancelledQuantity < l.BaseQuantity);
        if (hasRemaining && reason is null)
            return Bad(
                "برای تکمیل سفارش با باقی‌مانده‌ی تحویل‌نشده، دلیل لغو باقی‌مانده الزامی است.");

        var movements = new List<StockMovement>();
        var movementIndex = 0;
        if (hasRemaining)
        {
            // آزادسازی رزرو باقی‌مانده‌ی بارگیری‌نشده.
            if (order.ReservationId is not null)
            {
                var reservation = await ReservationService.LoadReservationAsync(
                    db, order.ReservationId.Value, ct);
                if (reservation is not null)
                {
                    foreach (var allocation in reservation.Allocations.Where(a =>
                                 a.Quantity - a.ConsumedQuantity
                                     - a.ReleasedQuantity > 0))
                    {
                        var remaining = allocation.Quantity
                            - allocation.ConsumedQuantity
                            - allocation.ReleasedQuantity;
                        var balance = await db.InventoryBalances
                            .SingleOrDefaultAsync(b =>
                                b.WarehouseId == reservation.WarehouseId
                                && b.ProductId == allocation.ProductId
                                && b.StockBatchId == allocation.StockBatchId, ct);
                        if (balance is not null)
                        {
                            balance.ReservedQuantity = Math.Max(
                                0, balance.ReservedQuantity - remaining);
                            balance.UpdatedAt = DateTime.UtcNow;
                        }
                        allocation.ReleasedQuantity += remaining;
                    }
                    reservation.Status = reservation.Allocations
                            .Any(a => a.ConsumedQuantity > 0)
                        ? ReservationStatuses.Consumed
                        : ReservationStatuses.Released;
                }
            }

            // برگشت کالای تحویل‌نشده‌ی روی خودرو به انبار اصلی.
            var loadingLines = await db.SalesLoadingLines
                .Include(x => x.SalesLoading).Include(x => x.StockBatch)
                .Where(x => x.SalesLoading!.SalesOrderId == orderId)
                .ToListAsync(ct);
            foreach (var loadingLine in loadingLines)
            {
                var onVehicle = loadingLine.Quantity
                    - loadingLine.DeliveredQuantity
                    - loadingLine.ReturnedToWarehouseQuantity;
                if (onVehicle <= 0)
                    continue;
                var line = order.Lines.Single(
                    l => l.Id == loadingLine.SalesOrderLineId);
                var transitBalance = await db.InventoryBalances.SingleAsync(
                    b => b.WarehouseId
                            == loadingLine.SalesLoading!.TransitWarehouseId
                        && b.ProductId == loadingLine.ProductId
                        && b.StockBatchId == loadingLine.StockBatchId, ct);
                transitBalance.Quantity -= onVehicle;
                transitBalance.UpdatedAt = DateTime.UtcNow;
                var mainBalance = await InventoryService.EnsureBalanceAsync(
                    db, order.WarehouseId, loadingLine.ProductId,
                    loadingLine.StockBatchId, ct);
                mainBalance.Quantity += onVehicle;
                mainBalance.UpdatedAt = DateTime.UtcNow;
                loadingLine.ReturnedToWarehouseQuantity += onVehicle;

                var transitWarehouse = await db.Warehouses.SingleAsync(
                    w => w.Id == loadingLine.SalesLoading.TransitWarehouseId, ct);
                var outMovement = InventoryService.NewMovement(line.Product!,
                    transitWarehouse, loadingLine.StockBatch!, "out",
                    MovementTypes.TransferOut, onVehicle, transitBalance.Quantity,
                    $"برگشت باقی‌مانده‌ی سفارش {order.OrderNumber} از خودرو",
                    onVehicle, line.Product!.Unit,
                    key is null ? null : $"complete-{key}-{++movementIndex}");
                outMovement.ReferenceType = "SalesOrder";
                outMovement.ReferenceId = order.Id;
                movements.Add(outMovement);
                var inMovement = InventoryService.NewMovement(line.Product!,
                    order.Warehouse!, loadingLine.StockBatch!, "in",
                    MovementTypes.TransferIn, onVehicle, mainBalance.Quantity,
                    $"برگشت باقی‌مانده‌ی سفارش {order.OrderNumber} به انبار",
                    onVehicle, line.Product!.Unit,
                    key is null ? null : $"complete-{key}-{++movementIndex}");
                inMovement.ReferenceType = "SalesOrder";
                inMovement.ReferenceId = order.Id;
                movements.Add(inMovement);
            }

            foreach (var line in order.Lines)
                line.RemainingCancelledQuantity = Math.Max(0,
                    line.BaseQuantity - line.DeliveredQuantity);
        }

        order.Status = SalesOrderStatuses.Completed;
        order.CompletedAt = DateTime.UtcNow;
        order.CompletionReason = reason;
        order.CompleteIdempotencyKey = key;
        order.NeedsReReservation = false;
        order.UpdatedAt = DateTime.UtcNow;
        db.StockMovements.AddRange(movements);
        await db.SaveChangesAsync(ct);
        foreach (var productId in order.Lines.Select(l => l.ProductId).Distinct())
            await InventoryService.SyncLegacyInventoryAsync(db, productId, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        db.ChangeTracker.Clear();
        return new FulfillmentResult(FulfillmentStatus.Ok,
            await OrderService.LoadOrderAsync(db, orderId, ct));
    }

    // ---- مرجوعی مشتری ----

    // دریافت مرجوعی: فقط از مقدار تحویل‌شده‌ی مرجوع‌نشده، با بچ تحویل‌شده و
    // ورود فیزیکی به قرنطینه. بستانکاری در این قدم صادر نمی‌شود؛ پس از
    // تأیید بررسی و به مقدار پذیرفته‌شده است.
    public static async Task<FulfillmentResult> CreateReturnAsync(
        HasebDbContext db, int orderId, CreateReturnRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = Trimmed(input.Reason);
        if (reason is null)
            return Bad("دلیل مرجوعی الزامی است.");
        if (reason.Length > 500 || (Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("دلیل یا یادداشت مرجوعی بیش از حد طولانی است.");
        if (input.Lines is null || input.Lines.Count == 0
            || input.Lines.Any(l => l.OrderLineId <= 0 || l.Quantity <= 0)
            || input.Lines.GroupBy(l => l.OrderLineId).Any(g => g.Count() > 1))
            return Bad("مرجوعی دست‌کم یک ردیف معتبر و مثبت و بدون تکرار می‌خواهد.");

        if (key is not null)
        {
            var replay = await db.SalesReturns.AsNoTracking()
                .SingleOrDefaultAsync(r => r.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.SalesOrderId == orderId
                    ? new FulfillmentResult(FulfillmentStatus.Replayed,
                        await OrderService.LoadOrderAsync(db, orderId, ct),
                        Return: await LoadReturnAsync(db, replay.Id, ct))
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAsync(db, OrderLockNamespace, orderId, ct);
            db.ChangeTracker.Clear();
            var order = await OrderService.LoadOrderAsync(db, orderId, ct);
            if (order is null)
                return NotFound("سفارش پیدا نشد.");
            await LockAsync(db, CustomerLockNamespace, order.CustomerId, ct);
            if (key is not null)
            {
                var replay = await db.SalesReturns.AsNoTracking()
                    .SingleOrDefaultAsync(r => r.IdempotencyKey == key, ct);
                if (replay is not null)
                {
                    await tx.CommitAsync(ct);
                    return replay.SalesOrderId == orderId
                        ? new FulfillmentResult(FulfillmentStatus.Replayed,
                            await OrderService.LoadOrderAsync(db, orderId, ct),
                            Return: await LoadReturnAsync(db, replay.Id, ct))
                        : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                }
            }
            if (order.Status is not (SalesOrderStatuses.PartiallyDelivered
                    or SalesOrderStatuses.Delivered
                    or SalesOrderStatuses.Completed))
                return Conflict(InvalidTransition(order, "ثبت مرجوعی")
                    + " مرجوعی فقط برای کالای تحویل‌شده ثبت می‌شود.", order);

            SalesInvoice? invoice = null;
            if (input.InvoiceId is not null)
            {
                invoice = await db.SalesInvoices.SingleOrDefaultAsync(
                    i => i.Id == input.InvoiceId, ct);
                if (invoice is null)
                    return NotFound("فاکتور مرجوعی پیدا نشد.");
                if (invoice.SalesOrderId != orderId)
                    return Bad("فاکتور انتخاب‌شده متعلق به این سفارش نیست.");
            }

            var quarantine = await InventoryService.ResolveTypedWarehouseAsync(
                db, null, WarehouseTypes.Quarantine, "QUARANTINE", ct);
            if (quarantine is null || !quarantine.IsActive)
                return Bad("انبار قرنطینه‌ی فعالی برای دریافت مرجوعی پیدا نشد.");
            // مرجوعی روی مسیر (فاز B): مقصد فیزیکی فعلی انبار خودروست
            // و قرنطینه مقصد نهایی پس از برگشت خودروست.
            Warehouse? vehicleWarehouse = null;
            if (input.VehicleWarehouseId is not null)
            {
                vehicleWarehouse = await db.Warehouses.SingleOrDefaultAsync(
                    w => w.Id == input.VehicleWarehouseId, ct);
                if (vehicleWarehouse is null
                    || vehicleWarehouse.Type != WarehouseTypes.Transit
                    || !vehicleWarehouse.IsActive)
                    return Bad(
                        "انبار خودرو برای مرجوعی روی مسیر معتبر یا فعال نیست.");
            }
            var receivingWarehouse = vehicleWarehouse ?? quarantine;

            // بچ‌های تحویل‌شده و مقدار مرجوع‌شده‌ی قبلی هر بچ برای سقف مرجوعی.
            // ردیابی‌شده خوانده می‌شود چون بچ آن روی گردش قرنطینه می‌نشیند و
            // موجودیت جداشده را EF رکورد تازه می‌بیند.
            var deliveryLines = await db.SalesDeliveryLines
                .Include(x => x.StockBatch)
                .Where(x => x.SalesDelivery!.SalesOrderId == orderId)
                .ToListAsync(ct);
            var previousReturns = await db.SalesReturnLines.AsNoTracking()
                .Include(x => x.SalesReturn)
                .Where(x => x.SalesReturn!.SalesOrderId == orderId)
                .ToListAsync(ct);
            decimal CountedReturned(int orderLineId, int batchId) =>
                previousReturns
                    .Where(x => x.SalesOrderLineId == orderLineId
                        && x.StockBatchId == batchId)
                    .Sum(x => x.SalesReturn!.Status is
                            SalesReturnStatuses.Received
                            or SalesReturnStatuses.OnVehicle
                        ? x.Quantity
                        : x.AcceptedQuantity ?? 0m);

            var salesReturn = new SalesReturn
            {
                CustomerId = order.CustomerId,
                SalesOrderId = order.Id,
                SalesInvoiceId = invoice?.Id,
                QuarantineWarehouseId = quarantine.Id,
                DistributionTripId = input.DistributionTripId,
                TripStopId = input.TripStopId,
                VehicleWarehouseId = vehicleWarehouse?.Id,
                Status = vehicleWarehouse is null
                    ? SalesReturnStatuses.Received
                    : SalesReturnStatuses.OnVehicle,
                Reason = reason,
                Notes = Trimmed(input.Notes),
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = actor?.UserId,
                IdempotencyKey = key
            };
            var movements = new List<StockMovement>();
            var movementIndex = 0;

            foreach (var requestLine in input.Lines)
            {
                var line = order.Lines.SingleOrDefault(
                    l => l.Id == requestLine.OrderLineId);
                if (line is null)
                    return Bad("یکی از ردیف‌های مرجوعی متعلق به این سفارش نیست.");
                var returnable = line.DeliveredQuantity - line.ReturnedQuantity;
                if (requestLine.Quantity > returnable)
                    return Bad(
                        $"مقدار مرجوعی «{line.Product?.Name}» نمی‌تواند از مقدار تحویل‌شده‌ی مرجوع‌نشده ({Fmt(returnable)} {line.Product?.Unit}) بیشتر باشد.");

                // تخصیص بچ: نزدیک‌ترین انقضای تحویل‌شده اول (همان ترتیب FEFO).
                var batches = deliveryLines
                    .Where(x => x.SalesOrderLineId == line.Id)
                    .GroupBy(x => x.StockBatchId)
                    .Select(g => new
                    {
                        BatchId = g.Key,
                        Batch = g.First().StockBatch!,
                        Available = g.Sum(x => x.Quantity)
                            - CountedReturned(line.Id, g.Key)
                    })
                    .Where(b => b.Available > 0)
                    .OrderBy(b => b.Batch.ExpiryDate is null)
                    .ThenBy(b => b.Batch.ExpiryDate)
                    .ThenBy(b => b.BatchId)
                    .ToList();
                var left = requestLine.Quantity;
                foreach (var batch in batches)
                {
                    if (left <= 0)
                        break;
                    var take = Math.Min(left, batch.Available);
                    left -= take;
                    var balance = await InventoryService.EnsureBalanceAsync(
                        db, receivingWarehouse.Id, line.ProductId,
                        batch.BatchId, ct);
                    balance.Quantity += take;
                    balance.UpdatedAt = DateTime.UtcNow;
                    var movement = InventoryService.NewMovement(line.Product!,
                        receivingWarehouse, batch.Batch, "in",
                        MovementTypes.ReturnToQuarantine, take, balance.Quantity,
                        $"مرجوعی مشتری از سفارش {order.OrderNumber}: {reason}",
                        take, line.Product!.Unit,
                        key is null ? null : $"return-{key}-{++movementIndex}");
                    movement.ReferenceType = "SalesOrder";
                    movement.ReferenceId = order.Id;
                    movements.Add(movement);
                    salesReturn.Lines.Add(new SalesReturnLine
                    {
                        SalesOrderLineId = line.Id,
                        ProductId = line.ProductId,
                        StockBatchId = batch.BatchId,
                        Quantity = take,
                        UnitPrice = line.UnitPrice
                    });
                }
                if (left > 0)
                    return Bad(
                        $"بچ تحویل‌شده‌ی کافی برای مرجوعی «{line.Product?.Name}» وجود ندارد.");
                line.ReturnedQuantity += requestLine.Quantity;
            }

            order.UpdatedAt = DateTime.UtcNow;
            db.SalesReturns.Add(salesReturn);
            db.StockMovements.AddRange(movements);
            await db.SaveChangesAsync(ct);
            salesReturn.ReturnNumber = $"RET-{salesReturn.Id:D6}";
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            db.ChangeTracker.Clear();
            return new FulfillmentResult(FulfillmentStatus.Created,
                await OrderService.LoadOrderAsync(db, orderId, ct),
                Return: await LoadReturnAsync(db, salesReturn.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.SalesReturns.AsNoTracking()
                .SingleOrDefaultAsync(r => r.IdempotencyKey == key, ct);
            if (replay is not null && replay.SalesOrderId == orderId)
                return new FulfillmentResult(FulfillmentStatus.Replayed,
                    await OrderService.LoadOrderAsync(db, orderId, ct),
                    Return: await LoadReturnAsync(db, replay.Id, ct));
            throw;
        }
    }

    // تأیید بررسی مرجوعی: بستانکاری فقط به مقدار پذیرفته‌شده و با سهم
    // تجمعی مبلغ ردیف سفارش صادر و خودکار روی فاکتورها اعمال می‌شود.
    // کالای پذیرفته‌نشده از سقف مرجوعی آزاد می‌شود؛ فیزیکی در قرنطینه
    // می‌ماند تا با سند برگشت/حذف تعیین‌تکلیف شود.
    // فاز B: بازرس از توکن گرفته می‌شود (نام آزاد InspectedBy اعتباری
    // ندارد) و ثبت‌کننده‌ی مرجوعی نمی‌تواند بازرس خودش باشد، مگر مدیر
    // سیستم که در ممیزی علامت می‌خورد.
    public static async Task<FulfillmentResult> ApproveReturnAsync(
        HasebDbContext db, int returnId, ApproveReturnRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if ((Trimmed(input.InspectedBy)?.Length ?? 0) > 200
            || (Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("نام بررسی‌کننده یا یادداشت بررسی بیش از حد طولانی است.");
        if (input.Lines is not null
            && (input.Lines.Any(l => l.ReturnLineId <= 0 || l.AcceptedQuantity < 0)
                || input.Lines.GroupBy(l => l.ReturnLineId).Any(g => g.Count() > 1)))
            return Bad("ردیف‌های بررسی مرجوعی معتبر نیستند.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.SalesReturns.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == returnId, ct);
        if (existing is null)
            return NotFound("سند مرجوعی پیدا نشد.");
        await LockAsync(db, OrderLockNamespace, existing.SalesOrderId, ct);
        await LockAsync(db, CustomerLockNamespace, existing.CustomerId, ct);
        db.ChangeTracker.Clear();
        var salesReturn = await db.SalesReturns
            .Include(r => r.Lines)
            .SingleOrDefaultAsync(r => r.Id == returnId, ct);
        if (salesReturn is null)
            return NotFound("سند مرجوعی پیدا نشد.");
        if (salesReturn.Status != SalesReturnStatuses.Received)
        {
            if (key is not null && salesReturn.ApproveIdempotencyKey == key)
            {
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return new FulfillmentResult(FulfillmentStatus.Replayed,
                    await OrderService.LoadOrderAsync(
                        db, salesReturn.SalesOrderId, ct),
                    Return: await LoadReturnAsync(db, returnId, ct));
            }
            return Conflict(
                $"مرجوعی {salesReturn.ReturnNumber} در وضعیت «{SalesReturnStatuses.Label(salesReturn.Status)}» است و بررسی دوباره‌ی آن ممکن نیست.");
        }
        if (actor is null)
            return new FulfillmentResult(FulfillmentStatus.Forbidden,
                Error: "بازرسی مرجوعی فقط با کاربر واردشده و دسترسی تأیید برگشت ممکن است.");
        if (salesReturn.CreatedByUserId == actor.UserId
            && !actor.IsSystemAdmin)
            return new FulfillmentResult(FulfillmentStatus.Forbidden,
                Error: "تفکیک وظایف: ثبت‌کننده‌ی مرجوعی نمی‌تواند بازرس همان مرجوعی باشد؛ بازرسی باید از کاربر دیگری باشد.");
        if (input.Lines is not null && input.Lines.Any(
                l => salesReturn.Lines.All(x => x.Id != l.ReturnLineId)))
            return Bad("یکی از ردیف‌های بررسی متعلق به این مرجوعی نیست.");

        var order = await OrderService.LoadOrderAsync(
            db, salesReturn.SalesOrderId, ct);
        // پذیرفته‌شده‌ی قبلی هر ردیف سفارش برای سهم تجمعی بستانکاری.
        var previousAccepted = await db.SalesReturnLines.AsNoTracking()
            .Where(x => x.SalesReturn!.SalesOrderId == salesReturn.SalesOrderId
                && x.SalesReturn.Status == SalesReturnStatuses.Approved)
            .GroupBy(x => x.SalesOrderLineId)
            .Select(g => new
            {
                OrderLineId = g.Key,
                Quantity = g.Sum(x => x.AcceptedQuantity ?? 0m)
            })
            .ToDictionaryAsync(g => g.OrderLineId, g => g.Quantity, ct);

        var totalCredit = 0m;
        var totalAccepted = 0m;
        foreach (var group in salesReturn.Lines.GroupBy(l => l.SalesOrderLineId))
        {
            var orderLine = order!.Lines.Single(l => l.Id == group.Key);
            var acceptedByLine = group.ToDictionary(
                l => l.Id,
                l => input.Lines?
                    .SingleOrDefault(x => x.ReturnLineId == l.Id)
                    ?.AcceptedQuantity ?? l.Quantity);
            foreach (var returnLine in group)
            {
                var accepted = acceptedByLine[returnLine.Id];
                if (accepted > returnLine.Quantity)
                    return Bad(
                        $"مقدار پذیرفته‌شده نمی‌تواند از مقدار مرجوعی ({Fmt(returnLine.Quantity)}) بیشتر باشد.");
                returnLine.AcceptedQuantity = accepted;
                totalAccepted += accepted;
                orderLine.ReturnedQuantity -= returnLine.Quantity - accepted;
            }
            var acceptedTotal = acceptedByLine.Values.Sum();
            var before = previousAccepted.GetValueOrDefault(group.Key);
            var credit = CumulativeShare(orderLine.LineTotal,
                    before + acceptedTotal, orderLine.BaseQuantity)
                - CumulativeShare(orderLine.LineTotal, before,
                    orderLine.BaseQuantity);
            totalCredit += credit;
            // سهم بستانکاری میان بچ‌های همین ردیف متناسب با پذیرفته‌شده.
            var allocated = 0m;
            var groupLines = group.ToList();
            for (var i = 0; i < groupLines.Count; i++)
            {
                var returnLine = groupLines[i];
                returnLine.CreditAmount = i == groupLines.Count - 1
                    ? credit - allocated
                    : acceptedTotal == 0
                        ? 0m
                        : Money(credit * (returnLine.AcceptedQuantity ?? 0m)
                            / acceptedTotal);
                allocated += returnLine.CreditAmount;
            }
        }

        salesReturn.InspectedAt = DateTime.UtcNow;
        salesReturn.InspectedBy = actor!.DisplayName;
        salesReturn.InspectedByUserId = actor.UserId;
        salesReturn.InspectionNotes = Trimmed(input.Notes);
        salesReturn.ApproveIdempotencyKey = key;
        if (totalAccepted <= 0)
        {
            salesReturn.Status = SalesReturnStatuses.Rejected;
            salesReturn.CreditAmount = 0m;
        }
        else
        {
            salesReturn.Status = SalesReturnStatuses.Approved;
            salesReturn.CreditAmount = totalCredit;
        }
        order!.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        if (salesReturn.Status == SalesReturnStatuses.Approved)
        {
            salesReturn.CreditNoteNumber = $"CN-{salesReturn.Id:D6}";
            await db.SaveChangesAsync(ct);
            // بستانکاری اول روی فاکتور وصل به مرجوعی، بعد قدیمی‌ترین فاکتور باز.
            await AutoApplyCreditAsync(db, salesReturn.CustomerId,
                salesReturn.SalesInvoiceId, ct);
        }
        await AuditService.AppendAsync(db, actor,
            "returns.approve", "SalesReturn", salesReturn.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                returnNumber = salesReturn.ReturnNumber,
                status = salesReturn.Status,
                creditAmount = salesReturn.CreditAmount,
                creditNoteNumber = salesReturn.CreditNoteNumber,
                selfInspectionException =
                    salesReturn.CreatedByUserId == actor!.UserId
            }),
            reason: Trimmed(input.Notes), ct: ct);
        await tx.CommitAsync(ct);

        db.ChangeTracker.Clear();
        return new FulfillmentResult(FulfillmentStatus.Ok,
            await OrderService.LoadOrderAsync(db, salesReturn.SalesOrderId, ct),
            Return: await LoadReturnAsync(db, returnId, ct));
    }

    // ---- دریافت وجه مشتری ----

    // دریافت با تخصیص به یک یا چند فاکتور؛ تخصیص بیش از مانده‌ی فاکتور
    // ممنوع است و باقی‌مانده‌ی تخصیص‌نیافته پیش‌دریافت مشتری می‌ماند.
    public static async Task<FulfillmentResult> CreatePaymentAsync(
        HasebDbContext db, CreatePaymentRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (input.CustomerId <= 0)
            return Bad("مشتری دریافت باید مشخص باشد.");
        if (input.Amount <= 0)
            return Bad("مبلغ دریافت باید مثبت باشد.");
        var method = Trimmed(input.Method) ?? PaymentMethods.Cash;
        if (!PaymentMethods.IsValid(method))
            return Bad("روش دریافت معتبر نیست؛ نقد، کارت، چک، حواله یا سایر باشد.");
        var chequeError = ChequeService.ValidateDetails(method, input.Cheque);
        if (chequeError is not null)
            return Bad(chequeError);
        if (method == PaymentMethods.Cheque
            && input.TreasuryAccountId is not null)
            return Bad("برای دریافت چک حساب خزانه انتخاب نمی‌شود؛ حساب بانکی هنگام واگذاری/وصول چک تعیین می‌شود.");
        if (input.PendingTreasuryHandover
            && input.TreasuryAccountId is not null)
            return Bad("وصول راننده تا تحویل به خزانه حساب خزانه ندارد؛ حساب هنگام تحویل وجه تعیین می‌شود.");
        if ((Trimmed(input.Reference)?.Length ?? 0) > 200
            || (Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("مرجع یا یادداشت دریافت بیش از حد طولانی است.");
        var paymentDate = input.PaymentDate ?? DateTime.UtcNow;
        if (paymentDate.Kind == DateTimeKind.Unspecified)
            paymentDate = DateTime.SpecifyKind(paymentDate, DateTimeKind.Utc);
        if (paymentDate > DateTime.UtcNow.AddDays(1))
            return Bad("تاریخ دریافت نمی‌تواند در آینده باشد.");
        var allocations = input.Allocations ?? Array.Empty<PaymentAllocationRequest>();
        if (allocations.Any(a => a.InvoiceId <= 0 || a.Amount <= 0)
            || allocations.GroupBy(a => a.InvoiceId).Any(g => g.Count() > 1))
            return Bad("تخصیص‌های دریافت باید معتبر، مثبت و بدون تکرار فاکتور باشند.");
        if (allocations.Sum(a => a.Amount) > input.Amount)
            return Bad("جمع تخصیص‌ها نمی‌تواند از مبلغ دریافت بیشتر باشد.");

        if (key is not null)
        {
            var replay = await db.CustomerPayments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.CustomerId == input.CustomerId
                    ? new FulfillmentResult(FulfillmentStatus.Replayed,
                        Payment: await LoadPaymentAsync(db, replay.Id, ct))
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAsync(db, CustomerLockNamespace, input.CustomerId, ct);
            db.ChangeTracker.Clear();
            var customer = await db.Customers.SingleOrDefaultAsync(
                c => c.Id == input.CustomerId, ct);
            if (customer is null)
                return NotFound("مشتری پیدا نشد.");
            if (key is not null)
            {
                var replay = await db.CustomerPayments.AsNoTracking()
                    .SingleOrDefaultAsync(p => p.IdempotencyKey == key, ct);
                if (replay is not null)
                {
                    await tx.CommitAsync(ct);
                    return replay.CustomerId == input.CustomerId
                        ? new FulfillmentResult(FulfillmentStatus.Replayed,
                            Payment: await LoadPaymentAsync(db, replay.Id, ct))
                        : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                }
            }

            if (allocations.Count > 0)
            {
                var invoices = await db.SalesInvoices.AsNoTracking()
                    .Where(i => allocations.Select(a => a.InvoiceId)
                        .Contains(i.Id))
                    .ToListAsync(ct);
                if (invoices.Count != allocations.Count)
                    return NotFound("یکی از فاکتورهای تخصیص پیدا نشد.");
                if (invoices.Any(i => i.CustomerId != input.CustomerId))
                    return Bad("فاکتور تخصیص متعلق به این مشتری نیست.");
                var paid = await InvoicePaidAmountsAsync(
                    db, invoices.Select(i => i.Id).ToList(), ct);
                foreach (var allocation in allocations)
                {
                    var invoice = invoices.Single(i => i.Id == allocation.InvoiceId);
                    var remaining = invoice.GrandTotal - paid[invoice.Id];
                    if (allocation.Amount > remaining)
                        return Bad(
                            $"تخصیص به فاکتور {invoice.InvoiceNumber} نمی‌تواند از مانده‌ی آن ({Fmt(Math.Max(0, remaining))} تومان) بیشتر باشد.");
                }
            }

            // حساب خزانه‌ی دریافت (فاز A مالی): انتخاب صریح یا حساب
            // پیش‌فرض فعال؛ قفل حساب پس از قفل مشتری گرفته می‌شود.
            // دریافت چک (فاز B) تا وصول حساب و ردیف دفتر ندارد.
            TreasuryAccount? treasuryAccount = null;
            if (method != PaymentMethods.Cheque
                && !input.PendingTreasuryHandover)
            {
                var (resolved, accountError) =
                    await FinanceService.ResolveAndLockAccountAsync(
                        db, input.TreasuryAccountId, ct);
                if (accountError is not null)
                    return accountError.Status switch
                    {
                        FinanceStatus.NotFound => NotFound(accountError.Error!),
                        FinanceStatus.Conflict => Conflict(accountError.Error!),
                        _ => Bad(accountError.Error!)
                    };
                treasuryAccount = resolved;
            }

            var payment = new CustomerPayment
            {
                CustomerId = input.CustomerId,
                Amount = Money(input.Amount),
                Method = method,
                PaymentDate = paymentDate.ToUniversalTime(),
                Reference = Trimmed(input.Reference),
                Notes = Trimmed(input.Notes),
                TreasuryAccountId = treasuryAccount?.Id,
                DistributionTripId = input.DistributionTripId,
                DriverId = input.DriverId,
                IsPendingTreasuryHandover = input.PendingTreasuryHandover,
                CreatedAt = DateTime.UtcNow,
                IdempotencyKey = key,
                Allocations = allocations.Select(a => new PaymentAllocation
                {
                    SalesInvoiceId = a.InvoiceId,
                    Amount = Money(a.Amount)
                }).ToList()
            };
            db.CustomerPayments.Add(payment);
            await db.SaveChangesAsync(ct);
            payment.PaymentNumber = $"PAY-{payment.Id:D6}";
            await db.SaveChangesAsync(ct);
            if (method == PaymentMethods.Cheque)
            {
                // چک دریافتی ثبت می‌شود؛ تخصیص‌ها اثر دارند ولی ردیف
                // دفتر نقدی فقط هنگام وصول چک ساخته می‌شود.
                var createError = await ChequeService.CreateReceivedAsync(
                    db, payment, customer, input.Cheque!, actor, ct);
                if (createError is not null)
                    return Conflict(createError);
            }
            else if (input.PendingTreasuryHandover)
            {
                // وصول راننده (فاز B): ردیف دفتر هنگام تحویل وجه به
                // خزانه در فاز C ساخته می‌شود، نه هنگام وصول.
            }
            else
            {
                // ردیف دفتر خزانه در همان تراکنش سند ساخته می‌شود.
                var (_, entryError) = await FinanceService.PostEntryAsync(
                    db, treasuryAccount!, FinancialEntryTypes.CustomerReceipt,
                    FinancialEntrySourceTypes.CustomerPayment, payment.Id,
                    payment.PaymentNumber, payment.Amount, payment.PaymentDate,
                    $"دریافت از مشتری {customer.Name}", ct,
                    customerId: customer.Id, actor: actor);
                if (entryError is not null)
                    return Conflict(entryError);
            }
            await AuditService.AppendAsync(db, actor,
                "payments.create", "CustomerPayment", payment.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    paymentNumber = payment.PaymentNumber,
                    customerId = payment.CustomerId,
                    amount = payment.Amount, method = payment.Method,
                    treasuryAccountId = payment.TreasuryAccountId
                }), ct: ct);
            await tx.CommitAsync(ct);

            db.ChangeTracker.Clear();
            return new FulfillmentResult(FulfillmentStatus.Created,
                Payment: await LoadPaymentAsync(db, payment.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.CustomerPayments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.IdempotencyKey == key, ct);
            if (replay is not null && replay.CustomerId == input.CustomerId)
                return new FulfillmentResult(FulfillmentStatus.Replayed,
                    Payment: await LoadPaymentAsync(db, replay.Id, ct));
            throw;
        }
    }

    // برگشت دریافت اشتباه با سند برگشتی؛ سند حذف نمی‌شود و از محاسبه‌ی
    // مانده و وضعیت فاکتورها کنار می‌رود.
    public static async Task<FulfillmentResult> ReversePaymentAsync(
        HasebDbContext db, int paymentId, ReversePaymentRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = Trimmed(input.Reason);
        if (reason is null)
            return Bad("دلیل برگشت دریافت الزامی است.");
        if (reason.Length > 500)
            return Bad("دلیل برگشت دریافت حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.CustomerPayments.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == paymentId, ct);
        if (existing is null)
            return NotFound("سند دریافت پیدا نشد.");
        await LockAsync(db, CustomerLockNamespace, existing.CustomerId, ct);
        if (existing.TreasuryAccountId is not null)
            await FinanceService.LockAccountAsync(
                db, existing.TreasuryAccountId.Value, ct);
        db.ChangeTracker.Clear();
        var payment = await db.CustomerPayments
            .SingleOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null)
            return NotFound("سند دریافت پیدا نشد.");
        if (payment.IsReversed)
        {
            if (key is not null && payment.ReverseIdempotencyKey == key)
            {
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return new FulfillmentResult(FulfillmentStatus.Replayed,
                    Payment: await LoadPaymentAsync(db, paymentId, ct));
            }
            return Conflict(
                $"دریافت {payment.PaymentNumber} قبلاً برگشت خورده است و برگشت دوباره‌ی آن ممکن نیست.");
        }
        // دریافت چکِ وصول‌نشده مستقیم برگشت نمی‌خورد؛ برگشت چک همان
        // کار را با سابقه‌ی چک انجام می‌دهد. چک وصول‌شده با برگشت سند
        // اصلاح و وضعیتش «برگشت‌خورده» می‌شود.
        var linkedCheque = await db.Cheques
            .SingleOrDefaultAsync(c => c.CustomerPaymentId == payment.Id, ct);
        if (linkedCheque is not null
            && ChequeStatuses.IsOpen(linkedCheque.Status))
            return Conflict(
                $"این دریافت با چک {linkedCheque.ChequeNumber} ثبت شده و چک هنوز وصول نشده است؛ برای برگرداندن طلب مشتری، برگشت چک را در بخش چک‌ها ثبت کنید.");
        if (linkedCheque is not null
            && linkedCheque.Status == ChequeStatuses.Cleared)
        {
            linkedCheque.Status = ChequeStatuses.Reversed;
            linkedCheque.UpdatedAt = DateTime.UtcNow;
        }
        payment.IsReversed = true;
        payment.ReversedAt = DateTime.UtcNow;
        payment.ReversedByUserId = actor?.UserId;
        payment.ReversalReason = reason;
        payment.ReverseIdempotencyKey = key;
        await db.SaveChangesAsync(ct);
        // ردیف معکوس دفتر روی همان حساب؛ برگشت روی حساب غیرفعال و با
        // مانده‌ی منفی هم ثبت می‌شود. دریافت پیش از خزانه‌داری حساب و
        // ردیف دفتر ندارد.
        if (payment.TreasuryAccountId is not null)
        {
            var account = await db.TreasuryAccounts.SingleAsync(
                a => a.Id == payment.TreasuryAccountId.Value, ct);
            var originalEntryId = await db.FinancialEntries.AsNoTracking()
                .Where(e => e.SourceType
                        == FinancialEntrySourceTypes.CustomerPayment
                    && e.SourceId == payment.Id
                    && e.EntryType == FinancialEntryTypes.CustomerReceipt)
                .Select(e => (int?)e.Id).FirstOrDefaultAsync(ct);
            // بدون ردیف اصلی (دریافت پیش از خزانه‌داری یا چک وصول‌نشده)
            // ردیف معکوس هم ساخته نمی‌شود.
            if (originalEntryId is not null)
            {
            var (_, entryError) = await FinanceService.PostEntryAsync(
                db, account, FinancialEntryTypes.CustomerReceiptReversal,
                FinancialEntrySourceTypes.CustomerPayment, payment.Id,
                payment.PaymentNumber, -payment.Amount, DateTime.UtcNow,
                $"برگشت دریافت {payment.PaymentNumber}", ct,
                customerId: payment.CustomerId,
                reversalOfEntryId: originalEntryId, actor: actor,
                allowNegativeOverride: true);
            if (entryError is not null)
                return Conflict(entryError);
            }
        }
        await AuditService.AppendAsync(db, actor,
            "payments.reverse", "CustomerPayment", payment.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                paymentNumber = payment.PaymentNumber,
                customerId = payment.CustomerId,
                amount = payment.Amount
            }),
            reason: reason, ct: ct);
        await tx.CommitAsync(ct);

        db.ChangeTracker.Clear();
        return new FulfillmentResult(FulfillmentStatus.Ok,
            Payment: await LoadPaymentAsync(db, paymentId, ct));
    }

    // اعمال دستی بستانکاری مصرف‌نشده (پیش‌دریافت/مرجوعی) روی یک فاکتور باز.
    public static async Task<FulfillmentResult> ApplyCreditAsync(
        HasebDbContext db, int customerId, ApplyCreditRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        if (input.Amount is <= 0)
            return Bad("مبلغ اعمال بستانکاری باید مثبت باشد.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, CustomerLockNamespace, customerId, ct);
        db.ChangeTracker.Clear();
        var customer = await db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == customerId, ct);
        if (customer is null)
            return NotFound("مشتری پیدا نشد.");
        var invoice = await db.SalesInvoices.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == input.InvoiceId, ct);
        if (invoice is null)
            return NotFound("فاکتور پیدا نشد.");
        if (invoice.CustomerId != customerId)
            return Bad("فاکتور متعلق به این مشتری نیست.");
        var summary = await SummarizeInvoiceAsync(db, invoice, ct);
        if (summary.AmountRemaining <= 0)
            return Conflict($"فاکتور {invoice.InvoiceNumber} تسویه شده است.");
        var unapplied = (await UnappliedCreditSourcesAsync(db, customerId, ct))
            .Sum(s => s.Available);
        if (unapplied <= 0)
            return Conflict("بستانکاری مصرف‌نشده‌ای برای این مشتری وجود ندارد.");
        var amount = Math.Min(input.Amount ?? decimal.MaxValue,
            Math.Min(summary.AmountRemaining, unapplied));
        if (input.Amount is not null && input.Amount > amount)
            return Bad(
                $"مبلغ اعمال بستانکاری نمی‌تواند از کمینه‌ی مانده‌ی فاکتور ({Fmt(summary.AmountRemaining)} تومان) و بستانکاری مصرف‌نشده ({Fmt(unapplied)} تومان) بیشتر باشد.");
        await AutoApplyCreditAsync(db, customerId, invoice.Id, ct,
            maxAmount: amount, onlyInvoiceId: invoice.Id);
        await AuditService.AppendAsync(db, actor,
            "customers.credit.apply", "Customer", customerId.ToString(),
            afterJson: AuditService.Json(new
            {
                invoiceId = invoice.Id,
                invoiceNumber = invoice.InvoiceNumber,
                amount
            }), ct: ct);
        await tx.CommitAsync(ct);

        db.ChangeTracker.Clear();
        return new FulfillmentResult(FulfillmentStatus.Ok,
            Invoice: await LoadInvoiceAsync(db, invoice.Id, ct));
    }

    // ---- صورتحساب مشتری و خط زمانی سفارش ----

    public static async Task<List<StatementEntry>> StatementAsync(
        HasebDbContext db, int customerId, CancellationToken ct = default)
    {
        var entries = new List<StatementEntry>();
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId).ToListAsync(ct);
        foreach (var invoice in invoices)
            entries.Add(new StatementEntry(invoice.IssuedAt, "Invoice", "فاکتور",
                invoice.InvoiceNumber,
                $"سفارش {invoice.SalesOrderId}؛ موعد {invoice.DueDate:yyyy-MM-dd}",
                invoice.GrandTotal, 0m, 0m, invoice.SalesOrderId, invoice.Id));
        var returns = await db.SalesReturns.AsNoTracking()
            .Where(r => r.CustomerId == customerId
                && r.Status == SalesReturnStatuses.Approved
                && r.CreditAmount > 0).ToListAsync(ct);
        foreach (var salesReturn in returns)
            entries.Add(new StatementEntry(
                salesReturn.InspectedAt ?? salesReturn.CreatedAt,
                "CreditNote", "بستانکاری مرجوعی",
                salesReturn.CreditNoteNumber ?? salesReturn.ReturnNumber,
                $"مرجوعی {salesReturn.ReturnNumber}: {salesReturn.Reason}",
                0m, salesReturn.CreditAmount, 0m,
                salesReturn.SalesOrderId, salesReturn.SalesInvoiceId));
        var payments = await db.CustomerPayments.AsNoTracking()
            .Where(p => p.CustomerId == customerId).ToListAsync(ct);
        foreach (var payment in payments)
        {
            entries.Add(new StatementEntry(payment.PaymentDate, "Payment",
                "دریافت وجه", payment.PaymentNumber,
                PaymentMethods.Label(payment.Method)
                    + (payment.Reference is null ? "" : $"؛ مرجع {payment.Reference}"),
                0m, payment.Amount, 0m));
            if (payment.IsReversed)
                entries.Add(new StatementEntry(
                    payment.ReversedAt ?? payment.PaymentDate,
                    "PaymentReversal", "برگشت دریافت", payment.PaymentNumber,
                    payment.ReversalReason, payment.Amount, 0m, 0m));
        }
        var ordered = entries.OrderBy(e => e.Date)
            .ThenBy(e => e.DocumentNumber).ToList();
        var running = 0m;
        return ordered.Select(entry =>
        {
            running += entry.Debit - entry.Credit;
            return entry with { RunningBalance = running };
        }).ToList();
    }

    public static async Task<List<OrderTimelineEvent>> TimelineAsync(
        HasebDbContext db, SalesOrder order, CancellationToken ct = default)
    {
        var events = new List<OrderTimelineEvent>
        {
            new(order.CreatedAt, "Created", "سفارش ثبت شد",
                $"جمع سفارش {Fmt(order.GrandTotal)} تومان", order.OrderNumber)
        };
        if (order.ConfirmedAt is not null)
            events.Add(new OrderTimelineEvent(order.ConfirmedAt.Value,
                "Confirmed", "سفارش تأیید شد",
                order.CreditApproved || order.DiscountApproved
                    ? "با تأیید مدیر" : null, order.OrderNumber));
        if (order.Reservation is not null)
            events.Add(new OrderTimelineEvent(order.Reservation.CreatedAt,
                "Reserved", "موجودی رزرو شد (FEFO)",
                $"مهلت رزرو تا {order.Reservation.ExpiresAt:yyyy-MM-dd HH:mm} UTC",
                order.OrderNumber));
        var loadings = await db.SalesLoadings.AsNoTracking()
            .Include(l => l.Lines)
            .Where(l => l.SalesOrderId == order.Id).ToListAsync(ct);
        foreach (var loading in loadings)
            events.Add(new OrderTimelineEvent(loading.CreatedAt, "Loaded",
                "بارگیری انجام شد",
                $"{Fmt(loading.Lines.Sum(x => x.Quantity))} واحد به انبار در راه رفت",
                loading.LoadingNumber));
        var deliveries = await db.SalesDeliveries.AsNoTracking()
            .Include(d => d.Lines).Include(d => d.Invoice)
            .Where(d => d.SalesOrderId == order.Id).ToListAsync(ct);
        foreach (var delivery in deliveries)
        {
            events.Add(new OrderTimelineEvent(delivery.DeliveredAt, "Delivered",
                "تحویل به مشتری",
                $"{Fmt(delivery.Lines.Sum(x => x.Quantity))} واحد"
                    + (delivery.ReceiverName is null
                        ? "" : $"؛ گیرنده {delivery.ReceiverName}"),
                delivery.DeliveryNumber));
            if (delivery.Invoice is not null)
                events.Add(new OrderTimelineEvent(delivery.Invoice.IssuedAt,
                    "Invoiced", "فاکتور صادر شد",
                    $"جمع {Fmt(delivery.Invoice.GrandTotal)} تومان؛ موعد {delivery.Invoice.DueDate:yyyy-MM-dd}",
                    delivery.Invoice.InvoiceNumber));
        }
        var returns = await db.SalesReturns.AsNoTracking()
            .Where(r => r.SalesOrderId == order.Id).ToListAsync(ct);
        foreach (var salesReturn in returns)
        {
            events.Add(new OrderTimelineEvent(salesReturn.CreatedAt, "Returned",
                "مرجوعی در قرنطینه دریافت شد", salesReturn.Reason,
                salesReturn.ReturnNumber));
            if (salesReturn.InspectedAt is not null)
                events.Add(new OrderTimelineEvent(salesReturn.InspectedAt.Value,
                    salesReturn.Status == SalesReturnStatuses.Approved
                        ? "CreditNote" : "ReturnRejected",
                    salesReturn.Status == SalesReturnStatuses.Approved
                        ? "بستانکاری مرجوعی صادر شد" : "مرجوعی در بررسی رد شد",
                    salesReturn.Status == SalesReturnStatuses.Approved
                        ? $"مبلغ بستانکاری {Fmt(salesReturn.CreditAmount)} تومان"
                        : salesReturn.InspectionNotes,
                    salesReturn.CreditNoteNumber ?? salesReturn.ReturnNumber));
        }
        var invoiceIds = deliveries
            .Where(d => d.Invoice is not null)
            .Select(d => d.Invoice!.Id).ToList();
        if (invoiceIds.Count > 0)
        {
            var payments = await db.CustomerPayments.AsNoTracking()
                .Include(p => p.Allocations)
                .Where(p => p.Allocations.Any(
                    a => invoiceIds.Contains(a.SalesInvoiceId)))
                .ToListAsync(ct);
            foreach (var payment in payments)
            {
                var allocated = payment.Allocations
                    .Where(a => invoiceIds.Contains(a.SalesInvoiceId))
                    .Sum(a => a.Amount);
                events.Add(new OrderTimelineEvent(payment.PaymentDate, "Paid",
                    "دریافت وجه مشتری",
                    $"{Fmt(allocated)} تومان از دریافت {Fmt(payment.Amount)} تومانی به فاکتورهای این سفارش تخصیص یافت",
                    payment.PaymentNumber));
                if (payment.IsReversed)
                    events.Add(new OrderTimelineEvent(
                        payment.ReversedAt ?? payment.PaymentDate,
                        "PaymentReversed", "دریافت برگشت خورد",
                        payment.ReversalReason, payment.PaymentNumber));
            }
        }
        if (order.CompletedAt is not null)
            events.Add(new OrderTimelineEvent(order.CompletedAt.Value,
                "Completed", "سفارش تکمیل شد", order.CompletionReason,
                order.OrderNumber));
        if (order.CancelledAt is not null)
            events.Add(new OrderTimelineEvent(order.CancelledAt.Value,
                "Cancelled", "سفارش لغو شد", order.CancelReason,
                order.OrderNumber));
        return events.OrderBy(e => e.At).ToList();
    }

}
