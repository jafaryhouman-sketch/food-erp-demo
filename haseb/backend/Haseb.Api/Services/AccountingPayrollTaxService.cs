using System.Text.Json;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// اصلاح ممیزی B (حسابداری/حقوق/مودیان):
// - سند خودکار هرگز مبلغ یا منبع را از کاربر نمی‌گیرد؛ فقط شناسه‌ی سند
//   واقعی دیتابیس (فاکتور فروش/خرید، دریافت مشتری، پرداخت تأمین‌کننده،
//   فروش صندوق، سند خزانه) داده می‌شود و مبلغ، مالیات، تاریخ و شرح از
//   همان سند خوانده می‌شود.
// - ضدتکرار سند هم در سرویس و هم با ایندکس یکتای دیتابیس
//   (IdempotencyKey و زوج SourceType+SourceId) اجبار می‌شود؛ مسابقه‌ی
//   دو درخواست هم‌زمان به سند موجود برمی‌گردد، نه سند دوم.
// - چون قلاب داخل ساخت فاکتور/دریافت در فایل‌های فازهای دیگر است،
//   آشتی (reconciliation) اسناد جاافتاده/ناهم‌خوان را نشان می‌دهد و
//   ثبت دسته‌ای اسناد جاافتاده همان خلأ را می‌بندد.
// - حقوق: حضور فقط داخل بازه‌ی دوره، نرخ‌ها از تنظیمات و عکس‌برداری‌شده
//   روی اجرا، یک اجرا برای هر دوره، کسورات در حساب‌های بدهی جدا و
//   تفکیک سازنده/تأییدکننده/پرداخت‌کننده.
// - صورتحساب مودیان فقط از فاکتور فروش واقعی و مشتری همان فاکتور.

public sealed record JournalLineRequest(
    int ChartAccountId, decimal Debit, decimal Credit, string? Description);

public sealed record ServiceResult<T>(T? Value, string? Error, int Status)
{
    public static ServiceResult<T> Ok(T value) => new(value, null, 200);
    public static ServiceResult<T> Fail(string error, int status = 400) =>
        new(default, error, status);
}

// نرخ‌های حقوق از تنظیمات (بخش Payroll)؛ پیش‌فرض‌ها همان نرخ‌های قبلی
// کد هستند تا رفتار بدون تنظیمات عوض نشود، ولی دیگر داخل کد قفل نیستند.
public sealed record PayrollConfig(
    decimal InsuranceRatePercent = 7m,
    decimal EmployerInsuranceRatePercent = 23m,
    decimal TaxExemptThreshold = 20000000m,
    decimal TaxRatePercent = 10m,
    decimal OvertimeMultiplier = 1.4m,
    decimal StandardMonthlyHours = 176m,
    decimal WorkingDaysPerMonth = 30m,
    bool DeductAbsentDays = false,
    bool RequireSeparationOfDuties = true)
{
    public static PayrollConfig From(IConfiguration? config) => config is null
        ? new PayrollConfig()
        : new PayrollConfig(
            config.GetValue("Payroll:InsuranceRatePercent", 7m),
            config.GetValue("Payroll:EmployerInsuranceRatePercent", 23m),
            config.GetValue("Payroll:TaxExemptThreshold", 20000000m),
            config.GetValue("Payroll:TaxRatePercent", 10m),
            config.GetValue("Payroll:OvertimeMultiplier", 1.4m),
            config.GetValue("Payroll:StandardMonthlyHours", 176m),
            config.GetValue("Payroll:WorkingDaysPerMonth", 30m),
            config.GetValue("Payroll:DeductAbsentDays", false),
            config.GetValue("Payroll:RequireSeparationOfDuties", true));
}

public sealed record EmployeeDeductionRequest(int EmployeeId, decimal Amount);

public sealed record JournalReconciliationItem(
    string SourceType, int SourceId, string DocumentNumber,
    decimal ExpectedAmount, decimal? JournalAmount, int? JournalEntryId);

public sealed record JournalReconciliationReport(
    int PostedCount, int MissingCount, int MismatchedCount,
    IReadOnlyList<JournalReconciliationItem> Missing,
    IReadOnlyList<JournalReconciliationItem> Mismatched);

public static class AccountingPayrollTaxService
{
    // کدینگ پیش‌فرض؛ کسورات حقوق حساب بدهی جدا دارند تا بیمه، مالیات و
    // سایر کسورات با حقوق پرداختنی قاطی نشوند.
    private static readonly (string Code, string Name, string Type)[] Defaults =
    [
        ("1000", "نقد و بانک", "Asset"),
        ("1100", "حساب‌های دریافتنی", "Asset"),
        ("1200", "موجودی کالا", "Asset"),
        ("1300", "مالیات بر ارزش افزوده دریافتنی", "Asset"),
        ("2000", "حساب‌های پرداختنی", "Liability"),
        ("2100", "مالیات پرداختنی", "Liability"),
        ("2200", "حقوق پرداختنی", "Liability"),
        ("2210", "بیمه پرداختنی", "Liability"),
        ("2220", "مالیات حقوق پرداختنی", "Liability"),
        ("2230", "سایر کسورات پرداختنی", "Liability"),
        ("3000", "سرمایه", "Equity"),
        ("4000", "فروش", "Revenue"),
        ("4900", "سایر درآمدها", "Revenue"),
        ("5000", "بهای تمام‌شده و هزینه‌ها", "Expense"),
        ("5100", "هزینه حقوق", "Expense"),
    ];

