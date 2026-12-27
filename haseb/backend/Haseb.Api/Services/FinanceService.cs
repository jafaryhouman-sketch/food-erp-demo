using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// خزانه‌داری و دفتر اسناد مالی (فاز A مالی؛ سند طراحی
// docs/design/finance-reports-fa.md بخش‌های ۱ تا ۳). قاعده‌های کلیدی:
// - مانده‌ی حساب همیشه جمع ردیف‌های دفتر همان حساب است؛ ستون مانده‌ی
//   دستی وجود ندارد و «مانده‌ی پس از ردیف» زیر قفل همان حساب محاسبه
//   می‌شود تا با جمع دفتر آشتی کند.
// - دفتر فقط‌افزودنی است؛ اصلاح سند نهایی با سند برگشتی و ردیف‌های
//   معکوس است، نه ویرایش یا حذف.
// - موجودی منفی پیش‌فرض ممنوع است (تنظیم هر حساب)؛ برگشت سند از این
//   قاعده مستثناست تا اصلاح سند اشتباه گیر نکند.
// - ترتیب قفل‌ها: مشتری/تأمین‌کننده ← حساب خزانه (به ترتیب شناسه) ←
//   زنجیره‌ی ممیزی؛ انتقال دوطرفه‌ی هم‌زمان بن‌بست نمی‌سازد.

public enum FinanceStatus
{
    Created, Ok, Replayed, NotFound, BadRequest, Conflict, Forbidden
}

public record TreasuryAccountRequest(
    string? Code, string? Name, string? Type,
    string? BankName = null, string? AccountNumber = null,
    string? Iban = null, string? CardNumber = null,
    bool AllowNegativeBalance = false, bool IsDefault = false,
    string? Notes = null, string? IdempotencyKey = null,
    int? BranchId = null);

// در ویرایش، شناسه‌ی بانکی null یعنی «بدون تغییر» و رشته‌ی خالی یعنی
// «پاک شود»؛ مقدار کامل شناسه‌ها هیچ‌وقت در پاسخ برنمی‌گردد (ماسک‌شده).
public record UpdateTreasuryAccountRequest(
    string? Name, string? BankName = null, string? AccountNumber = null,
    string? Iban = null, string? CardNumber = null,
    bool? AllowNegativeBalance = null, string? Notes = null);

public record FinanceCategoryRequest(
    string? Kind, string? Name, string? IdempotencyKey = null);

public record UpdateFinanceCategoryRequest(
    string? Name = null, bool? IsActive = null);

public record FinancialDocumentRequest(
    string? Type, int TreasuryAccountId, decimal Amount,
    int? CounterTreasuryAccountId = null, int? FinanceCategoryId = null,
    DateTime? DocumentDate = null, string? Reference = null,
    string? Notes = null, string? IdempotencyKey = null);

public record FinanceResult(
    FinanceStatus Status,
    TreasuryAccount? Account = null,
    FinanceCategory? Category = null,
    FinancialDocument? Document = null,
    string? Error = null);

// مانده‌ی محاسبه‌ای حساب و آشتی آن با آخرین ردیف دفتر.
public record TreasuryAccountBalance(
    TreasuryAccount Account, decimal Balance, int EntryCount,
    decimal? LastBalanceAfter)
{
    public bool Reconciled => Balance == (LastBalanceAfter ?? 0m);
}

public static class FinanceService
{
    // قفل سریالی‌کردن ثبت ردیف دفتر هر حساب خزانه.
    private const int TreasuryLockNamespace = 727011;

    internal static decimal Money(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    internal static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static FinanceResult Bad(string error) =>
        new(FinanceStatus.BadRequest, Error: error);

    private static FinanceResult Conflict(string error) =>
        new(FinanceStatus.Conflict, Error: error);

    private static FinanceResult NotFound(string error) =>
        new(FinanceStatus.NotFound, Error: error);

    // ماسک شناسه‌ی بانکی برای پاسخ API و رابط کاربری: فقط چهار رقم آخر.
    public static string? Mask(string? value)
    {
        var trimmed = Trimmed(value);
        if (trimmed is null)
            return null;
        var compact = trimmed.Replace(" ", "").Replace("-", "");
        return compact.Length <= 4
            ? "****"
            : "****" + compact[^4..];
    }

    internal static async Task LockAccountAsync(
        HasebDbContext db, int accountId, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { TreasuryLockNamespace, accountId }, ct);
    }

    // قفل چند حساب به ترتیب شناسه تا انتقال‌های هم‌زمان بن‌بست نسازند.
    private static async Task LockAccountsAsync(
        HasebDbContext db, IEnumerable<int> accountIds, CancellationToken ct)
    {
        foreach (var id in accountIds.Distinct().OrderBy(x => x))
            await LockAccountAsync(db, id, ct);
    }

