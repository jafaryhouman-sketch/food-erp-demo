using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// پرداخت به تأمین‌کننده، بستانکاری، مانده و صورت‌حساب (فاز C خرید؛ سند
// طراحی docs/design/purchasing-suppliers-fa.md بخش‌های ۲٫۵ و ۴). مانده‌ی
// تأمین‌کننده همیشه محاسبه‌ای است: فاکتورهای نهایی − سندهای برگشتی
// فاکتور − بستانکاری برگشت‌های تأییدشده − پرداخت‌های برگشت‌نخورده.
// باقی‌مانده‌ی تخصیص‌نیافته‌ی پرداخت پیش‌پرداخت است و روی فاکتورهای
// بعدی اعمال می‌شود؛ پرداخت فاکتور دارای مغایرت تطبیق سه‌جانبه تأیید
// مدیر خرید/مالی و دلیل می‌خواهد.

public record SupplierPaymentAllocationRequest(
    int PurchaseInvoiceId, decimal Amount);

public record SupplierPaymentRequest(
    int SupplierId,
    decimal Amount,
    string? Method = null,
    DateTime? PaymentDate = null,
    string? Reference = null,
    string? Notes = null,
    IReadOnlyList<SupplierPaymentAllocationRequest>? Allocations = null,
    string? VarianceApprovalReason = null,
    string? IdempotencyKey = null,
    // حساب خزانه‌ی پرداخت (فاز A مالی)؛ خالی یعنی حساب پیش‌فرض فعال.
    // برای روش چک حساب تا پاس‌شدن چک خالی می‌ماند.
    int? TreasuryAccountId = null,
    // مشخصات چک پرداختی (فاز B مالی)؛ برای روش چک الزامی است و ردیف
    // دفتر فقط هنگام پاس‌شدن چک ساخته می‌شود.
    ChequeDetails? Cheque = null);

public record SupplierPaymentResult(
    PurchasingStatus Status,
    SupplierPayment? Payment = null,
    string? Error = null,
    PurchaseInvoice? Invoice = null);

// وضعیت پرداخت یک فاکتور خرید؛ محاسبه‌ای از تخصیص پرداخت‌های
// برگشت‌نخورده و بستانکاری‌های اعمال‌شده‌ی معتبر.
public record PurchaseInvoicePaymentSummary(
    PurchaseInvoice Invoice,
    decimal AmountPaid,
    decimal AmountRemaining,
    string PaymentStatus,
    bool IsOverdue);

public record SupplierStatementEntry(
    DateTime Date,
    string Type,
    string TypeLabel,
    string DocumentNumber,
    string? Description,
    decimal Debit,
    decimal Credit,
    decimal RunningBalance,
    int? PurchaseInvoiceId = null,
    int? SupplierPaymentId = null,
    int? PurchaseReturnId = null);

public record SupplierStatement(
    int SupplierId,
    string SupplierCode,
    string SupplierName,
    IReadOnlyList<SupplierStatementEntry> Entries,
    SupplierPayableSummary Summary);

public static class SupplierFinanceService
{
    // قفل سریالی‌کردن عملیات مالی هر تأمین‌کننده (پرداخت، برگشت پرداخت،
    // اعمال بستانکاری، تأیید برگشت کالا) تا تخصیص هم‌زمان روی یک فاکتور
    // از مانده‌اش بیشتر نشود. ترتیب قفل‌ها: سفارش خرید و فاکتور پیش از
    // این قفل گرفته می‌شوند و این قفل پیش از قفل انبار+کالا.
    private const int SupplierFinanceLockNamespace = 727007;

