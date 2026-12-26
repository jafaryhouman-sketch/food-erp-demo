using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// چرخه‌ی عمر چک دریافتی/پرداختی (فاز B مالی؛ سند طراحی
// docs/design/finance-reports-fa.md بخش ۴):
// - ثبت چک همراه دریافت مشتری/پرداخت تأمین‌کننده است و تخصیص سند روی
//   فاکتورها همان لحظه اثر می‌گذارد، ولی ردیف دفتر نقدی ساخته نمی‌شود.
// - دریافتی: دریافت‌شده ← واگذار به بانک ← وصول‌شده (ردیف مثبت دفتر
//   روی حساب بانکی) یا برگشتی (بدون ردیف؛ سند دریافت برگشت می‌خورد و
//   طلب و تخصیص‌ها برمی‌گردند).
// - پرداختی: صادرشده ← پاس‌شده (ردیف منفی دفتر؛ قاعده‌ی مانده‌ی منفی
//   حساب اعمال می‌شود) یا برگشتی (بدون ردیف؛ بدهی برمی‌گردد).
// - واگذاری به تأمین‌کننده (خرج‌کردن چک دریافتی) در این فاز ساخته
//   نمی‌شود؛ چک دریافتی فقط وصول یا برگشت می‌شود.
// ترتیب قفل‌ها مثل بقیه‌ی مالی: مشتری/تأمین‌کننده ← حساب خزانه ←
// زنجیره‌ی ممیزی.

public record ChequeDetails(
    string? ChequeNumber = null, string? BankName = null,
    DateOnly? DueDate = null);

public record ChequeTransitionRequest(
    int? TreasuryAccountId = null, string? Reason = null,
    DateTime? ActionDate = null, string? IdempotencyKey = null);

public record ChequeResult(
    FinanceStatus Status, Cheque? Cheque = null, string? Error = null);

public static class ChequeService
{
    // همان فضای نام قفل مشتری در FulfillmentService.
    private const int CustomerLockNamespace = 727003;

    private static ChequeResult Bad(string error) =>
        new(FinanceStatus.BadRequest, Error: error);

    private static ChequeResult Conflict(string error) =>
        new(FinanceStatus.Conflict, Error: error);

    private static ChequeResult NotFound(string error) =>
        new(FinanceStatus.NotFound, Error: error);

    // اعتبارسنجی مشخصات چک در ثبت دریافت/پرداخت: روش چک مشخصات کامل
    // می‌خواهد و مشخصات چک با روش دیگر معنا ندارد.
    public static string? ValidateDetails(
        string method, ChequeDetails? details)
    {
        var hasAny = details is not null
            && (!string.IsNullOrWhiteSpace(details.ChequeNumber)
                || !string.IsNullOrWhiteSpace(details.BankName)
                || details.DueDate is not null);
        if (method != PaymentMethods.Cheque)
            return hasAny
                ? "مشخصات چک فقط وقتی روش دریافت/پرداخت «چک» است ثبت می‌شود."
                : null;
        if (!hasAny)
            return "برای روش چک، شماره چک، بانک و تاریخ سررسید الزامی است تا چرخه‌ی وصول آن پیگیری شود.";
        if (string.IsNullOrWhiteSpace(details!.ChequeNumber))
            return "شماره چک الزامی است.";
        if (details.ChequeNumber.Trim().Length > 50)
            return "شماره چک حداکثر ۵۰ نویسه می‌تواند باشد.";
        if (string.IsNullOrWhiteSpace(details.BankName))
            return "نام بانک چک الزامی است.";
        if (details.BankName.Trim().Length > 100)
            return "نام بانک چک حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        if (details.DueDate is null)
            return "تاریخ سررسید چک الزامی است.";
        return null;
    }

    public static async Task<Cheque?> LoadAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.Cheques.AsNoTracking()
            .Include(c => c.Customer)
            .Include(c => c.Supplier)
            .Include(c => c.CustomerPayment)
            .Include(c => c.SupplierPayment)
            .Include(c => c.TreasuryAccount)
            .SingleOrDefaultAsync(c => c.Id == id, ct);