    public static async Task<decimal> BalanceAsync(
        HasebDbContext db, int accountId, CancellationToken ct = default) =>
        await db.FinancialEntries.AsNoTracking()
            .Where(e => e.TreasuryAccountId == accountId)
            .SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;

    public static async Task<List<TreasuryAccountBalance>>
        AccountsWithBalancesAsync(
            HasebDbContext db, CancellationToken ct = default)
    {
        var accounts = await db.TreasuryAccounts.AsNoTracking()
            .OrderByDescending(a => a.IsDefault).ThenBy(a => a.Id)
            .ToListAsync(ct);
        var sums = await db.FinancialEntries.AsNoTracking()
            .GroupBy(e => e.TreasuryAccountId)
            .Select(g => new
            {
                AccountId = g.Key,
                Balance = g.Sum(e => e.Amount),
                Count = g.Count()
            })
            .ToDictionaryAsync(x => x.AccountId, ct);
        // مانده‌ی پس از آخرین ردیف هر حساب با یک کوئری دسته‌ای (قبلاً
        // به‌ازای هر حساب یک کوئری جدا زده می‌شد).
        var lastEntryIds = await db.FinancialEntries.AsNoTracking()
            .GroupBy(e => e.TreasuryAccountId)
            .Select(g => g.Max(e => e.Id))
            .ToListAsync(ct);
        var lastBalances = lastEntryIds.Count == 0
            ? new Dictionary<int, decimal>()
            : await db.FinancialEntries.AsNoTracking()
                .Where(e => lastEntryIds.Contains(e.Id))
                .Select(e => new { e.TreasuryAccountId, e.BalanceAfter })
                .ToDictionaryAsync(
                    e => e.TreasuryAccountId, e => e.BalanceAfter, ct);
        return accounts.Select(account =>
        {
            sums.TryGetValue(account.Id, out var sum);
            return new TreasuryAccountBalance(
                account, sum?.Balance ?? 0m, sum?.Count ?? 0,
                lastBalances.TryGetValue(account.Id, out var last)
                    ? last : null);
        }).ToList();
    }

    // انتخاب حساب سند دریافت/پرداخت: حساب صریح یا حساب پیش‌فرض فعال؛
    // حساب قفل و فعال‌بودنش زیر قفل بررسی می‌شود. صدا‌زننده داخل
    // تراکنش خودش است و قفل مشتری/تأمین‌کننده را پیش از این گرفته است.
    internal static async Task<(TreasuryAccount? Account, FinanceResult? Error)>
        ResolveAndLockAccountAsync(
            HasebDbContext db, int? requestedAccountId, CancellationToken ct)
    {
        int accountId;
        if (requestedAccountId is > 0)
            accountId = requestedAccountId.Value;
        else if (requestedAccountId is not null)
            return (null, Bad("حساب خزانه‌ی انتخاب‌شده معتبر نیست."));
        else
        {
            var defaultId = await db.TreasuryAccounts.AsNoTracking()
                .Where(a => a.IsDefault && a.IsActive)
                .Select(a => (int?)a.Id)
                .FirstOrDefaultAsync(ct);
            if (defaultId is null)
                return (null, Conflict(
                    "حساب خزانه‌ی پیش‌فرض فعالی وجود ندارد؛ مدیر مالی باید یک حساب فعال را پیش‌فرض کند."));
            accountId = defaultId.Value;
        }
        await LockAccountAsync(db, accountId, ct);
        var account = await db.TreasuryAccounts
            .SingleOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
            return (null, NotFound("حساب خزانه پیدا نشد."));
        if (!account.IsActive)
            return (null, Conflict(
                $"حساب خزانه‌ی «{account.Name}» غیرفعال است و سند تازه نمی‌گیرد."));
        return (account, null);
    }