    internal static async Task LockSupplierAsync(
        HasebDbContext db, int supplierId, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { SupplierFinanceLockNamespace, supplierId }, ct);
    }

    private static SupplierPaymentResult Bad(string error) =>
        new(PurchasingStatus.BadRequest, Error: error);

    private static SupplierPaymentResult Conflict(string error) =>
        new(PurchasingStatus.Conflict, Error: error);

    private static SupplierPaymentResult Forbidden(string error) =>
        new(PurchasingStatus.Forbidden, Error: error);

    private static SupplierPaymentResult NotFound(string error) =>
        new(PurchasingStatus.NotFound, Error: error);

    public static async Task<SupplierPayment?> LoadPaymentAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.SupplierPayments.AsNoTracking()
            .Include(p => p.Supplier)
            .Include(p => p.TreasuryAccount)
            .Include(p => p.Allocations).ThenInclude(a => a.PurchaseInvoice)
            .SingleOrDefaultAsync(p => p.Id == id, ct);

    // ---- محاسبه‌های مالی ----

    // مبلغ تسویه‌شده‌ی هر فاکتور: تخصیص پرداخت‌های برگشت‌نخورده +
    // بستانکاری‌های اعمال‌شده‌ای که منبعشان هنوز معتبر است (پرداخت
    // برگشت‌خورده و برگشت تأییدنشده منبع معتبر نیستند).
    public static async Task<Dictionary<int, decimal>> InvoicePaidAmountsAsync(
        HasebDbContext db, IReadOnlyCollection<int> invoiceIds,
        CancellationToken ct = default)
    {
        var paid = invoiceIds.ToDictionary(id => id, _ => 0m);
        if (invoiceIds.Count == 0)
            return paid;

        var allocations = await db.SupplierPaymentAllocations.AsNoTracking()
            .Where(a => invoiceIds.Contains(a.PurchaseInvoiceId)
                && !a.SupplierPayment!.IsReversed)
            .GroupBy(a => a.PurchaseInvoiceId)
            .Select(g => new { InvoiceId = g.Key, Total = g.Sum(a => a.Amount) })
            .ToListAsync(ct);
        foreach (var row in allocations)
            paid[row.InvoiceId] += row.Total;

        var applications = await db.SupplierCreditApplications.AsNoTracking()
            .Where(a => invoiceIds.Contains(a.PurchaseInvoiceId))
            .ToListAsync(ct);
        if (applications.Count > 0)
        {
            var reversedPaymentIds = await db.SupplierPayments.AsNoTracking()
                .Where(p => p.IsReversed).Select(p => p.Id).ToListAsync(ct);
            var approvedReturnIds = await db.PurchaseReturns.AsNoTracking()
                .Where(r => r.Status == PurchaseReturnStatuses.Approved)
                .Select(r => r.Id).ToListAsync(ct);
            foreach (var application in applications)
            {
                var valid = application.SourceType switch
                {
                    SupplierCreditSourceTypes.Payment =>
                        !reversedPaymentIds.Contains(application.SourceId),
                    SupplierCreditSourceTypes.PurchaseReturn =>
                        approvedReturnIds.Contains(application.SourceId),
                    _ => false
                };
                if (valid)
                    paid[application.PurchaseInvoiceId] += application.Amount;
            }
        }
        return paid;
    }

    public static string PaymentStatusOf(
        PurchaseInvoice invoice, decimal amountPaid)
    {
        if (invoice.GrandTotal - amountPaid <= 0)
            return PurchaseInvoicePaymentStatuses.Paid;
        return amountPaid > 0
            ? PurchaseInvoicePaymentStatuses.PartiallyPaid
            : PurchaseInvoicePaymentStatuses.Unpaid;
    }

    public static async Task<List<PurchaseInvoicePaymentSummary>>
        SummarizeInvoicesAsync(
            HasebDbContext db, IReadOnlyList<PurchaseInvoice> invoices,
            CancellationToken ct = default)
    {
        var paid = await InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return invoices.Select(invoice =>
        {
            var amountPaid = Math.Min(paid[invoice.Id], invoice.GrandTotal);
            var remaining = invoice.GrandTotal - amountPaid;
            return new PurchaseInvoicePaymentSummary(
                invoice, amountPaid, remaining,
                PaymentStatusOf(invoice, amountPaid),
                remaining > 0 && invoice.DueDate < today
                    && invoice.DocumentType
                        == PurchaseInvoiceDocumentTypes.Invoice
                    && invoice.Status == PurchaseInvoiceStatuses.Finalized);
        }).ToList();
    }

    // بستانکاری مصرف‌نشده‌ی تأمین‌کننده به ترتیب قدیمی‌ترین منبع:
    // پیش‌پرداخت (پرداخت تخصیص‌نیافته و برگشت‌نخورده) و بستانکاری
    // برگشت تأییدشده.
    private record CreditSource(
        string SourceType, int SourceId, DateTime Date, decimal Available);

    private static async Task<List<CreditSource>> UnappliedCreditSourcesAsync(
        HasebDbContext db, int supplierId, CancellationToken ct)
    {
        var sources = new List<CreditSource>();
        var payments = await db.SupplierPayments.AsNoTracking()
            .Include(p => p.Allocations)
            .Where(p => p.SupplierId == supplierId && !p.IsReversed)
            .OrderBy(p => p.PaymentDate).ThenBy(p => p.Id)
            .ToListAsync(ct);
        var returns = await db.PurchaseReturns.AsNoTracking()
            .Where(r => r.SupplierId == supplierId
                && r.Status == PurchaseReturnStatuses.Approved
                && r.CreditAmount > 0)
            .OrderBy(r => r.DecidedAt).ThenBy(r => r.Id)
            .ToListAsync(ct);
        var applications = await db.SupplierCreditApplications.AsNoTracking()
            .Where(a => a.SupplierId == supplierId)
            .ToListAsync(ct);

        foreach (var payment in payments)
        {
            var used = payment.Allocations.Sum(a => a.Amount)
                + applications.Where(a =>
                        a.SourceType == SupplierCreditSourceTypes.Payment
                        && a.SourceId == payment.Id)
                    .Sum(a => a.Amount);
            if (payment.Amount - used > 0)
                sources.Add(new CreditSource(
                    SupplierCreditSourceTypes.Payment, payment.Id,
                    payment.PaymentDate, payment.Amount - used));
        }
        foreach (var purchaseReturn in returns)
        {
            var used = applications.Where(a =>
                    a.SourceType == SupplierCreditSourceTypes.PurchaseReturn
                    && a.SourceId == purchaseReturn.Id)
                .Sum(a => a.Amount);
            if (purchaseReturn.CreditAmount - used > 0)
                sources.Add(new CreditSource(
                    SupplierCreditSourceTypes.PurchaseReturn,
                    purchaseReturn.Id,
                    purchaseReturn.DecidedAt ?? purchaseReturn.CreatedAt,
                    purchaseReturn.CreditAmount - used));
        }
        return sources.OrderBy(s => s.Date).ThenBy(s => s.SourceId).ToList();
    }

    public static async Task<decimal> UnappliedCreditAsync(
        HasebDbContext db, int supplierId, CancellationToken ct = default) =>
        (await UnappliedCreditSourcesAsync(db, supplierId, ct))
            .Sum(s => s.Available);

    // اعمال خودکار بستانکاری مصرف‌نشده روی فاکتورهای باز تأمین‌کننده
    // (فاکتور ترجیحی اول، بعد قدیمی‌ترین سررسید). فاکتور دارای مغایرت
    // تطبیق از اعمال خودکار کنار می‌رود تا تأیید پرداخت مغایرت دور زده
    // نشود؛ اعمال روی آن فقط دستی و با تأیید و دلیل است. داخل تراکنش
    // جاری صدا زده می‌شود.
    internal static async Task<decimal> AutoApplyCreditAsync(
        HasebDbContext db, int supplierId, int? preferredInvoiceId,
        CancellationToken ct, ActorContext? actor = null,
        decimal? maxAmount = null, int? onlyInvoiceId = null,
        bool allowVariance = false, string? idempotencyKey = null)
    {
        var sources = await UnappliedCreditSourcesAsync(db, supplierId, ct);
        if (sources.Count == 0)
            return 0m;
        var invoices = await db.PurchaseInvoices.AsNoTracking()
            .Where(i => i.SupplierId == supplierId
                && i.DocumentType == PurchaseInvoiceDocumentTypes.Invoice
                && i.Status == PurchaseInvoiceStatuses.Finalized
                && (allowVariance
                    || i.MatchStatus != PurchaseInvoiceMatchStatuses.Variance)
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
        var firstApplication = true;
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
                db.SupplierCreditApplications.Add(new SupplierCreditApplication
                {
                    SupplierId = supplierId,
                    SourceType = source.SourceType,
                    SourceId = source.SourceId,
                    PurchaseInvoiceId = invoice.Id,
                    Amount = amount,
                    CreatedByUserId = actor?.UserId,
                    CreatedAt = DateTime.UtcNow,
                    // کلید ضدتکرار اعمال دستی روی نخستین ردیف می‌نشیند.
                    IdempotencyKey = firstApplication ? idempotencyKey : null
                });
                firstApplication = false;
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

    // مانده‌ی بدهی تأمین‌کننده محاسبه‌ای است و ستون دستی ندارد؛
    // پیش‌پرداخت مصرف‌نشده جدا گزارش می‌شود تا مانده‌ی منفی معنا داشته
    // باشد. آشتی: مانده = مانده‌ی فاکتورهای باز − بستانکاری مصرف‌نشده.
    public static async Task<SupplierPayableSummary?> ComputePayableAsync(
        HasebDbContext db, int supplierId, CancellationToken ct = default)
    {
        if (!await db.Suppliers.AnyAsync(s => s.Id == supplierId, ct))
            return null;
        var documents = await db.PurchaseInvoices.AsNoTracking()
            .Where(i => i.SupplierId == supplierId)
            .ToListAsync(ct);
        var totalInvoiced = documents
            .Where(d => d.DocumentType == PurchaseInvoiceDocumentTypes.Invoice)
            .Sum(d => d.GrandTotal);
        var totalCreditNotes = documents
            .Where(d => d.DocumentType == PurchaseInvoiceDocumentTypes.CreditNote)
            .Sum(d => d.GrandTotal);
        var totalPayments = await db.SupplierPayments.AsNoTracking()
            .Where(p => p.SupplierId == supplierId && !p.IsReversed)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var totalReturnCredits = await db.PurchaseReturns.AsNoTracking()
            .Where(r => r.SupplierId == supplierId
                && r.Status == PurchaseReturnStatuses.Approved)
            .SumAsync(r => (decimal?)r.CreditAmount, ct) ?? 0m;
        var balance = totalInvoiced - totalCreditNotes
            - totalReturnCredits - totalPayments;

        var openInvoices = documents.Where(d =>
            d.DocumentType == PurchaseInvoiceDocumentTypes.Invoice
            && d.Status == PurchaseInvoiceStatuses.Finalized).ToList();
        var summaries = await SummarizeInvoicesAsync(db, openInvoices, ct);
        var open = summaries.Where(s => s.AmountRemaining > 0).ToList();
        var overdue = open.Where(s => s.IsOverdue).ToList();
        var prepayment = await UnappliedCreditAsync(db, supplierId, ct);
        return new SupplierPayableSummary(
            supplierId, totalInvoiced, totalCreditNotes, balance,
            open.Count, open.Sum(s => s.AmountRemaining),
            overdue.Count, overdue.Sum(s => s.AmountRemaining),
            totalPayments, totalReturnCredits, prepayment);
    }

    // ---- پرداخت ----

    public static async Task<SupplierPaymentResult> CreatePaymentAsync(
        HasebDbContext db, SupplierPaymentRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (input.SupplierId <= 0)
            return Bad("تأمین‌کننده‌ی پرداخت باید مشخص باشد.");
        if (input.Amount <= 0)
            return Bad("مبلغ پرداخت باید مثبت باشد.");
        var method = PurchasingService.Trimmed(input.Method)
            ?? PaymentMethods.Cash;
        if (!PaymentMethods.IsValid(method))
            return Bad("روش پرداخت معتبر نیست؛ نقد، کارت، چک، حواله یا سایر باشد.");
        var chequeError = ChequeService.ValidateDetails(method, input.Cheque);
        if (chequeError is not null)
            return Bad(chequeError);
        if (method == PaymentMethods.Cheque
            && input.TreasuryAccountId is not null)
            return Bad("برای پرداخت با چک حساب خزانه انتخاب نمی‌شود؛ حساب بانکی هنگام پاس‌کردن چک تعیین می‌شود.");
        var reference = PurchasingService.Trimmed(input.Reference);
        var notes = PurchasingService.Trimmed(input.Notes);
        var varianceReason =
            PurchasingService.Trimmed(input.VarianceApprovalReason);
        if ((reference?.Length ?? 0) > 200)
            return Bad("مرجع پرداخت حداکثر ۲۰۰ نویسه می‌تواند باشد.");
        if ((notes?.Length ?? 0) > 1000)
            return Bad("یادداشت پرداخت حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        if ((varianceReason?.Length ?? 0) > 500)
            return Bad("دلیل تأیید پرداخت مغایرت حداکثر ۵۰۰ نویسه می‌تواند باشد.");
        var paymentDate = input.PaymentDate ?? DateTime.UtcNow;
        if (paymentDate.Kind == DateTimeKind.Unspecified)
            paymentDate = DateTime.SpecifyKind(paymentDate, DateTimeKind.Utc);
        if (paymentDate > DateTime.UtcNow.AddDays(1))
            return Bad("تاریخ پرداخت نمی‌تواند در آینده باشد.");

        var amount = PurchasingService.Money(input.Amount);
        var allocations = (input.Allocations
                ?? Array.Empty<SupplierPaymentAllocationRequest>())
            .Select(a => new SupplierPaymentAllocationRequest(
                a.PurchaseInvoiceId, PurchasingService.Money(a.Amount)))
            .ToList();
        if (allocations.Any(a => a.PurchaseInvoiceId <= 0 || a.Amount <= 0)
            || allocations.GroupBy(a => a.PurchaseInvoiceId)
                .Any(g => g.Count() > 1))
            return Bad("تخصیص‌های پرداخت باید معتبر، مثبت و بدون تکرار فاکتور باشند.");
        if (allocations.Sum(a => a.Amount) > amount)
            return Bad("جمع تخصیص‌ها نمی‌تواند از مبلغ پرداخت بیشتر باشد؛ باقی‌مانده پیش‌پرداخت می‌شود.");

        if (key is not null)
        {
            var replay = await db.SupplierPayments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.SupplierId == input.SupplierId
                    ? new SupplierPaymentResult(PurchasingStatus.Replayed,
                        await LoadPaymentAsync(db, replay.Id, ct))
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockSupplierAsync(db, input.SupplierId, ct);
            db.ChangeTracker.Clear();
            // پرداخت بدهی موجود به تأمین‌کننده‌ی غیرفعال مجاز است؛
            // غیرفعال‌سازی فقط تعهد خرید تازه را می‌بندد.
            var supplier = await db.Suppliers.SingleOrDefaultAsync(
                s => s.Id == input.SupplierId, ct);
            if (supplier is null)
                return NotFound("تأمین‌کننده پیدا نشد.");
            if (key is not null)
            {
                var replay = await db.SupplierPayments.AsNoTracking()
                    .SingleOrDefaultAsync(p => p.IdempotencyKey == key, ct);
                if (replay is not null)
                {
                    await tx.CommitAsync(ct);
                    return replay.SupplierId == input.SupplierId
                        ? new SupplierPaymentResult(PurchasingStatus.Replayed,
                            await LoadPaymentAsync(db, replay.Id, ct))
                        : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                }
            }

            var hasVarianceInvoice = false;
            if (allocations.Count > 0)
            {
                var invoices = await db.PurchaseInvoices.AsNoTracking()
                    .Where(i => allocations.Select(a => a.PurchaseInvoiceId)
                        .Contains(i.Id))
                    .ToListAsync(ct);
                if (invoices.Count != allocations.Count)
                    return NotFound("یکی از فاکتورهای تخصیص پیدا نشد.");
                if (invoices.Any(i => i.SupplierId != input.SupplierId))
                    return Bad("فاکتور تخصیص متعلق به این تأمین‌کننده نیست.");
                foreach (var invoice in invoices)
                {
                    if (invoice.DocumentType
                        != PurchaseInvoiceDocumentTypes.Invoice)
                        return Conflict(
                            $"سند {invoice.InvoiceNumber} سند برگشتی است و قابل پرداخت نیست.");
                    if (invoice.Status == PurchaseInvoiceStatuses.Reversed)
                        return Conflict(
                            $"فاکتور {invoice.InvoiceNumber} برگشت خورده است و قابل پرداخت نیست؛ فاکتور اصلاحی تازه ثبت کنید.");
                }
                hasVarianceInvoice = invoices.Any(i =>
                    i.MatchStatus == PurchaseInvoiceMatchStatuses.Variance);
                var paid = await InvoicePaidAmountsAsync(
                    db, invoices.Select(i => i.Id).ToList(), ct);
                foreach (var allocation in allocations)
                {
                    var invoice = invoices.Single(
                        i => i.Id == allocation.PurchaseInvoiceId);
                    var remaining = invoice.GrandTotal - paid[invoice.Id];
                    if (allocation.Amount > remaining)
                        return Bad(
                            $"تخصیص به فاکتور {invoice.InvoiceNumber} نمی‌تواند از مانده‌ی آن ({Math.Max(0, remaining):0.##} تومان) بیشتر باشد؛ اضافه‌ی پرداخت را بدون تخصیص به‌عنوان پیش‌پرداخت ثبت کنید.");
                }
            }

            // پرداخت فاکتور دارای مغایرت تأیید مدیر خرید/مالی و دلیل
            // می‌خواهد (سند طراحی بخش ۴).
            if (hasVarianceInvoice)
            {
                if (actor?.HasPermission("purchase-invoices.match.approve")
                    != true)
                    return Forbidden(
                        "پرداخت فاکتور دارای مغایرت تطبیق سه‌جانبه فقط با دسترسی «تأیید استثنای تطبیق» مدیر خرید/مالی و دلیل ثبت می‌شود.");
                if (varianceReason is null)
                    return Bad("پرداخت فاکتور دارای مغایرت دلیل تأیید می‌خواهد.");
            }

            // حساب خزانه‌ی پرداخت (فاز A مالی): انتخاب صریح یا حساب
            // پیش‌فرض فعال؛ قفل حساب پس از قفل تأمین‌کننده گرفته می‌شود.
            // پرداخت با چک (فاز B) تا پاس‌شدن حساب و ردیف دفتر ندارد و
            // موجودی حساب هم آن لحظه بررسی نمی‌شود.
            TreasuryAccount? treasuryAccount = null;
            if (method != PaymentMethods.Cheque)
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

            var payment = new SupplierPayment
            {
                SupplierId = input.SupplierId,
                Amount = amount,
                Method = method,
                PaymentDate = paymentDate.ToUniversalTime(),
                Reference = reference,
                Notes = notes,
                TreasuryAccountId = treasuryAccount?.Id,
                VarianceApprovalReason = hasVarianceInvoice
                    ? varianceReason : null,
                CreatedByUserId = actor?.UserId,
                CreatedAt = DateTime.UtcNow,
                IdempotencyKey = key,
                Allocations = allocations.Select(a =>
                    new SupplierPaymentAllocation
                    {
                        PurchaseInvoiceId = a.PurchaseInvoiceId,
                        Amount = a.Amount
                    }).ToList()
            };
            db.SupplierPayments.Add(payment);
            await db.SaveChangesAsync(ct);
            payment.PaymentNumber = $"SPAY-{payment.Id:D6}";
            await db.SaveChangesAsync(ct);
            if (method == PaymentMethods.Cheque)
            {
                // چک پرداختی صادر می‌شود؛ تخصیص‌ها اثر دارند ولی ردیف
                // دفتر فقط هنگام پاس‌شدن چک ساخته می‌شود.
                var createError = await ChequeService.CreateIssuedAsync(
                    db, payment, supplier, input.Cheque!, actor, ct);
                if (createError is not null)
                    return Conflict(createError);
            }
            else
            {
                // ردیف دفتر خزانه در همان تراکنش سند؛ موجودی ناکافی حساب
                // بدون اجازه‌ی مانده‌ی منفی کل پرداخت را برمی‌گرداند.
                var (_, entryError) = await FinanceService.PostEntryAsync(
                    db, treasuryAccount!, FinancialEntryTypes.SupplierPayment,
                    FinancialEntrySourceTypes.SupplierPayment, payment.Id,
                    payment.PaymentNumber, -payment.Amount, payment.PaymentDate,
                    $"پرداخت به تأمین‌کننده {supplier.Name}", ct,
                    supplierId: supplier.Id, actor: actor);
                if (entryError is not null)
                    return Conflict(entryError);
            }
            await AuditService.AppendAsync(db, actor,
                "supplier-payments.create", "SupplierPayment",
                payment.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    paymentNumber = payment.PaymentNumber,
                    supplierId = payment.SupplierId,
                    amount = payment.Amount,
                    method = payment.Method,
                    allocatedAmount = allocations.Sum(a => a.Amount),
                    prepaymentAmount =
                        payment.Amount - allocations.Sum(a => a.Amount),
                    treasuryAccountId = payment.TreasuryAccountId,
                    invoiceIds = allocations
                        .Select(a => a.PurchaseInvoiceId).ToArray()
                }), ct: ct);
            if (hasVarianceInvoice)
                await AuditService.AppendAsync(db, actor,
                    "supplier-payments.variance.approve", "SupplierPayment",
                    payment.Id.ToString(),
                    afterJson: AuditService.Json(new
                    {
                        paymentNumber = payment.PaymentNumber,
                        supplierId = payment.SupplierId
                    }),
                    reason: varianceReason, ct: ct);
            await tx.CommitAsync(ct);

            db.ChangeTracker.Clear();
            return new SupplierPaymentResult(PurchasingStatus.Created,
                await LoadPaymentAsync(db, payment.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.SupplierPayments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.IdempotencyKey == key, ct);
            if (replay is not null && replay.SupplierId == input.SupplierId)
                return new SupplierPaymentResult(PurchasingStatus.Replayed,
                    await LoadPaymentAsync(db, replay.Id, ct));
            throw;
        }
    }

    // برگشت پرداخت اشتباه با دلیل؛ سند حذف نمی‌شود و تخصیص‌ها و
    // بستانکاری اعمال‌شده از آن در محاسبه‌ی مانده و وضعیت فاکتورها کنار
    // می‌روند ولی در سابقه و صورت‌حساب می‌مانند.
    public static async Task<SupplierPaymentResult> ReversePaymentAsync(
        HasebDbContext db, int paymentId, string? reason,
        string? idempotencyKey,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            idempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reversalReason = PurchasingService.Trimmed(reason);
        if (reversalReason is null)
            return Bad("دلیل برگشت پرداخت الزامی است.");
        if (reversalReason.Length > 500)
            return Bad("دلیل برگشت پرداخت حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.SupplierPayments.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == paymentId, ct);
        if (existing is null)
            return NotFound("سند پرداخت پیدا نشد.");
        await LockSupplierAsync(db, existing.SupplierId, ct);
        if (existing.TreasuryAccountId is not null)
            await FinanceService.LockAccountAsync(
                db, existing.TreasuryAccountId.Value, ct);
        db.ChangeTracker.Clear();
        var payment = await db.SupplierPayments
            .SingleOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null)
            return NotFound("سند پرداخت پیدا نشد.");
        if (payment.IsReversed)
        {
            if (key is not null && payment.ReverseIdempotencyKey == key)
            {
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return new SupplierPaymentResult(PurchasingStatus.Replayed,
                    await LoadPaymentAsync(db, paymentId, ct));
            }
            return Conflict(
                $"پرداخت {payment.PaymentNumber} قبلاً برگشت خورده است و برگشت دوباره‌ی آن ممکن نیست.");
        }
        // پرداخت با چکِ پاس‌نشده مستقیم برگشت نمی‌خورد؛ برگشت چک همان
        // کار را با سابقه‌ی چک انجام می‌دهد. چک پاس‌شده با برگشت سند
        // اصلاح و وضعیتش «برگشت‌خورده» می‌شود.
        var linkedCheque = await db.Cheques
            .SingleOrDefaultAsync(c => c.SupplierPaymentId == payment.Id, ct);
        if (linkedCheque is not null
            && ChequeStatuses.IsOpen(linkedCheque.Status))
            return Conflict(
                $"این پرداخت با چک {linkedCheque.ChequeNumber} ثبت شده و چک هنوز پاس نشده است؛ برای برگرداندن بدهی تأمین‌کننده، برگشت چک را در بخش چک‌ها ثبت کنید.");
        if (linkedCheque is not null
            && linkedCheque.Status == ChequeStatuses.Cleared)
        {
            linkedCheque.Status = ChequeStatuses.Reversed;
            linkedCheque.UpdatedAt = DateTime.UtcNow;
        }
        payment.IsReversed = true;
        payment.ReversedAt = DateTime.UtcNow;
        payment.ReversedByUserId = actor?.UserId;
        payment.ReversalReason = reversalReason;
        payment.ReverseIdempotencyKey = key;
        await db.SaveChangesAsync(ct);
        // ردیف معکوس دفتر روی همان حساب؛ برگشت روی حساب غیرفعال هم ثبت
        // می‌شود. پرداخت پیش از خزانه‌داری حساب و ردیف دفتر ندارد.
        if (payment.TreasuryAccountId is not null)
        {
            var account = await db.TreasuryAccounts.SingleAsync(
                a => a.Id == payment.TreasuryAccountId.Value, ct);
            var originalEntryId = await db.FinancialEntries.AsNoTracking()
                .Where(e => e.SourceType
                        == FinancialEntrySourceTypes.SupplierPayment
                    && e.SourceId == payment.Id
                    && e.EntryType == FinancialEntryTypes.SupplierPayment)
                .Select(e => (int?)e.Id).FirstOrDefaultAsync(ct);
            // بدون ردیف اصلی (پرداخت پیش از خزانه‌داری یا چک پاس‌نشده)
            // ردیف معکوس هم ساخته نمی‌شود.
            if (originalEntryId is not null)
            {
            var (_, entryError) = await FinanceService.PostEntryAsync(
                db, account, FinancialEntryTypes.SupplierPaymentReversal,
                FinancialEntrySourceTypes.SupplierPayment, payment.Id,
                payment.PaymentNumber, payment.Amount, DateTime.UtcNow,
                $"برگشت پرداخت {payment.PaymentNumber}", ct,
                supplierId: payment.SupplierId,
                reversalOfEntryId: originalEntryId, actor: actor,
                allowNegativeOverride: true);
            if (entryError is not null)
                return Conflict(entryError);
            }
        }
        await AuditService.AppendAsync(db, actor,
            "supplier-payments.reverse", "SupplierPayment",
            payment.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                paymentNumber = payment.PaymentNumber,
                supplierId = payment.SupplierId,
                amount = payment.Amount
            }),
            reason: reversalReason, ct: ct);
        await tx.CommitAsync(ct);

        db.ChangeTracker.Clear();
        return new SupplierPaymentResult(PurchasingStatus.Ok,
            await LoadPaymentAsync(db, paymentId, ct));
    }

    // اعمال دستی بستانکاری مصرف‌نشده (پیش‌پرداخت/برگشت تأییدشده) روی یک
    // فاکتور باز؛ روی فاکتور دارای مغایرت تأیید و دلیل می‌خواهد.
    public static async Task<SupplierPaymentResult> ApplyCreditAsync(
        HasebDbContext db, int supplierId, int purchaseInvoiceId,
        decimal? amount, string? varianceApprovalReason,
        string? idempotencyKey,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            idempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (amount is <= 0)
            return Bad("مبلغ اعمال بستانکاری باید مثبت باشد.");
        var varianceReason =
            PurchasingService.Trimmed(varianceApprovalReason);
        if ((varianceReason?.Length ?? 0) > 500)
            return Bad("دلیل تأیید پرداخت مغایرت حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockSupplierAsync(db, supplierId, ct);
        db.ChangeTracker.Clear();
        if (key is not null && await db.SupplierCreditApplications
                .AnyAsync(a => a.IdempotencyKey == key, ct))
        {
            var replayInvoice = await PurchaseInvoiceService.LoadInvoiceAsync(
                db, purchaseInvoiceId, ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return new SupplierPaymentResult(PurchasingStatus.Replayed,
                Invoice: replayInvoice);
        }
        if (!await db.Suppliers.AnyAsync(s => s.Id == supplierId, ct))
            return NotFound("تأمین‌کننده پیدا نشد.");
        var invoice = await db.PurchaseInvoices.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == purchaseInvoiceId, ct);
        if (invoice is null)
            return NotFound("فاکتور خرید پیدا نشد.");
        if (invoice.SupplierId != supplierId)
            return Bad("فاکتور متعلق به این تأمین‌کننده نیست.");
        if (invoice.DocumentType != PurchaseInvoiceDocumentTypes.Invoice
            || invoice.Status == PurchaseInvoiceStatuses.Reversed)
            return Conflict(
                $"فاکتور {invoice.InvoiceNumber} برگشت خورده است و بستانکاری روی آن اعمال نمی‌شود.");
        var summary = (await SummarizeInvoicesAsync(
            db, new[] { invoice }, ct))[0];
        if (summary.AmountRemaining <= 0)
            return Conflict($"فاکتور {invoice.InvoiceNumber} تسویه شده است.");
        var unapplied = await UnappliedCreditAsync(db, supplierId, ct);
        if (unapplied <= 0)
            return Conflict(
                "بستانکاری مصرف‌نشده‌ای (پیش‌پرداخت یا برگشت تأییدشده) برای این تأمین‌کننده وجود ندارد.");
        var hasVariance =
            invoice.MatchStatus == PurchaseInvoiceMatchStatuses.Variance;
        if (hasVariance)
        {
            if (actor?.HasPermission("purchase-invoices.match.approve")
                != true)
                return Forbidden(
                    "اعمال بستانکاری روی فاکتور دارای مغایرت فقط با دسترسی «تأیید استثنای تطبیق» مدیر خرید/مالی و دلیل ممکن است.");
            if (varianceReason is null)
                return Bad("اعمال بستانکاری روی فاکتور دارای مغایرت دلیل تأیید می‌خواهد.");
        }
        var applyAmount = Math.Min(
            amount is null ? decimal.MaxValue
                : PurchasingService.Money(amount.Value),
            Math.Min(summary.AmountRemaining, unapplied));
        if (amount is not null
            && PurchasingService.Money(amount.Value) > applyAmount)
            return Bad(
                $"مبلغ اعمال بستانکاری نمی‌تواند از کمینه‌ی مانده‌ی فاکتور ({summary.AmountRemaining:0.##} تومان) و بستانکاری مصرف‌نشده ({unapplied:0.##} تومان) بیشتر باشد.");
        await AutoApplyCreditAsync(db, supplierId, invoice.Id, ct, actor,
            maxAmount: applyAmount, onlyInvoiceId: invoice.Id,
            allowVariance: hasVariance, idempotencyKey: key);
        await AuditService.AppendAsync(db, actor,
            "suppliers.credit.apply", "Supplier", supplierId.ToString(),
            afterJson: AuditService.Json(new
            {
                invoiceId = invoice.Id,
                invoiceNumber = invoice.InvoiceNumber,
                amount = applyAmount
            }),
            reason: hasVariance ? varianceReason : null, ct: ct);
        await tx.CommitAsync(ct);

        db.ChangeTracker.Clear();
        return new SupplierPaymentResult(PurchasingStatus.Ok,
            Invoice: await PurchaseInvoiceService.LoadInvoiceAsync(
                db, invoice.Id, ct));
    }

    // ---- صورت‌حساب تأمین‌کننده ----

    // صورت‌حساب از اسناد اصلی ساخته می‌شود و مانده‌ی جاری هر ردیف از
    // جمع علامت‌دار همان اسناد می‌آید؛ برگشت در انتظار تأیید و ردشده
    // برای شفافیت دیده می‌شوند ولی اثر مالی ندارند.
    public static async Task<SupplierStatement?> StatementAsync(
        HasebDbContext db, int supplierId, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == supplierId, ct);
        if (supplier is null)
            return null;
        var summary = await ComputePayableAsync(db, supplierId, ct);
        var entries = new List<SupplierStatementEntry>();

        var invoices = await db.PurchaseInvoices.AsNoTracking()
            .Where(i => i.SupplierId == supplierId).ToListAsync(ct);
        foreach (var invoice in invoices)
        {
            var isCreditNote = invoice.DocumentType
                == PurchaseInvoiceDocumentTypes.CreditNote;
            entries.Add(new SupplierStatementEntry(
                invoice.CreatedAt,
                isCreditNote ? "CreditNote" : "Invoice",
                isCreditNote ? "سند برگشتی فاکتور" : "فاکتور خرید",
                invoice.InvoiceNumber,
                isCreditNote
                    ? $"برگشت فاکتور نزد تأمین‌کننده {invoice.SupplierInvoiceNumber}؛ {invoice.ReversalReason}"
                    : $"فاکتور نزد تأمین‌کننده {invoice.SupplierInvoiceNumber}؛ سررسید {invoice.DueDate:yyyy-MM-dd}؛ تطبیق: {PurchaseInvoiceMatchStatuses.Label(invoice.MatchStatus)}",
                isCreditNote ? 0m : invoice.GrandTotal,
                isCreditNote ? invoice.GrandTotal : 0m,
                0m, PurchaseInvoiceId: invoice.Id));
        }

        var payments = await db.SupplierPayments.AsNoTracking()
            .Include(p => p.Allocations)
            .Where(p => p.SupplierId == supplierId).ToListAsync(ct);
        foreach (var payment in payments)
        {
            var allocated = payment.Allocations.Sum(a => a.Amount);
            entries.Add(new SupplierStatementEntry(
                payment.PaymentDate, "Payment", "پرداخت به تأمین‌کننده",
                payment.PaymentNumber,
                PaymentMethods.Label(payment.Method)
                    + (payment.Reference is null
                        ? "" : $"؛ مرجع {payment.Reference}")
                    + (allocated < payment.Amount
                        ? $"؛ پیش‌پرداخت تخصیص‌نیافته {payment.Amount - allocated:0.##} تومان"
                        : ""),
                0m, payment.Amount, 0m,
                SupplierPaymentId: payment.Id));
            if (payment.IsReversed)
                entries.Add(new SupplierStatementEntry(
                    payment.ReversedAt ?? payment.PaymentDate,
                    "PaymentReversal", "برگشت پرداخت",
                    payment.PaymentNumber, payment.ReversalReason,
                    payment.Amount, 0m, 0m,
                    SupplierPaymentId: payment.Id));
        }

        var returns = await db.PurchaseReturns.AsNoTracking()
            .Where(r => r.SupplierId == supplierId).ToListAsync(ct);
        foreach (var purchaseReturn in returns)
        {
            var approved =
                purchaseReturn.Status == PurchaseReturnStatuses.Approved;
            entries.Add(new SupplierStatementEntry(
                approved
                    ? purchaseReturn.DecidedAt ?? purchaseReturn.CreatedAt
                    : purchaseReturn.CreatedAt,
                "PurchaseReturn",
                approved ? "بستانکاری برگشت کالا" : "برگشت کالا",
                purchaseReturn.ReturnNumber,
                $"{PurchaseReturnStatuses.Label(purchaseReturn.Status)}؛ {purchaseReturn.Reason}"
                    + (approved
                        ? ""
                        : $"؛ بستانکاری احتمالی {purchaseReturn.TotalCreditAmount:0.##} تومان هنوز روی مانده ننشسته است"),
                0m, approved ? purchaseReturn.CreditAmount : 0m, 0m,
                PurchaseReturnId: purchaseReturn.Id));
        }

        var ordered = entries
            .OrderBy(e => e.Date)
            .ThenBy(e => e.Type switch
            {
                "Invoice" => 0,
                "CreditNote" => 1,
                "PurchaseReturn" => 2,
                "Payment" => 3,
                _ => 4
            })
            .ThenBy(e => e.DocumentNumber)
            .ToList();
        var running = 0m;
        for (var i = 0; i < ordered.Count; i++)
        {
            running += ordered[i].Debit - ordered[i].Credit;
            ordered[i] = ordered[i] with { RunningBalance = running };
        }
        return new SupplierStatement(
            supplier.Id, supplier.Code, supplier.Name, ordered, summary!);
    }
}