    public static async Task EnsureAccountsAsync(
        HasebDbContext db, CancellationToken ct = default)
    {
        var existing = await db.ChartAccounts
            .Select(a => a.Code).ToListAsync(ct);
        foreach (var d in Defaults)
            if (!existing.Contains(d.Code))
                db.ChartAccounts.Add(new ChartAccount
                {
                    Code = d.Code, Name = d.Name, Type = d.Type
                });
        if (db.ChangeTracker.HasChanges())
        {
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // مسابقه‌ی دو درخواست اول: کد حساب یکتاست؛ برنده ساخته است.
                foreach (var entry in db.ChangeTracker.Entries<ChartAccount>()
                             .Where(e => e.State == EntityState.Added).ToList())
                    entry.State = EntityState.Detached;
            }
        }
    }

    private static async Task<ChartAccount> AccountAsync(
        HasebDbContext db, string code, CancellationToken ct)
    {
        await EnsureAccountsAsync(db, ct);
        return await db.ChartAccounts.FirstAsync(a => a.Code == code, ct);
    }

    private static async Task<JournalLineRequest> LineAsync(
        HasebDbContext db, string code, decimal debit, decimal credit,
        string? description, CancellationToken ct) =>
        new((await AccountAsync(db, code, ct)).Id, debit, credit, description);

    // ---------- سند حسابداری ----------

    public static async Task<ServiceResult<JournalEntry>> PostJournalAsync(
        HasebDbContext db, DateOnly date, string description,
        string sourceType, string? sourceId, string? idempotencyKey,
        IReadOnlyList<JournalLineRequest> lines, ActorContext actor,
        CancellationToken ct = default)
    {
        var existing = await FindExistingAsync(
            db, sourceType, sourceId, idempotencyKey, ct);
        if (existing is not null)
            return ServiceResult<JournalEntry>.Ok(existing);

        if (lines.Count < 2 || lines.Any(l => l.Debit < 0 || l.Credit < 0
                || (l.Debit > 0 && l.Credit > 0)
                || (l.Debit == 0 && l.Credit == 0)))
            return ServiceResult<JournalEntry>.Fail(
                "هر ردیف سند باید فقط بدهکار یا فقط بستانکار و مثبت باشد.");
        var debit = lines.Sum(l => l.Debit);
        var credit = lines.Sum(l => l.Credit);
        if (debit != credit || debit <= 0)
            return ServiceResult<JournalEntry>.Fail(
                "سند تراز نیست؛ جمع بدهکار و بستانکار باید برابر و مثبت باشد.");
        if (await db.AccountingPeriods.AnyAsync(
                p => p.IsLocked && date >= p.From && date <= p.To, ct))
            return ServiceResult<JournalEntry>.Fail(
                "دوره مالی قفل است و سند در آن ثبت نمی‌شود.", 409);
        var ids = lines.Select(l => l.ChartAccountId).Distinct().ToList();
        if (await db.ChartAccounts.CountAsync(
                a => ids.Contains(a.Id) && a.IsActive, ct) != ids.Count)
            return ServiceResult<JournalEntry>.Fail(
                "حساب نامعتبر یا غیرفعال است.");

        var entry = new JournalEntry
        {
            Date = date,
            Description = description,
            SourceType = sourceType,
            SourceId = sourceId,
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
                ? null : idempotencyKey.Trim(),
            CreatedByUserId = actor.UserId,
            Lines = lines.Select(l => new JournalLine
            {
                ChartAccountId = l.ChartAccountId,
                Debit = l.Debit,
                Credit = l.Credit,
                Description = l.Description
            }).ToList()
        };
        db.JournalEntries.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
            entry.Number = $"JE-{entry.Id:000000}";
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // ایندکس یکتای دیتابیس مسابقه را گرفته است؛ سند برنده برگردد.
            db.Entry(entry).State = EntityState.Detached;
            foreach (var line in entry.Lines)
                db.Entry(line).State = EntityState.Detached;
            var winner = await FindExistingAsync(
                db, sourceType, sourceId, idempotencyKey, ct);
            if (winner is not null)
                return ServiceResult<JournalEntry>.Ok(winner);
            return ServiceResult<JournalEntry>.Fail(
                "ثبت سند با سند دیگری تداخل دارد؛ دوباره تلاش کنید.", 409);
        }
        return ServiceResult<JournalEntry>.Ok(entry);
    }

    private static async Task<JournalEntry?> FindExistingAsync(
        HasebDbContext db, string sourceType, string? sourceId,
        string? idempotencyKey, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var byKey = await db.JournalEntries.Include(e => e.Lines)
                .FirstOrDefaultAsync(
                    e => e.IdempotencyKey == idempotencyKey.Trim(), ct);
            if (byKey is not null) return byKey;
        }
        if (!string.IsNullOrWhiteSpace(sourceId))
            return await db.JournalEntries.Include(e => e.Lines)
                .FirstOrDefaultAsync(
                    e => e.SourceType == sourceType && e.SourceId == sourceId,
                    ct);
        return null;
    }

    // ---------- سند خودکار فقط از سند واقعی ----------

    // مبلغ مورد انتظار سند برای آشتی؛ null یعنی سند قابل سندزدن نیست
    // (برگشت‌خورده، انتقال داخلی خزانه و مانند آن).
    private sealed record SourceDocument(
        DateOnly Date, string Description, decimal ExpectedAmount,
        List<JournalLineRequest> Lines);

    private static async Task<(SourceDocument? Doc, string? Error)>
        LoadSourceAsync(HasebDbContext db, string sourceType, int sourceId,
            CancellationToken ct)
    {
        switch (sourceType)
        {
            case "SalesInvoice":
            {
                var inv = await db.SalesInvoices.AsNoTracking()
                    .Include(i => i.Customer)
                    .FirstOrDefaultAsync(i => i.Id == sourceId, ct);
                if (inv is null) return (null, "فاکتور فروش پیدا نشد.");
                if (inv.GrandTotal <= 0)
                    return (null, "مبلغ فاکتور فروش مثبت نیست و سند نمی‌خورد.");
                var net = inv.GrandTotal - inv.TaxTotal;
                var lines = new List<JournalLineRequest>
                {
                    await LineAsync(db, "1100", inv.GrandTotal, 0, null, ct),
                    await LineAsync(db, "4000", 0, net, null, ct),
                };
                if (inv.TaxTotal > 0)
                    lines.Add(await LineAsync(
                        db, "2100", 0, inv.TaxTotal, null, ct));
                return (new SourceDocument(
                    DateOnly.FromDateTime(inv.IssuedAt),
                    $"فاکتور فروش {inv.InvoiceNumber} — {inv.Customer?.Name}",
                    inv.GrandTotal, lines), null);
            }
            case "PurchaseInvoice":
            {
                var inv = await db.PurchaseInvoices.AsNoTracking()
                    .Include(i => i.Supplier)
                    .FirstOrDefaultAsync(i => i.Id == sourceId, ct);
                if (inv is null) return (null, "فاکتور خرید پیدا نشد.");
                if (inv.Status == PurchaseInvoiceStatuses.Reversed)
                    return (null,
                        "فاکتور خرید برگشت خورده است؛ سند برگشتی آن را ثبت کنید.");
                if (inv.GrandTotal <= 0)
                    return (null, "مبلغ فاکتور خرید مثبت نیست و سند نمی‌خورد.");
                var net = inv.GrandTotal - inv.TaxTotal;
                var creditNote =
                    inv.DocumentType == PurchaseInvoiceDocumentTypes.CreditNote;
                // فاکتور: بدهکار موجودی+مالیات دریافتنی، بستانکار پرداختنی.
                // سند برگشتی دقیقاً معکوس آن است.
                var lines = new List<JournalLineRequest>
                {
                    await LineAsync(db, "1200",
                        creditNote ? 0 : net, creditNote ? net : 0, null, ct),
                    await LineAsync(db, "2000",
                        creditNote ? inv.GrandTotal : 0,
                        creditNote ? 0 : inv.GrandTotal, null, ct),
                };
                if (inv.TaxTotal > 0)
                    lines.Add(await LineAsync(db, "1300",
                        creditNote ? 0 : inv.TaxTotal,
                        creditNote ? inv.TaxTotal : 0, null, ct));
                return (new SourceDocument(inv.IssueDate,
                    $"{(creditNote ? "سند برگشتی خرید" : "فاکتور خرید")} " +
                    $"{inv.InvoiceNumber} — {inv.Supplier?.Name}",
                    inv.GrandTotal, lines), null);
            }
            case "CustomerReceipt":
            {
                var pay = await db.CustomerPayments.AsNoTracking()
                    .Include(p => p.Customer)
                    .FirstOrDefaultAsync(p => p.Id == sourceId, ct);
                if (pay is null) return (null, "دریافت مشتری پیدا نشد.");
                if (pay.IsReversed)
                    return (null, "دریافت مشتری برگشت خورده و سند نمی‌خورد.");
                if (pay.Amount <= 0)
                    return (null, "مبلغ دریافت مثبت نیست.");
                return (new SourceDocument(
                    DateOnly.FromDateTime(pay.PaymentDate),
                    $"دریافت از مشتری {pay.PaymentNumber} — {pay.Customer?.Name}",
                    pay.Amount,
                    [
                        await LineAsync(db, "1000", pay.Amount, 0, null, ct),
                        await LineAsync(db, "1100", 0, pay.Amount, null, ct),
                    ]), null);
            }
            case "SupplierPayment":
            {
                var pay = await db.SupplierPayments.AsNoTracking()
                    .Include(p => p.Supplier)
                    .FirstOrDefaultAsync(p => p.Id == sourceId, ct);
                if (pay is null) return (null, "پرداخت تأمین‌کننده پیدا نشد.");
                if (pay.IsReversed)
                    return (null,
                        "پرداخت تأمین‌کننده برگشت خورده و سند نمی‌خورد.");
                if (pay.Amount <= 0)
                    return (null, "مبلغ پرداخت مثبت نیست.");
                return (new SourceDocument(
                    DateOnly.FromDateTime(pay.PaymentDate),
                    $"پرداخت به تأمین‌کننده {pay.PaymentNumber} — {pay.Supplier?.Name}",
                    pay.Amount,
                    [
                        await LineAsync(db, "2000", pay.Amount, 0, null, ct),
                        await LineAsync(db, "1000", 0, pay.Amount, null, ct),
                    ]), null);
            }
            case "PosSale":
            {
                var sale = await db.PosSales.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == sourceId, ct);
                if (sale is null) return (null, "فروش صندوق پیدا نشد.");
                if (sale.Total <= 0)
                    return (null, "مبلغ فروش صندوق مثبت نیست.");
                var isReturn = sale.Kind == "Return";
                var net = sale.Total - sale.TaxAmount;
                var lines = new List<JournalLineRequest>
                {
                    await LineAsync(db, "1000",
                        isReturn ? 0 : sale.Total,
                        isReturn ? sale.Total : 0, null, ct),
                    await LineAsync(db, "4000",
                        isReturn ? net : 0, isReturn ? 0 : net, null, ct),
                };
                if (sale.TaxAmount > 0)
                    lines.Add(await LineAsync(db, "2100",
                        isReturn ? sale.TaxAmount : 0,
                        isReturn ? 0 : sale.TaxAmount, null, ct));
                return (new SourceDocument(
                    DateOnly.FromDateTime(sale.CreatedAt),
                    $"{(isReturn ? "برگشت فروش صندوق" : "فروش صندوق")} {sale.Number}",
                    sale.Total, lines), null);
            }
            case "FinancialDocument":
            {
                var doc = await db.FinancialDocuments.AsNoTracking()
                    .Include(d => d.FinanceCategory)
                    .FirstOrDefaultAsync(d => d.Id == sourceId, ct);
                if (doc is null) return (null, "سند خزانه پیدا نشد.");
                if (doc.Status == FinancialDocumentStatuses.Reversed)
                    return (null,
                        "سند خزانه برگشت خورده است؛ سند برگشتی آن را ثبت کنید.");
                if (doc.Type == FinancialDocumentTypes.Transfer)
                    return (null,
                        "انتقال بین حساب‌های نقد و بانک سند حسابداری جدا نمی‌خواهد.");
                var amount = Math.Abs(doc.Amount);
                if (amount <= 0) return (null, "مبلغ سند خزانه صفر است.");
                // سند برگشتی خزانه معکوس سند اصلی‌اش سند می‌خورد.
                var reversed = doc.Type == FinancialDocumentTypes.Reversal;
                var effectiveType = doc.Type;
                if (reversed && doc.ReversesDocumentId is int originalId)
                {
                    var original = await db.FinancialDocuments.AsNoTracking()
                        .FirstOrDefaultAsync(d => d.Id == originalId, ct);
                    if (original is null)
                        return (null, "سند اصلی برگشتی خزانه پیدا نشد.");
                    effectiveType = original.Type;
                }
                (string DebitCode, string CreditCode) pair = effectiveType switch
                {
                    FinancialDocumentTypes.Expense => ("5000", "1000"),
                    FinancialDocumentTypes.Income => ("1000", "4900"),
                    // افتتاحیه مثبت: نقد بدهکار، سرمایه بستانکار؛ منفی برعکس.
                    FinancialDocumentTypes.Opening when doc.Amount >= 0 =>
                        ("1000", "3000"),
                    FinancialDocumentTypes.Opening => ("3000", "1000"),
                    _ => ("", "")
                };
                if (pair.DebitCode == "")
                    return (null, "نوع سند خزانه برای سند خودکار پشتیبانی نمی‌شود.");
                if (reversed)
                    pair = (pair.CreditCode, pair.DebitCode);
                return (new SourceDocument(
                    DateOnly.FromDateTime(doc.DocumentDate),
                    $"سند خزانه {doc.DocumentNumber}" +
                    (doc.FinanceCategory is null
                        ? "" : $" — {doc.FinanceCategory.Name}"),
                    amount,
                    [
                        await LineAsync(db, pair.DebitCode, amount, 0, null, ct),
                        await LineAsync(db, pair.CreditCode, 0, amount, null, ct),
                    ]), null);
            }
            default:
                return (null,
                    "نوع سند خودکار نامعتبر است؛ فقط فاکتور فروش/خرید، " +
                    "دریافت مشتری، پرداخت تأمین‌کننده، فروش صندوق و سند خزانه.");
        }
    }

    public static async Task<ServiceResult<JournalEntry>> AutoPostAsync(
        HasebDbContext db, string sourceType, int sourceId,
        ActorContext actor, CancellationToken ct = default)
    {
        var (doc, error) = await LoadSourceAsync(db, sourceType, sourceId, ct);
        if (doc is null)
            return ServiceResult<JournalEntry>.Fail(error!, 422);
        return await PostJournalAsync(db, doc.Date, doc.Description,
            sourceType, sourceId.ToString(),
            $"auto-{sourceType}-{sourceId}", doc.Lines, actor, ct);
    }

    // ---------- آشتی اسناد واقعی با دفتر روزنامه ----------

    private static async Task<List<(string Type, int Id, string Number,
        decimal Amount)>> EligibleDocumentsAsync(
        HasebDbContext db, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        bool InRange(DateOnly d) =>
            (from is null || d >= from) && (to is null || d <= to);
        var docs = new List<(string, int, string, decimal)>();

        docs.AddRange((await db.SalesInvoices.AsNoTracking()
                .Where(i => i.GrandTotal > 0)
                .Select(i => new { i.Id, i.InvoiceNumber, i.GrandTotal, i.IssuedAt })
                .ToListAsync(ct))
            .Where(i => InRange(DateOnly.FromDateTime(i.IssuedAt)))
            .Select(i => ("SalesInvoice", i.Id, i.InvoiceNumber, i.GrandTotal)));
        docs.AddRange((await db.PurchaseInvoices.AsNoTracking()
                .Where(i => i.GrandTotal > 0
                    && i.Status != PurchaseInvoiceStatuses.Reversed)
                .Select(i => new { i.Id, i.InvoiceNumber, i.GrandTotal, i.IssueDate })
                .ToListAsync(ct))
            .Where(i => InRange(i.IssueDate))
            .Select(i => ("PurchaseInvoice", i.Id, i.InvoiceNumber, i.GrandTotal)));
        docs.AddRange((await db.CustomerPayments.AsNoTracking()
                .Where(p => !p.IsReversed && p.Amount > 0)
                .Select(p => new { p.Id, p.PaymentNumber, p.Amount, p.PaymentDate })
                .ToListAsync(ct))
            .Where(p => InRange(DateOnly.FromDateTime(p.PaymentDate)))
            .Select(p => ("CustomerReceipt", p.Id, p.PaymentNumber, p.Amount)));
        docs.AddRange((await db.SupplierPayments.AsNoTracking()
                .Where(p => !p.IsReversed && p.Amount > 0)
                .Select(p => new { p.Id, p.PaymentNumber, p.Amount, p.PaymentDate })
                .ToListAsync(ct))
            .Where(p => InRange(DateOnly.FromDateTime(p.PaymentDate)))
            .Select(p => ("SupplierPayment", p.Id, p.PaymentNumber, p.Amount)));
        docs.AddRange((await db.PosSales.AsNoTracking()
                .Where(s => s.Total > 0)
                .Select(s => new { s.Id, s.Number, s.Total, s.CreatedAt })
                .ToListAsync(ct))
            .Where(s => InRange(DateOnly.FromDateTime(s.CreatedAt)))
            .Select(s => ("PosSale", s.Id, s.Number, s.Total)));
        docs.AddRange((await db.FinancialDocuments.AsNoTracking()
                .Where(d => d.Status != FinancialDocumentStatuses.Reversed
                    && d.Type != FinancialDocumentTypes.Transfer
                    && d.Amount != 0)
                .Select(d => new { d.Id, d.DocumentNumber, d.Amount, d.DocumentDate })
                .ToListAsync(ct))
            .Where(d => InRange(DateOnly.FromDateTime(d.DocumentDate)))
            .Select(d => ("FinancialDocument", d.Id, d.DocumentNumber,
                Math.Abs(d.Amount))));
        return docs;
    }

    public static async Task<JournalReconciliationReport> ReconcileAsync(
        HasebDbContext db, DateOnly? from = null, DateOnly? to = null,
        CancellationToken ct = default)
    {
        var docs = await EligibleDocumentsAsync(db, from, to, ct);
        var journals = await db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceId != null)
            .Select(e => new
            {
                e.Id, e.SourceType, e.SourceId,
                Total = e.Lines.Sum(l => l.Debit)
            })
            .ToListAsync(ct);
        var bySource = journals
            .GroupBy(j => (j.SourceType, j.SourceId!))
            .ToDictionary(g => g.Key, g => g.First());

        var missing = new List<JournalReconciliationItem>();
        var mismatched = new List<JournalReconciliationItem>();
        var posted = 0;
        foreach (var (type, id, number, amount) in docs)
        {
            if (!bySource.TryGetValue((type, id.ToString()), out var journal))
                missing.Add(new JournalReconciliationItem(
                    type, id, number, amount, null, null));
            else if (journal.Total != amount)
                mismatched.Add(new JournalReconciliationItem(
                    type, id, number, amount, journal.Total, journal.Id));
            else
                posted++;
        }
        return new JournalReconciliationReport(posted, missing.Count,
            mismatched.Count, missing.Take(200).ToList(),
            mismatched.Take(200).ToList());
    }

    // ثبت دسته‌ای اسناد جاافتاده؛ هر سند جدا تلاش می‌شود تا قفل دوره یا
    // خطای یک سند بقیه را متوقف نکند.
    public static async Task<(int Posted, IReadOnlyList<string> Errors)>
        PostMissingAsync(HasebDbContext db, ActorContext actor,
            DateOnly? from = null, DateOnly? to = null,
            CancellationToken ct = default)
    {
        var report = await ReconcileAsync(db, from, to, ct);
        var posted = 0;
        var errors = new List<string>();
        foreach (var item in report.Missing)
        {
            var result = await AutoPostAsync(
                db, item.SourceType, item.SourceId, actor, ct);
            if (result.Value is not null) posted++;
            else errors.Add(
                $"{item.SourceType} {item.DocumentNumber}: {result.Error}");
        }
        return (posted, errors);
    }

    // ---------- حقوق و دستمزد ----------

    public static async Task<ServiceResult<Attendance>> UpsertAttendanceAsync(
        HasebDbContext db, int employeeId, DateOnly date, bool present,
        decimal hours, decimal overtimeHours, CancellationToken ct = default)
    {
        if (!await db.Employees.AnyAsync(e => e.Id == employeeId, ct))
            return ServiceResult<Attendance>.Fail("کارکن پیدا نشد.", 404);
        if (hours < 0 || overtimeHours < 0)
            return ServiceResult<Attendance>.Fail(
                "ساعت کار و اضافه‌کاری منفی نمی‌شود.");
        var row = await db.Attendances.FirstOrDefaultAsync(
            a => a.EmployeeId == employeeId && a.Date == date, ct);
        if (row is null)
        {
            row = new Attendance { EmployeeId = employeeId, Date = date };
            db.Attendances.Add(row);
        }
        row.Present = present;
        row.Hours = present ? hours : 0;
        row.OvertimeHours = present ? overtimeHours : 0;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return ServiceResult<Attendance>.Fail(
                "حضور این روز هم‌زمان ثبت شده است؛ دوباره تلاش کنید.", 409);
        }
        return ServiceResult<Attendance>.Ok(row);
    }

    public static async Task<ServiceResult<PayrollRun>> CreatePayrollRunAsync(
        HasebDbContext db, string periodName, DateOnly periodFrom,
        DateOnly periodTo, decimal? otherDeductions,
        IReadOnlyList<EmployeeDeductionRequest>? deductions,
        PayrollConfig config, ActorContext actor,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(periodName))
            return ServiceResult<PayrollRun>.Fail("نام دوره حقوق لازم است.");
        if (periodTo < periodFrom)
            return ServiceResult<PayrollRun>.Fail(
                "پایان دوره حقوق قبل از شروع آن است.");
        if (config.StandardMonthlyHours <= 0 || config.WorkingDaysPerMonth <= 0)
            return ServiceResult<PayrollRun>.Fail(
                "تنظیمات ساعات ماهانه یا روزهای کاری حقوق نامعتبر است.", 500);
        // یک اجرا برای هر دوره: هم نام دوره و هم هم‌پوشانی بازه چک می‌شود
        // (یکتایی نام و بازه در دیتابیس هم هست).
        var clash = await db.PayrollRuns.AnyAsync(r =>
            r.PeriodName == periodName.Trim()
            || (r.PeriodFrom != default
                && r.PeriodFrom <= periodTo && r.PeriodTo >= periodFrom), ct);
        if (clash)
            return ServiceResult<PayrollRun>.Fail(
                "برای این دوره حقوق قبلاً اجرا ساخته شده است؛ " +
                "اجرای دوم برای یک دوره مجاز نیست.", 409);

        var employees = await db.Employees.AsNoTracking()
            .Where(e => e.IsActive).OrderBy(e => e.Code).ToListAsync(ct);
        if (employees.Count == 0)
            return ServiceResult<PayrollRun>.Fail(
                "کارکن فعالی برای محاسبه حقوق نیست.", 422);
        // حضور فقط داخل بازه‌ی همین دوره خوانده می‌شود؛ اضافه‌کاری
        // دوره‌های قبل دیگر دوباره پرداخت نمی‌شود.
        var attendance = await db.Attendances.AsNoTracking()
            .Where(a => a.Date >= periodFrom && a.Date <= periodTo)
            .ToListAsync(ct);
        var deductionByEmployee = (deductions ?? [])
            .GroupBy(d => d.EmployeeId)
            .ToDictionary(g => g.Key, g => g.Sum(d => d.Amount));

        var run = new PayrollRun
        {
            PeriodName = periodName.Trim(),
            PeriodFrom = periodFrom,
            PeriodTo = periodTo,
            CreatedByUserId = actor.UserId,
            InsuranceRatePercent = config.InsuranceRatePercent,
            EmployerInsuranceRatePercent = config.EmployerInsuranceRatePercent,
            TaxExemptThreshold = config.TaxExemptThreshold,
            TaxRatePercent = config.TaxRatePercent,
            OvertimeMultiplier = config.OvertimeMultiplier,
            StandardMonthlyHours = config.StandardMonthlyHours,
        };
        foreach (var employee in employees)
        {
            var rows = attendance.Where(a => a.EmployeeId == employee.Id).ToList();
            var overtimeHours = rows.Where(a => a.Present)
                .Sum(a => a.OvertimeHours);
            var absentDays = rows.Count(a => !a.Present);
            var overtime = Math.Round(employee.BaseSalary
                / config.StandardMonthlyHours
                * config.OvertimeMultiplier * overtimeHours);
            var absentDeduction = config.DeductAbsentDays
                ? Math.Round(employee.BaseSalary
                    / config.WorkingDaysPerMonth * absentDays)
                : 0;
            var gross = employee.BaseSalary + overtime - absentDeduction;
            if (gross < 0) gross = 0;
            var insurance = Math.Round(
                gross * config.InsuranceRatePercent / 100m);
            var employerInsurance = Math.Round(
                gross * config.EmployerInsuranceRatePercent / 100m);
            var tax = gross > config.TaxExemptThreshold
                ? Math.Round((gross - config.TaxExemptThreshold)
                    * config.TaxRatePercent / 100m)
                : 0;
            var other = deductionByEmployee.TryGetValue(
                employee.Id, out var amount)
                ? amount : otherDeductions ?? 0;
            if (other < 0)
                return ServiceResult<PayrollRun>.Fail(
                    "سایر کسورات منفی نمی‌شود.");
            var net = gross - insurance - tax - other;
            if (net < 0)
                return ServiceResult<PayrollRun>.Fail(
                    $"کسورات {employee.FullName} از حقوق ناخالص بیشتر است.", 422);
            run.Payslips.Add(new Payslip
            {
                EmployeeId = employee.Id,
                Gross = gross,
                Insurance = insurance,
                EmployerInsurance = employerInsurance,
                Tax = tax,
                OtherDeductions = other,
                Net = net,
                ComponentsJson = JsonSerializer.Serialize(new
                {
                    baseSalary = employee.BaseSalary,
                    overtimeHours,
                    overtime,
                    absentDays,
                    absentDeduction,
                    periodFrom,
                    periodTo
                })
            });
        }
        run.TotalGross = run.Payslips.Sum(p => p.Gross);
        run.TotalEmployerInsurance = run.Payslips.Sum(p => p.EmployerInsurance);
        run.TotalDeductions = run.Payslips.Sum(
            p => p.Insurance + p.Tax + p.OtherDeductions);
        run.TotalNet = run.Payslips.Sum(p => p.Net);
        db.PayrollRuns.Add(run);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return ServiceResult<PayrollRun>.Fail(
                "برای این دوره حقوق هم‌زمان اجرا ساخته شده است.", 409);
        }
        return ServiceResult<PayrollRun>.Ok(run);
    }

    public static async Task<ServiceResult<PayrollRun>> ApprovePayrollAsync(
        HasebDbContext db, int runId, PayrollConfig config,
        ActorContext actor, CancellationToken ct = default)
    {
        var run = await db.PayrollRuns.Include(r => r.Payslips)
            .FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
            return ServiceResult<PayrollRun>.Fail("اجرای حقوق پیدا نشد.", 404);
        if (run.Status != "Draft")
            return ServiceResult<PayrollRun>.Fail(
                "فقط اجرای پیش‌نویس تأیید می‌شود.", 409);
        if (config.RequireSeparationOfDuties
            && run.CreatedByUserId == actor.UserId)
            return ServiceResult<PayrollRun>.Fail(
                "سازنده‌ی اجرا نمی‌تواند خودش آن را تأیید کند؛ " +
                "تأییدکننده باید نفر دیگری باشد.", 403);

        if (run.TotalGross > 0)
        {
            // هزینه حقوق (ناخالص + بیمه سهم کارفرما) بدهکار؛ خالص و هر
            // کسری در حساب بدهی جدای خودش بستانکار می‌شود.
            var insuranceTotal = run.Payslips.Sum(p => p.Insurance)
                + run.TotalEmployerInsurance;
            var taxTotal = run.Payslips.Sum(p => p.Tax);
            var otherTotal = run.Payslips.Sum(p => p.OtherDeductions);
            var lines = new List<JournalLineRequest>
            {
                await LineAsync(db, "5100",
                    run.TotalGross + run.TotalEmployerInsurance, 0, null, ct),
            };
            if (run.TotalNet > 0)
                lines.Add(await LineAsync(db, "2200", 0, run.TotalNet, null, ct));
            if (insuranceTotal > 0)
                lines.Add(await LineAsync(
                    db, "2210", 0, insuranceTotal, null, ct));
            if (taxTotal > 0)
                lines.Add(await LineAsync(db, "2220", 0, taxTotal, null, ct));
            if (otherTotal > 0)
                lines.Add(await LineAsync(db, "2230", 0, otherTotal, null, ct));
            var posted = await PostJournalAsync(db,
                run.PeriodTo == default
                    ? DateOnly.FromDateTime(DateTime.UtcNow) : run.PeriodTo,
                $"حقوق {run.PeriodName}", "Payroll", run.Id.ToString(),
                $"payroll-approve-{run.Id}", lines, actor, ct);
            if (posted.Value is null)
                return ServiceResult<PayrollRun>.Fail(
                    posted.Error!, posted.Status);
            run.JournalEntryId = posted.Value.Id;
        }
        run.Status = "Approved";
        run.ApprovedByUserId = actor.UserId;
        run.ApprovedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return ServiceResult<PayrollRun>.Ok(run);
    }

    public static async Task<ServiceResult<PayrollRun>> PayPayrollAsync(
        HasebDbContext db, int runId, PayrollConfig config,
        ActorContext actor, CancellationToken ct = default)
    {
        var run = await db.PayrollRuns.Include(r => r.Payslips)
            .FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
            return ServiceResult<PayrollRun>.Fail("اجرای حقوق پیدا نشد.", 404);
        if (run.Status != "Approved")
            return ServiceResult<PayrollRun>.Fail(
                "اول حقوق باید تأیید شود.", 409);
        if (config.RequireSeparationOfDuties
            && (run.CreatedByUserId == actor.UserId
                || run.ApprovedByUserId == actor.UserId))
            return ServiceResult<PayrollRun>.Fail(
                "پرداخت‌کننده باید از سازنده و تأییدکننده جدا باشد.", 403);

        if (run.TotalNet > 0)
        {
            var posted = await PostJournalAsync(db,
                DateOnly.FromDateTime(DateTime.UtcNow),
                $"پرداخت حقوق {run.PeriodName}", "PayrollPayment",
                run.Id.ToString(), $"payroll-pay-{run.Id}",
                [
                    await LineAsync(db, "2200", run.TotalNet, 0, null, ct),
                    await LineAsync(db, "1000", 0, run.TotalNet, null, ct),
                ], actor, ct);
            if (posted.Value is null)
                return ServiceResult<PayrollRun>.Fail(
                    posted.Error!, posted.Status);
        }
        run.Status = "Paid";
        run.PaidByUserId = actor.UserId;
        run.PaidAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return ServiceResult<PayrollRun>.Ok(run);
    }

    // ---------- صورتحساب الکترونیکی مودیان از فاکتور واقعی ----------

    public static async Task<ServiceResult<EInvoice>> CreateEInvoiceAsync(
        HasebDbContext db, int salesInvoiceId, string? buyerTaxIdOverride,
        ActorContext actor, CancellationToken ct = default)
    {
        // یک صورتحساب الکترونیکی برای هر فاکتور فروش؛ تکرار همان را برمی‌گرداند.
        var existing = await db.EInvoices.FirstOrDefaultAsync(
            e => e.SalesInvoiceId == salesInvoiceId, ct);
        if (existing is not null)
            return ServiceResult<EInvoice>.Ok(existing);

        var invoice = await db.SalesInvoices.AsNoTracking()
            .Include(i => i.Customer)
            .Include(i => i.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(i => i.Id == salesInvoiceId, ct);
        if (invoice is null)
            return ServiceResult<EInvoice>.Fail(
                "فاکتور فروش پیدا نشد؛ صورتحساب مودیان فقط از فاکتور واقعی ساخته می‌شود.",
                404);

        var buyerName = invoice.Customer?.Name ?? "";
        var buyerTaxId = string.IsNullOrWhiteSpace(buyerTaxIdOverride)
            ? invoice.Customer?.TaxId : buyerTaxIdOverride.Trim();
        // مبلغ‌ها فقط از فاکتور خوانده می‌شوند، نه از درخواست کاربر.
        var subtotal = invoice.GrandTotal - invoice.TaxTotal;
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(buyerName))
            errors.Add("نام خریدار روی فاکتور نیست.");
        if (subtotal <= 0)
            errors.Add("مبلغ قبل از مالیات فاکتور مثبت نیست.");
        if (invoice.TaxTotal < 0)
            errors.Add("مالیات فاکتور منفی است.");
        if (!string.IsNullOrWhiteSpace(buyerTaxId) && buyerTaxId.Length < 10)
            errors.Add("شناسه مالیاتی خریدار کوتاه است.");
        if (invoice.Lines.Count == 0)
            errors.Add("فاکتور ردیف کالا ندارد.");

        var payload = new
        {
            invoiceType = 1,
            pattern = 1,
            internalInvoiceNumber = invoice.InvoiceNumber,
            issuedAt = invoice.IssuedAt,
            buyer = new
            {
                name = buyerName,
                taxId = buyerTaxId,
                customerCode = invoice.Customer?.Code
            },
            amounts = new
            {
                subtotal,
                tax = invoice.TaxTotal,
                total = invoice.GrandTotal
            },
            lines = invoice.Lines.Select(l => new
            {
                productCode = l.Product?.Code,
                productName = l.Product?.Name,
                quantity = l.Quantity,
                unitPrice = l.UnitPrice,
                discount = l.LineDiscountAmount + l.OrderDiscountAllocated,
                taxRatePercent = l.TaxRatePercent,
                tax = l.LineTaxAmount,
                total = l.LineTotal
            }),
            salesInvoiceId = invoice.Id
        };
        var eInvoice = new EInvoice
        {
            SalesInvoiceId = invoice.Id,
            BuyerName = buyerName,
            BuyerTaxId = buyerTaxId,
            Subtotal = subtotal,
            TaxAmount = invoice.TaxTotal,
            Total = invoice.GrandTotal,
            PayloadJson = JsonSerializer.Serialize(payload),
            Status = errors.Count == 0 ? "Ready" : "Draft",
            ValidationErrors = errors.Count == 0
                ? null : string.Join(" ", errors),
            CreatedByUserId = actor.UserId
        };
        db.EInvoices.Add(eInvoice);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.Entry(eInvoice).State = EntityState.Detached;
            var winner = await db.EInvoices.FirstOrDefaultAsync(
                e => e.SalesInvoiceId == salesInvoiceId, ct);
            if (winner is not null)
                return ServiceResult<EInvoice>.Ok(winner);
            return ServiceResult<EInvoice>.Fail(
                "ثبت صورتحساب با سند دیگری تداخل دارد.", 409);
        }
        return ServiceResult<EInvoice>.Ok(eInvoice);
    }
}