    // ساخت چک دریافتی داخل تراکنش ثبت دریافت؛ ردیف دفتر ساخته نمی‌شود
    // و حساب خزانه‌ی سند دریافت تا وصول خالی می‌ماند.
    internal static async Task<string?> CreateReceivedAsync(
        HasebDbContext db, CustomerPayment payment, Customer customer,
        ChequeDetails details, ActorContext? actor, CancellationToken ct)
    {
        var number = details.ChequeNumber!.Trim();
        var bank = details.BankName!.Trim();
        var duplicate = await db.Cheques.AsNoTracking().AnyAsync(c =>
            c.Direction == ChequeDirections.Received
            && c.CustomerId == customer.Id
            && c.ChequeNumber == number && c.BankName == bank
            && c.Status != ChequeStatuses.Bounced
            && c.Status != ChequeStatuses.Reversed, ct);
        if (duplicate)
            return $"چک شماره {number} بانک {bank} از این مشتری قبلاً ثبت شده و هنوز برگشت نخورده است؛ ثبت دوباره‌ی آن ممکن نیست.";
        var cheque = new Cheque
        {
            Direction = ChequeDirections.Received,
            Status = ChequeStatuses.Received,
            ChequeNumber = number,
            BankName = bank,
            DueDate = details.DueDate!.Value,
            Amount = payment.Amount,
            CustomerId = customer.Id,
            CustomerPaymentId = payment.Id,
            CreatedByUserId = actor?.UserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Cheques.Add(cheque);
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.cheques.create", "Cheque", cheque.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                direction = cheque.Direction,
                chequeNumber = cheque.ChequeNumber,
                bankName = cheque.BankName,
                dueDate = cheque.DueDate.ToString("yyyy-MM-dd"),
                amount = cheque.Amount,
                customerId = cheque.CustomerId,
                paymentNumber = payment.PaymentNumber
            }), ct: ct);
        return null;
    }

    // ساخت چک پرداختی داخل تراکنش ثبت پرداخت تأمین‌کننده؛ ردیف دفتر
    // تا پاس‌شدن چک ساخته نمی‌شود.
    internal static async Task<string?> CreateIssuedAsync(
        HasebDbContext db, SupplierPayment payment, Supplier supplier,
        ChequeDetails details, ActorContext? actor, CancellationToken ct)
    {
        var number = details.ChequeNumber!.Trim();
        var bank = details.BankName!.Trim();
        var duplicate = await db.Cheques.AsNoTracking().AnyAsync(c =>
            c.Direction == ChequeDirections.Issued
            && c.ChequeNumber == number && c.BankName == bank
            && c.Status != ChequeStatuses.Bounced
            && c.Status != ChequeStatuses.Reversed, ct);
        if (duplicate)
            return $"چک پرداختی شماره {number} بانک {bank} قبلاً صادر شده و هنوز برگشت نخورده است؛ صدور دوباره‌ی آن ممکن نیست.";
        var cheque = new Cheque
        {
            Direction = ChequeDirections.Issued,
            Status = ChequeStatuses.Issued,
            ChequeNumber = number,
            BankName = bank,
            DueDate = details.DueDate!.Value,
            Amount = payment.Amount,
            SupplierId = supplier.Id,
            SupplierPaymentId = payment.Id,
            CreatedByUserId = actor?.UserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Cheques.Add(cheque);
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.cheques.create", "Cheque", cheque.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                direction = cheque.Direction,
                chequeNumber = cheque.ChequeNumber,
                bankName = cheque.BankName,
                dueDate = cheque.DueDate.ToString("yyyy-MM-dd"),
                amount = cheque.Amount,
                supplierId = cheque.SupplierId,
                paymentNumber = payment.PaymentNumber
            }), ct: ct);
        return null;
    }

    private static async Task LockPartyAsync(
        HasebDbContext db, Cheque cheque, CancellationToken ct)
    {
        if (cheque.CustomerId is not null
            && db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) == true)
            await db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock({0}, {1})",
                new object[] { CustomerLockNamespace, cheque.CustomerId.Value },
                ct);
        if (cheque.SupplierId is not null)
            await SupplierFinanceService.LockSupplierAsync(
                db, cheque.SupplierId.Value, ct);
    }

    // آماده‌سازی گذار: اعتبارسنجی کلید، قفل طرف حساب و بارگذاری تازه‌ی
    // چک زیر قفل. خروجی خطا یا چکِ قابل ویرایش است.
    private static async Task<(Cheque? Cheque, ChequeResult? Error, string? Key)>
        BeginTransitionAsync(
            HasebDbContext db, int chequeId,
            ChequeTransitionRequest input, CancellationToken ct)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return (null, Bad(keyError), null);
        var existing = await db.Cheques.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == chequeId, ct);
        if (existing is null)
            return (null, NotFound("چک پیدا نشد."), null);
        await LockPartyAsync(db, existing, ct);
        db.ChangeTracker.Clear();
        var cheque = await db.Cheques
            .SingleOrDefaultAsync(c => c.Id == chequeId, ct);
        if (cheque is null)
            return (null, NotFound("چک پیدا نشد."), null);
        return (cheque, null, key);
    }

    private static async Task<ChequeResult> FinishAsync(
        HasebDbContext db, int chequeId, FinanceStatus status,
        CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        return new ChequeResult(status,
            await LoadAsync(db, chequeId, ct));
    }

    // واگذاری چک دریافتی به بانک برای وصول؛ هنوز پولی نیامده و ردیف
    // دفتر ساخته نمی‌شود. حساب مقصد وصول می‌تواند همین‌جا تعیین شود.
    public static async Task<ChequeResult> DepositAsync(
        HasebDbContext db, int chequeId, ChequeTransitionRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (cheque, error, key) =
            await BeginTransitionAsync(db, chequeId, input, ct);
        if (error is not null)
            return error;
        if (cheque!.Status == ChequeStatuses.Deposited
            && key is not null && cheque.DepositIdempotencyKey == key)
        {
            await tx.CommitAsync(ct);
            return await FinishAsync(db, chequeId,
                FinanceStatus.Replayed, ct);
        }
        if (cheque.Direction != ChequeDirections.Received)
            return Conflict("فقط چک دریافتی به بانک واگذار می‌شود؛ چک پرداختی پاس یا برگشت می‌شود.");
        if (cheque.Status != ChequeStatuses.Received)
            return Conflict(
                $"چک {cheque.ChequeNumber} در وضعیت «{ChequeStatuses.Label(cheque.Status)}» است و واگذاری آن ممکن نیست.");
        if (input.TreasuryAccountId is not null)
        {
            var (account, accountError) =
                await FinanceService.ResolveAndLockAccountAsync(
                    db, input.TreasuryAccountId, ct);
            if (accountError is not null)
                return new ChequeResult(accountError.Status,
                    Error: accountError.Error);
            cheque.TreasuryAccountId = account!.Id;
        }
        cheque.Status = ChequeStatuses.Deposited;
        cheque.DepositedAt = DateTime.UtcNow;
        cheque.DepositedByUserId = actor?.UserId;
        cheque.DepositIdempotencyKey = key;
        cheque.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.cheques.deposit", "Cheque", cheque.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                chequeNumber = cheque.ChequeNumber,
                amount = cheque.Amount,
                treasuryAccountId = cheque.TreasuryAccountId
            }), ct: ct);
        await tx.CommitAsync(ct);
        return await FinishAsync(db, chequeId, FinanceStatus.Ok, ct);
    }

    // وصول چک دریافتی / پاس‌شدن چک پرداختی: همان لحظه ردیف دفتر روی
    // حساب بانکی ساخته می‌شود (دریافتی مثبت، پرداختی منفی با قاعده‌ی
    // مانده‌ی منفی حساب). حساب صریح، یا حساب واگذاری، یا پیش‌فرض.
    public static async Task<ChequeResult> ClearAsync(
        HasebDbContext db, int chequeId, ChequeTransitionRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var actionDate = input.ActionDate ?? DateTime.UtcNow;
        if (actionDate.Kind == DateTimeKind.Unspecified)
            actionDate = DateTime.SpecifyKind(actionDate, DateTimeKind.Utc);
        if (actionDate > DateTime.UtcNow.AddDays(1))
            return Bad("تاریخ وصول/پاس‌شدن چک نمی‌تواند در آینده باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (cheque, error, key) =
            await BeginTransitionAsync(db, chequeId, input, ct);
        if (error is not null)
            return error;
        if (cheque!.Status == ChequeStatuses.Cleared
            && key is not null && cheque.ClearIdempotencyKey == key)
        {
            await tx.CommitAsync(ct);
            return await FinishAsync(db, chequeId,
                FinanceStatus.Replayed, ct);
        }
        var clearable = cheque.Direction == ChequeDirections.Received
            ? cheque.Status == ChequeStatuses.Deposited
            : cheque.Status == ChequeStatuses.Issued;
        if (!clearable)
            return Conflict(cheque.Direction == ChequeDirections.Received
                    && cheque.Status == ChequeStatuses.Received
                ? $"چک {cheque.ChequeNumber} هنوز به بانک واگذار نشده است؛ اول آن را واگذار کنید، بعد وصول را ثبت کنید."
                : $"چک {cheque.ChequeNumber} در وضعیت «{ChequeStatuses.Label(cheque.Status)}» است و وصول/پاس‌کردن آن ممکن نیست.");

        var (account, accountError) =
            await FinanceService.ResolveAndLockAccountAsync(
                db, input.TreasuryAccountId ?? cheque.TreasuryAccountId, ct);
        if (accountError is not null)
            return new ChequeResult(accountError.Status,
                Error: accountError.Error);

        string entryType, sourceType, documentNumber, description;
        decimal signedAmount;
        int sourceId;
        if (cheque.Direction == ChequeDirections.Received)
        {
            var payment = await db.CustomerPayments
                .SingleOrDefaultAsync(
                    p => p.Id == cheque.CustomerPaymentId, ct);
            if (payment is null || payment.IsReversed)
                return Conflict("سند دریافت این چک برگشت خورده است و وصول چک ممکن نیست.");
            entryType = FinancialEntryTypes.CustomerReceipt;
            sourceType = FinancialEntrySourceTypes.CustomerPayment;
            sourceId = payment.Id;
            documentNumber = payment.PaymentNumber;
            signedAmount = cheque.Amount;
            description =
                $"وصول چک {cheque.ChequeNumber} بانک {cheque.BankName}";
            payment.TreasuryAccountId = account!.Id;
        }
        else
        {
            var payment = await db.SupplierPayments
                .SingleOrDefaultAsync(
                    p => p.Id == cheque.SupplierPaymentId, ct);
            if (payment is null || payment.IsReversed)
                return Conflict("سند پرداخت این چک برگشت خورده است و پاس‌کردن چک ممکن نیست.");
            entryType = FinancialEntryTypes.SupplierPayment;
            sourceType = FinancialEntrySourceTypes.SupplierPayment;
            sourceId = payment.Id;
            documentNumber = payment.PaymentNumber;
            signedAmount = -cheque.Amount;
            description =
                $"پاس‌شدن چک {cheque.ChequeNumber} بانک {cheque.BankName}";
            payment.TreasuryAccountId = account!.Id;
        }

        var (entry, entryError) = await FinanceService.PostEntryAsync(
            db, account!, entryType, sourceType, sourceId, documentNumber,
            signedAmount, actionDate.ToUniversalTime(), description, ct,
            customerId: cheque.CustomerId, supplierId: cheque.SupplierId,
            actor: actor);
        if (entryError is not null)
            return Conflict(entryError);

        cheque.Status = ChequeStatuses.Cleared;
        cheque.TreasuryAccountId = account!.Id;
        cheque.FinancialEntryId = entry!.Id;
        cheque.ClearedAt = DateTime.UtcNow;
        cheque.ClearedByUserId = actor?.UserId;
        cheque.ClearIdempotencyKey = key;
        cheque.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.cheques.clear", "Cheque", cheque.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                chequeNumber = cheque.ChequeNumber,
                direction = cheque.Direction,
                amount = cheque.Amount,
                treasuryAccountId = account.Id,
                financialEntryId = entry.Id
            }), ct: ct);
        await tx.CommitAsync(ct);
        return await FinishAsync(db, chequeId, FinanceStatus.Ok, ct);
    }

    // برگشت چک: پولی جابه‌جا نشده، پس ردیف دفتر ساخته نمی‌شود؛ سند
    // دریافت/پرداخت پیوست با دلیل برگشت می‌خورد تا تخصیص‌ها و طلب/
    // بدهی طرف حساب دقیقاً به پیش از چک برگردند. دریافت چک جایگزین با
    // سند دریافت تازه ثبت می‌شود.
    public static async Task<ChequeResult> BounceAsync(
        HasebDbContext db, int chequeId, ChequeTransitionRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var reason = string.IsNullOrWhiteSpace(input.Reason)
            ? null : input.Reason.Trim();
        if (reason is null)
            return Bad("دلیل برگشت چک الزامی است (مثلاً کسری موجودی یا عدم تطابق امضا).");
        if (reason.Length > 500)
            return Bad("دلیل برگشت چک حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (cheque, error, key) =
            await BeginTransitionAsync(db, chequeId, input, ct);
        if (error is not null)
            return error;
        if (cheque!.Status == ChequeStatuses.Bounced
            && key is not null && cheque.BounceIdempotencyKey == key)
        {
            await tx.CommitAsync(ct);
            return await FinishAsync(db, chequeId,
                FinanceStatus.Replayed, ct);
        }
        if (!ChequeStatuses.IsOpen(cheque.Status))
            return Conflict(
                $"چک {cheque.ChequeNumber} در وضعیت «{ChequeStatuses.Label(cheque.Status)}» است و برگشت آن ممکن نیست؛ چک وصول‌شده فقط با برگشت سند دریافت/پرداخت اصلاح می‌شود.");

        var reversalReason = $"چک برگشتی {cheque.ChequeNumber} بانک {cheque.BankName}: {reason}";
        if (cheque.Direction == ChequeDirections.Received)
        {
            var payment = await db.CustomerPayments
                .SingleOrDefaultAsync(
                    p => p.Id == cheque.CustomerPaymentId, ct);
            if (payment is null)
                return Conflict("سند دریافت این چک پیدا نشد.");
            if (!payment.IsReversed)
            {
                payment.IsReversed = true;
                payment.ReversedAt = DateTime.UtcNow;
                payment.ReversedByUserId = actor?.UserId;
                payment.ReversalReason = reversalReason;
            }
        }
        else
        {
            var payment = await db.SupplierPayments
                .SingleOrDefaultAsync(
                    p => p.Id == cheque.SupplierPaymentId, ct);
            if (payment is null)
                return Conflict("سند پرداخت این چک پیدا نشد.");
            if (!payment.IsReversed)
            {
                payment.IsReversed = true;
                payment.ReversedAt = DateTime.UtcNow;
                payment.ReversedByUserId = actor?.UserId;
                payment.ReversalReason = reversalReason;
            }
        }

        cheque.Status = ChequeStatuses.Bounced;
        cheque.BouncedAt = DateTime.UtcNow;
        cheque.BouncedByUserId = actor?.UserId;
        cheque.BounceReason = reason;
        cheque.BounceIdempotencyKey = key;
        cheque.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.cheques.bounce", "Cheque", cheque.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                chequeNumber = cheque.ChequeNumber,
                direction = cheque.Direction,
                amount = cheque.Amount,
                customerId = cheque.CustomerId,
                supplierId = cheque.SupplierId
            }),
            reason: reason, ct: ct);
        await tx.CommitAsync(ct);
        return await FinishAsync(db, chequeId, FinanceStatus.Ok, ct);
    }
}