    // ثبت یک ردیف دفتر؛ صدا‌زننده قفل حساب و تراکنش را دارد. مانده‌ی پس
    // از ردیف از جمع دفتر محاسبه و ردیف همان‌جا ذخیره می‌شود تا ردیف
    // بعدی همان تراکنش آن را در جمع ببیند. خطای مانده‌ی ناکافی برمی‌گردد
    // و صدا‌زننده تراکنش را برمی‌گرداند.
    internal static async Task<(FinancialEntry? Entry, string? Error)>
        PostEntryAsync(
            HasebDbContext db, TreasuryAccount account, string entryType,
            string sourceType, int sourceId, string sourceDocumentNumber,
            decimal amount, DateTime entryDate, string? description,
            CancellationToken ct, int? financialDocumentId = null,
            int? financeCategoryId = null, int? customerId = null,
            int? supplierId = null, int? reversalOfEntryId = null,
            ActorContext? actor = null, bool allowNegativeOverride = false)
    {
        var balance = await BalanceAsync(db, account.Id, ct);
        var balanceAfter = Money(balance + amount);
        if (balanceAfter < 0 && !account.AllowNegativeBalance
            && !allowNegativeOverride)
            return (null,
                $"موجودی حساب «{account.Name}» کافی نیست: مانده {balance:0.##} تومان است و این سند آن را به {balanceAfter:0.##} تومان می‌رساند. حساب دیگری انتخاب کنید یا مدیر مالی اجازه‌ی مانده‌ی منفی این حساب را روشن کند.");
        var entry = new FinancialEntry
        {
            TreasuryAccountId = account.Id,
            EntryType = entryType,
            SourceType = sourceType,
            SourceId = sourceId,
            SourceDocumentNumber = sourceDocumentNumber,
            FinancialDocumentId = financialDocumentId,
            FinanceCategoryId = financeCategoryId,
            CustomerId = customerId,
            SupplierId = supplierId,
            Amount = Money(amount),
            BalanceAfter = balanceAfter,
            EntryDate = entryDate,
            Description = description,
            ReversalOfEntryId = reversalOfEntryId,
            CreatedByUserId = actor?.UserId,
            CreatedAt = DateTime.UtcNow
        };
        db.FinancialEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        return (entry, null);
    }

    // ---- حساب‌های خزانه ----

    private static string? ValidateIdentifiers(
        string? bankName, string? accountNumber, string? iban,
        string? cardNumber)
    {
        if ((Trimmed(bankName)?.Length ?? 0) > 100)
            return "نام بانک حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(accountNumber)?.Length ?? 0) > 50
            || (Trimmed(iban)?.Length ?? 0) > 50)
            return "شماره حساب و شبا حداکثر ۵۰ نویسه می‌توانند باشند.";
        if ((Trimmed(cardNumber)?.Length ?? 0) > 30)
            return "شماره کارت حداکثر ۳۰ نویسه می‌تواند باشد.";
        return null;
    }

    public static async Task<FinanceResult> CreateAccountAsync(
        HasebDbContext db, TreasuryAccountRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var code = Trimmed(input.Code);
        var name = Trimmed(input.Name);
        var type = Trimmed(input.Type) ?? TreasuryAccountTypes.Cash;
        if (code is null || code.Length > 50)
            return Bad("کد حساب خزانه الزامی و حداکثر ۵۰ نویسه است.");
        if (name is null || name.Length > 200)
            return Bad("نام حساب خزانه الزامی و حداکثر ۲۰۰ نویسه است.");
        if (!TreasuryAccountTypes.IsValid(type))
            return Bad("نوع حساب خزانه باید صندوق یا بانک باشد.");
        if (ValidateIdentifiers(input.BankName, input.AccountNumber,
                input.Iban, input.CardNumber) is { } identifierError)
            return Bad(identifierError);
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("یادداشت حساب حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");

        if (key is not null)
        {
            var replay = await db.TreasuryAccounts.AsNoTracking()
                .SingleOrDefaultAsync(a => a.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.Code == code
                    ? new FinanceResult(FinanceStatus.Replayed, replay)
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (await db.TreasuryAccounts.AnyAsync(a => a.Code == code, ct))
                return Conflict($"حساب خزانه با کد {code} قبلاً وجود دارد.");
            // شعبه‌ی حساب: کاربر شعبه‌دار مجبور به شعبه‌ی خودش است؛
            // مدیر می‌تواند شعبه را انتخاب کند، وگرنه شعبه‌ی اصلی.
            var branchId = actor is { BranchId: not null, IsSystemAdmin: false }
                ? actor.BranchId.Value
                : input.BranchId
                    ?? (await InventoryService.EnsureDefaultWarehouseAsync(db, ct)).BranchId;
            if (!await db.Branches.AnyAsync(b => b.Id == branchId, ct))
                return Bad("شعبه‌ی انتخاب‌شده پیدا نشد.");
            var account = new TreasuryAccount
            {
                BranchId = branchId,
                Code = code, Name = name, Type = type,
                BankName = Trimmed(input.BankName),
                AccountNumber = Trimmed(input.AccountNumber),
                Iban = Trimmed(input.Iban),
                CardNumber = Trimmed(input.CardNumber),
                IsActive = true, IsDefault = false,
                AllowNegativeBalance = input.AllowNegativeBalance,
                Notes = Trimmed(input.Notes),
                CreatedByUserId = actor?.UserId,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
                IdempotencyKey = key
            };
            db.TreasuryAccounts.Add(account);
            await db.SaveChangesAsync(ct);
            if (input.IsDefault)
                await MakeDefaultAsync(db, account, ct);
            await AuditService.AppendAsync(db, actor,
                "finance.accounts.create", "TreasuryAccount",
                account.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    account.Code, account.Name, account.Type,
                    account.IsDefault, account.AllowNegativeBalance
                }), ct: ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return new FinanceResult(FinanceStatus.Created,
                await db.TreasuryAccounts.AsNoTracking()
                    .SingleAsync(a => a.Id == account.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.TreasuryAccounts.AsNoTracking()
                .SingleOrDefaultAsync(a => a.IdempotencyKey == key, ct);
            if (replay is not null && replay.Code == code)
                return new FinanceResult(FinanceStatus.Replayed, replay);
            throw;
        }
    }

    // پیش‌فرض‌کردن حساب داخل تراکنش صدا‌زننده؛ اول پیش‌فرض قبلی برداشته
    // و ذخیره می‌شود تا شاخص یکتای «یک پیش‌فرض» نقض نشود.
    private static async Task MakeDefaultAsync(
        HasebDbContext db, TreasuryAccount account, CancellationToken ct)
    {
        var previous = await db.TreasuryAccounts
            .Where(a => a.IsDefault && a.Id != account.Id)
            .ToListAsync(ct);
        foreach (var old in previous)
        {
            old.IsDefault = false;
            old.UpdatedAt = DateTime.UtcNow;
        }
        if (previous.Count > 0)
            await db.SaveChangesAsync(ct);
        account.IsDefault = true;
        account.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public static async Task<FinanceResult> UpdateAccountAsync(
        HasebDbContext db, int accountId, UpdateTreasuryAccountRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var name = Trimmed(input.Name);
        if (name is null || name.Length > 200)
            return Bad("نام حساب خزانه الزامی و حداکثر ۲۰۰ نویسه است.");
        if (ValidateIdentifiers(input.BankName, input.AccountNumber,
                input.Iban, input.CardNumber) is { } identifierError)
            return Bad(identifierError);
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("یادداشت حساب حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAccountAsync(db, accountId, ct);
        db.ChangeTracker.Clear();
        var account = await db.TreasuryAccounts
            .SingleOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
            return NotFound("حساب خزانه پیدا نشد.");
        var before = new
        {
            account.Name, account.AllowNegativeBalance, account.IsActive
        };
        account.Name = name;
        // null یعنی بدون تغییر؛ رشته‌ی خالی یعنی پاک شود.
        if (input.BankName is not null)
            account.BankName = Trimmed(input.BankName);
        if (input.AccountNumber is not null)
            account.AccountNumber = Trimmed(input.AccountNumber);
        if (input.Iban is not null)
            account.Iban = Trimmed(input.Iban);
        if (input.CardNumber is not null)
            account.CardNumber = Trimmed(input.CardNumber);
        if (input.AllowNegativeBalance is not null)
            account.AllowNegativeBalance = input.AllowNegativeBalance.Value;
        if (input.Notes is not null)
            account.Notes = Trimmed(input.Notes);
        account.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        // مقدار کامل شناسه‌های بانکی در ممیزی نوشته نمی‌شود.
        await AuditService.AppendAsync(db, actor,
            "finance.accounts.update", "TreasuryAccount",
            account.Id.ToString(),
            beforeJson: AuditService.Json(before),
            afterJson: AuditService.Json(new
            {
                account.Code, account.Name, account.AllowNegativeBalance,
                bankIdentifiersUpdated = input.BankName is not null
                    || input.AccountNumber is not null
                    || input.Iban is not null || input.CardNumber is not null
            }), ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new FinanceResult(FinanceStatus.Ok,
            await db.TreasuryAccounts.AsNoTracking()
                .SingleAsync(a => a.Id == accountId, ct));
    }

    public static async Task<FinanceResult> SetAccountActiveAsync(
        HasebDbContext db, int accountId, bool isActive,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAccountAsync(db, accountId, ct);
        db.ChangeTracker.Clear();
        var account = await db.TreasuryAccounts
            .SingleOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
            return NotFound("حساب خزانه پیدا نشد.");
        if (!isActive && account.IsDefault)
            return Conflict(
                "حساب پیش‌فرض غیرفعال نمی‌شود؛ اول حساب فعال دیگری را پیش‌فرض کنید.");
        account.IsActive = isActive;
        account.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            isActive ? "finance.accounts.activate"
                : "finance.accounts.deactivate",
            "TreasuryAccount", account.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                account.Code, account.Name, account.IsActive
            }), ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new FinanceResult(FinanceStatus.Ok,
            await db.TreasuryAccounts.AsNoTracking()
                .SingleAsync(a => a.Id == accountId, ct));
    }

    public static async Task<FinanceResult> SetDefaultAccountAsync(
        HasebDbContext db, int accountId,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var currentDefaultId = await db.TreasuryAccounts.AsNoTracking()
            .Where(a => a.IsDefault).Select(a => (int?)a.Id)
            .FirstOrDefaultAsync(ct);
        await LockAccountsAsync(db,
            new[] { accountId, currentDefaultId ?? accountId }, ct);
        db.ChangeTracker.Clear();
        var account = await db.TreasuryAccounts
            .SingleOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
            return NotFound("حساب خزانه پیدا نشد.");
        if (!account.IsActive)
            return Conflict(
                "حساب غیرفعال پیش‌فرض نمی‌شود؛ اول آن را فعال کنید.");
        await MakeDefaultAsync(db, account, ct);
        await AuditService.AppendAsync(db, actor,
            "finance.accounts.set-default", "TreasuryAccount",
            account.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                account.Code, account.Name, previousDefaultId = currentDefaultId
            }), ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new FinanceResult(FinanceStatus.Ok,
            await db.TreasuryAccounts.AsNoTracking()
                .SingleAsync(a => a.Id == accountId, ct));
    }

    // ---- دسته‌بندی هزینه و درآمد ----

    public static async Task<FinanceResult> CreateCategoryAsync(
        HasebDbContext db, FinanceCategoryRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var kind = Trimmed(input.Kind);
        var name = Trimmed(input.Name);
        if (!FinanceCategoryKinds.IsValid(kind))
            return Bad("نوع دسته‌بندی باید هزینه یا درآمد باشد.");
        if (name is null || name.Length > 150)
            return Bad("نام دسته‌بندی الزامی و حداکثر ۱۵۰ نویسه است.");
        if (key is not null)
        {
            var replay = await db.FinanceCategories.AsNoTracking()
                .SingleOrDefaultAsync(c => c.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.Kind == kind && replay.Name == name
                    ? new FinanceResult(FinanceStatus.Replayed,
                        Category: replay)
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.FinanceCategories.AnyAsync(
                c => c.Kind == kind && c.Name == name, ct))
            return Conflict(
                $"دسته‌بندی {FinanceCategoryKinds.Label(kind!)} «{name}» قبلاً وجود دارد.");
        var category = new FinanceCategory
        {
            Kind = kind!, Name = name, IsActive = true, IsSystem = false,
            SortOrder = 100, CreatedAt = DateTime.UtcNow,
            IdempotencyKey = key
        };
        db.FinanceCategories.Add(category);
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.categories.create", "FinanceCategory",
            category.Id.ToString(),
            afterJson: AuditService.Json(new { category.Kind, category.Name }),
            ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new FinanceResult(FinanceStatus.Created,
            Category: await db.FinanceCategories.AsNoTracking()
                .SingleAsync(c => c.Id == category.Id, ct));
    }

    public static async Task<FinanceResult> UpdateCategoryAsync(
        HasebDbContext db, int categoryId,
        UpdateFinanceCategoryRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var name = Trimmed(input.Name);
        if (input.Name is not null && (name is null || name.Length > 150))
            return Bad("نام دسته‌بندی الزامی و حداکثر ۱۵۰ نویسه است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var category = await db.FinanceCategories
            .SingleOrDefaultAsync(c => c.Id == categoryId, ct);
        if (category is null)
            return NotFound("دسته‌بندی مالی پیدا نشد.");
        if (name is not null && name != category.Name)
        {
            if (await db.FinanceCategories.AnyAsync(
                    c => c.Kind == category.Kind && c.Name == name
                        && c.Id != categoryId, ct))
                return Conflict(
                    $"دسته‌بندی {FinanceCategoryKinds.Label(category.Kind)} «{name}» قبلاً وجود دارد.");
            category.Name = name;
        }
        if (input.IsActive is not null)
            category.IsActive = input.IsActive.Value;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.categories.update", "FinanceCategory",
            category.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                category.Kind, category.Name, category.IsActive
            }), ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new FinanceResult(FinanceStatus.Ok,
            Category: await db.FinanceCategories.AsNoTracking()
                .SingleAsync(c => c.Id == categoryId, ct));
    }

    // ---- سندهای مالی داخلی ----

    public static async Task<FinancialDocument?> LoadDocumentAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.FinancialDocuments.AsNoTracking()
            .Include(d => d.TreasuryAccount)
            .Include(d => d.CounterTreasuryAccount)
            .Include(d => d.FinanceCategory)
            .Include(d => d.ReversesDocument)
            .Include(d => d.Entries).ThenInclude(e => e.TreasuryAccount)
            .SingleOrDefaultAsync(d => d.Id == id, ct);

    public static async Task<FinanceResult> CreateDocumentAsync(
        HasebDbContext db, FinancialDocumentRequest input,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var type = Trimmed(input.Type);
        if (type is not (FinancialDocumentTypes.Opening
                or FinancialDocumentTypes.Expense
                or FinancialDocumentTypes.Income
                or FinancialDocumentTypes.Transfer))
            return Bad("نوع سند مالی باید افتتاحیه، هزینه، درآمد متفرقه یا انتقال بین حساب‌ها باشد.");
        if (input.TreasuryAccountId <= 0)
            return Bad("حساب خزانه‌ی سند باید مشخص باشد.");
        var amount = Money(input.Amount);
        if (type == FinancialDocumentTypes.Opening)
        {
            if (amount == 0)
                return Bad("مبلغ سند افتتاحیه نمی‌تواند صفر باشد.");
        }
        else if (amount <= 0)
            return Bad("مبلغ سند مالی باید مثبت باشد.");
        if (type == FinancialDocumentTypes.Transfer)
        {
            if (input.CounterTreasuryAccountId is null or <= 0)
                return Bad("حساب مقصد انتقال باید مشخص باشد.");
            if (input.CounterTreasuryAccountId == input.TreasuryAccountId)
                return Bad("حساب مبدأ و مقصد انتقال نمی‌توانند یکی باشند.");
        }
        var needsCategory = type is FinancialDocumentTypes.Expense
            or FinancialDocumentTypes.Income;
        if (needsCategory && input.FinanceCategoryId is null or <= 0)
            return Bad("دسته‌بندی سند هزینه/درآمد الزامی است.");
        if ((Trimmed(input.Reference)?.Length ?? 0) > 200)
            return Bad("مرجع سند حداکثر ۲۰۰ نویسه می‌تواند باشد.");
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("یادداشت سند حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        var documentDate = input.DocumentDate ?? DateTime.UtcNow;
        if (documentDate.Kind == DateTimeKind.Unspecified)
            documentDate = DateTime.SpecifyKind(documentDate, DateTimeKind.Utc);
        if (documentDate > DateTime.UtcNow.AddDays(1))
            return Bad("تاریخ سند مالی نمی‌تواند در آینده باشد.");
        documentDate = documentDate.ToUniversalTime();

        if (key is not null)
        {
            var replay = await db.FinancialDocuments.AsNoTracking()
                .SingleOrDefaultAsync(d => d.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.Type == type
                    && replay.TreasuryAccountId == input.TreasuryAccountId
                    ? new FinanceResult(FinanceStatus.Replayed,
                        Document: await LoadDocumentAsync(db, replay.Id, ct))
                    : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAccountsAsync(db,
                new[]
                {
                    input.TreasuryAccountId,
                    input.CounterTreasuryAccountId ?? input.TreasuryAccountId
                }, ct);
            db.ChangeTracker.Clear();
            if (key is not null)
            {
                var replay = await db.FinancialDocuments.AsNoTracking()
                    .SingleOrDefaultAsync(d => d.IdempotencyKey == key, ct);
                if (replay is not null)
                {
                    await tx.CommitAsync(ct);
                    return replay.Type == type
                        && replay.TreasuryAccountId == input.TreasuryAccountId
                        ? new FinanceResult(FinanceStatus.Replayed,
                            Document: await LoadDocumentAsync(
                                db, replay.Id, ct))
                        : Bad("این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                }
            }

            var account = await db.TreasuryAccounts
                .SingleOrDefaultAsync(a => a.Id == input.TreasuryAccountId, ct);
            if (account is null)
                return NotFound("حساب خزانه پیدا نشد.");
            if (!account.IsActive)
                return Conflict(
                    $"حساب خزانه‌ی «{account.Name}» غیرفعال است و سند تازه نمی‌گیرد.");
            TreasuryAccount? counter = null;
            if (type == FinancialDocumentTypes.Transfer)
            {
                counter = await db.TreasuryAccounts.SingleOrDefaultAsync(
                    a => a.Id == input.CounterTreasuryAccountId, ct);
                if (counter is null)
                    return NotFound("حساب مقصد انتقال پیدا نشد.");
                if (!counter.IsActive)
                    return Conflict(
                        $"حساب مقصد «{counter.Name}» غیرفعال است و انتقال به آن ممکن نیست.");
            }
            FinanceCategory? category = null;
            if (needsCategory)
            {
                category = await db.FinanceCategories.SingleOrDefaultAsync(
                    c => c.Id == input.FinanceCategoryId, ct);
                if (category is null)
                    return NotFound("دسته‌بندی مالی پیدا نشد.");
                var expectedKind = type == FinancialDocumentTypes.Expense
                    ? FinanceCategoryKinds.Expense
                    : FinanceCategoryKinds.Income;
                if (category.Kind != expectedKind)
                    return Bad(
                        $"دسته‌بندی انتخاب‌شده از نوع {FinanceCategoryKinds.Label(category.Kind)} است و برای سند {FinancialDocumentTypes.Label(type)} قابل استفاده نیست.");
                if (!category.IsActive)
                    return Conflict(
                        $"دسته‌بندی «{category.Name}» غیرفعال است و در سند تازه قابل انتخاب نیست.");
            }
            if (type == FinancialDocumentTypes.Opening)
            {
                var hasOpening = await db.FinancialDocuments.AnyAsync(
                    d => d.TreasuryAccountId == account.Id
                        && d.Type == FinancialDocumentTypes.Opening
                        && d.Status == FinancialDocumentStatuses.Finalized,
                    ct);
                if (hasOpening)
                    return Conflict(
                        $"برای حساب «{account.Name}» سند افتتاحیه‌ی نهایی وجود دارد؛ اصلاح آن با برگشت سند قبلی و ثبت افتتاحیه‌ی تازه است.");
                if (amount < 0 && !account.AllowNegativeBalance)
                    return Conflict(
                        $"افتتاحیه‌ی منفی برای حساب «{account.Name}» ممکن نیست؛ اول اجازه‌ی مانده‌ی منفی این حساب را روشن کنید.");
            }

            var document = new FinancialDocument
            {
                Type = type,
                Status = FinancialDocumentStatuses.Finalized,
                TreasuryAccountId = account.Id,
                CounterTreasuryAccountId = counter?.Id,
                FinanceCategoryId = category?.Id,
                Amount = amount,
                DocumentDate = documentDate,
                Reference = Trimmed(input.Reference),
                Notes = Trimmed(input.Notes),
                CreatedByUserId = actor?.UserId,
                CreatedAt = DateTime.UtcNow,
                IdempotencyKey = key
            };
            db.FinancialDocuments.Add(document);
            await db.SaveChangesAsync(ct);
            document.DocumentNumber =
                $"{FinancialDocumentTypes.NumberPrefix(type)}-{document.Id:D6}";
            await db.SaveChangesAsync(ct);

            var label = FinancialDocumentTypes.Label(type);
            string? entryError;
            switch (type)
            {
                case FinancialDocumentTypes.Opening:
                    (_, entryError) = await PostEntryAsync(db, account,
                        FinancialEntryTypes.Opening,
                        FinancialEntrySourceTypes.FinancialDocument,
                        document.Id, document.DocumentNumber, amount,
                        documentDate, $"سند افتتاحیه‌ی حساب {account.Name}",
                        ct, financialDocumentId: document.Id, actor: actor);
                    break;
                case FinancialDocumentTypes.Expense:
                    (_, entryError) = await PostEntryAsync(db, account,
                        FinancialEntryTypes.Expense,
                        FinancialEntrySourceTypes.FinancialDocument,
                        document.Id, document.DocumentNumber, -amount,
                        documentDate, $"هزینه‌ی {category!.Name}",
                        ct, financialDocumentId: document.Id,
                        financeCategoryId: category.Id, actor: actor);
                    break;
                case FinancialDocumentTypes.Income:
                    (_, entryError) = await PostEntryAsync(db, account,
                        FinancialEntryTypes.Income,
                        FinancialEntrySourceTypes.FinancialDocument,
                        document.Id, document.DocumentNumber, amount,
                        documentDate, $"درآمد متفرقه‌ی {category!.Name}",
                        ct, financialDocumentId: document.Id,
                        financeCategoryId: category.Id, actor: actor);
                    break;
                default: // Transfer
                    (_, entryError) = await PostEntryAsync(db, account,
                        FinancialEntryTypes.TransferOut,
                        FinancialEntrySourceTypes.FinancialDocument,
                        document.Id, document.DocumentNumber, -amount,
                        documentDate, $"انتقال به حساب {counter!.Name}",
                        ct, financialDocumentId: document.Id, actor: actor);
                    if (entryError is null)
                        (_, entryError) = await PostEntryAsync(db, counter,
                            FinancialEntryTypes.TransferIn,
                            FinancialEntrySourceTypes.FinancialDocument,
                            document.Id, document.DocumentNumber, amount,
                            documentDate, $"انتقال از حساب {account.Name}",
                            ct, financialDocumentId: document.Id,
                            actor: actor);
                    break;
            }
            if (entryError is not null)
                return Conflict(entryError);

            await AuditService.AppendAsync(db, actor,
                "finance.documents.create", "FinancialDocument",
                document.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    document.DocumentNumber, document.Type,
                    document.TreasuryAccountId,
                    document.CounterTreasuryAccountId,
                    document.FinanceCategoryId, document.Amount
                }), ct: ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return new FinanceResult(FinanceStatus.Created,
                Document: await LoadDocumentAsync(db, document.Id, ct));
        }
        catch (DbUpdateException) when (key is not null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.FinancialDocuments.AsNoTracking()
                .SingleOrDefaultAsync(d => d.IdempotencyKey == key, ct);
            if (replay is not null && replay.Type == type
                && replay.TreasuryAccountId == input.TreasuryAccountId)
                return new FinanceResult(FinanceStatus.Replayed,
                    Document: await LoadDocumentAsync(db, replay.Id, ct));
            throw;
        }
    }

    // برگشت سند مالی داخلی با سند برگشتی و ردیف‌های معکوس؛ سند اصلی حذف
    // نمی‌شود و وضعیتش «برگشت‌خورده» می‌شود. برگشت از قاعده‌ی مانده‌ی
    // منفی مستثناست و روی حساب غیرفعال هم ثبت می‌شود.
    public static async Task<FinanceResult> ReverseDocumentAsync(
        HasebDbContext db, int documentId, string? reason,
        string? idempotencyKey,
        CancellationToken ct = default, ActorContext? actor = null)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            idempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reversalReason = Trimmed(reason);
        if (reversalReason is null)
            return Bad("دلیل برگشت سند مالی الزامی است.");
        if (reversalReason.Length > 500)
            return Bad("دلیل برگشت سند مالی حداکثر ۵۰۰ نویسه می‌تواند باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.FinancialDocuments.AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (existing is null)
            return NotFound("سند مالی پیدا نشد.");
        await LockAccountsAsync(db,
            new[]
            {
                existing.TreasuryAccountId,
                existing.CounterTreasuryAccountId
                    ?? existing.TreasuryAccountId
            }, ct);
        db.ChangeTracker.Clear();
        var document = await db.FinancialDocuments
            .Include(d => d.Entries)
            .SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null)
            return NotFound("سند مالی پیدا نشد.");
        if (document.Type == FinancialDocumentTypes.Reversal)
            return Conflict(
                $"سند {document.DocumentNumber} خودش سند برگشتی است و برگشت نمی‌خورد.");
        if (document.Status == FinancialDocumentStatuses.Reversed)
        {
            if (key is not null && document.ReversedByDocumentId is not null)
            {
                var reversal = await db.FinancialDocuments.AsNoTracking()
                    .SingleOrDefaultAsync(
                        d => d.Id == document.ReversedByDocumentId
                            && d.IdempotencyKey == key, ct);
                if (reversal is not null)
                {
                    await tx.CommitAsync(ct);
                    db.ChangeTracker.Clear();
                    return new FinanceResult(FinanceStatus.Replayed,
                        Document: await LoadDocumentAsync(db, reversal.Id, ct));
                }
            }
            return Conflict(
                $"سند {document.DocumentNumber} قبلاً برگشت خورده است و برگشت دوباره‌ی آن ممکن نیست.");
        }

        var reversalDocument = new FinancialDocument
        {
            Type = FinancialDocumentTypes.Reversal,
            Status = FinancialDocumentStatuses.Finalized,
            TreasuryAccountId = document.TreasuryAccountId,
            CounterTreasuryAccountId = document.CounterTreasuryAccountId,
            FinanceCategoryId = document.FinanceCategoryId,
            Amount = document.Amount,
            DocumentDate = DateTime.UtcNow,
            Reference = document.Reference,
            ReversesDocumentId = document.Id,
            ReversalReason = reversalReason,
            CreatedByUserId = actor?.UserId,
            CreatedAt = DateTime.UtcNow,
            IdempotencyKey = key
        };
        db.FinancialDocuments.Add(reversalDocument);
        await db.SaveChangesAsync(ct);
        reversalDocument.DocumentNumber = $"REV-{reversalDocument.Id:D6}";
        await db.SaveChangesAsync(ct);

        foreach (var entry in document.Entries.OrderBy(e => e.Id).ToList())
        {
            var account = await db.TreasuryAccounts
                .SingleAsync(a => a.Id == entry.TreasuryAccountId, ct);
            var (_, entryError) = await PostEntryAsync(db, account,
                FinancialEntryTypes.ReversalOf(entry.EntryType),
                FinancialEntrySourceTypes.FinancialDocument,
                reversalDocument.Id, reversalDocument.DocumentNumber,
                -entry.Amount, reversalDocument.DocumentDate,
                $"برگشت سند {document.DocumentNumber}",
                ct, financialDocumentId: reversalDocument.Id,
                financeCategoryId: entry.FinanceCategoryId,
                reversalOfEntryId: entry.Id, actor: actor,
                allowNegativeOverride: true);
            if (entryError is not null)
                return Conflict(entryError);
        }

        document.Status = FinancialDocumentStatuses.Reversed;
        document.ReversedByDocumentId = reversalDocument.Id;
        document.ReversedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor,
            "finance.documents.reverse", "FinancialDocument",
            document.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                documentNumber = document.DocumentNumber,
                reversalDocumentNumber = reversalDocument.DocumentNumber,
                document.Type, document.Amount
            }),
            reason: reversalReason, ct: ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new FinanceResult(FinanceStatus.Ok,
            Document: await LoadDocumentAsync(db, reversalDocument.Id, ct));
    }
}
