using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز A مالی و گزارش‌ها: حساب صندوق/بانک و حساب پیش‌فرض،
// دسته‌بندی، اسناد افتتاحیه/هزینه/درآمد/انتقال/برگشتی، دفتر
// فقط‌افزودنی با آشتی مانده، اتصال دریافت مشتری و پرداخت تأمین‌کننده
// به حساب خزانه، ضدتکرار و ماتریس نقش‌های مالی (سند طراحی
// docs/design/finance-reports-fa.md). بررسی ۴۰۱/۴۰۳ واقعی endpointها
// در بررسی زمان اجرا با PostgreSQL انجام می‌شود.
public class FinancePhaseATests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;

    private static readonly ActorContext FinanceManager = new(
        9, "finance.manager", "مدیر مالی", new[] { "finance-manager" },
        new[]
        {
            "finance.accounts.view", "finance.accounts.manage",
            "finance.entries.view", "finance.documents.view",
            "finance.documents.create", "finance.documents.reverse",
            "payments.create", "payments.reverse",
            "supplier-payments.create", "supplier-payments.reverse"
        });

    public FinancePhaseATests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<HasebDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new HasebDbContext(options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private async Task<TreasuryAccount> DefaultAccountAsync() =>
        await _db.TreasuryAccounts.AsNoTracking()
            .SingleAsync(a => a.IsDefault);

    private async Task<FinanceCategory> CategoryAsync(string kind, string name) =>
        await _db.FinanceCategories.AsNoTracking()
            .SingleAsync(c => c.Kind == kind && c.Name == name);

    private async Task<TreasuryAccount> CreateBankAsync(
        string code = "BANK-1", bool allowNegative = false)
    {
        var result = await FinanceService.CreateAccountAsync(_db,
            new TreasuryAccountRequest(code, "حساب بانکی نمونه",
                TreasuryAccountTypes.Bank, BankName: "بانک نمونه",
                AccountNumber: "1234567890", Iban: "IR123456789012345678901234",
                CardNumber: "6037991234567890",
                AllowNegativeBalance: allowNegative),
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Created, result.Status);
        return result.Account!;
    }

    private async Task<FinanceResult> DocumentAsync(
        string type, int accountId, decimal amount,
        int? counterId = null, int? categoryId = null, string? key = null) =>
        await FinanceService.CreateDocumentAsync(_db,
            new FinancialDocumentRequest(type, accountId, amount,
                counterId, categoryId, IdempotencyKey: key),
            actor: FinanceManager);

    private async Task AssertReconciledAsync()
    {
        var items = await FinanceService.AccountsWithBalancesAsync(_db);
        Assert.All(items, item => Assert.True(item.Reconciled,
            $"مانده‌ی حساب {item.Account.Code} با دفتر آشتی نمی‌کند."));
    }

    [Fact]
    public async Task Seed_DefaultCashAccountCategoriesAndRoleMatrix()
    {
        var account = await DefaultAccountAsync();
        Assert.Equal("CASH-MAIN", account.Code);
        Assert.Equal(TreasuryAccountTypes.Cash, account.Type);
        Assert.True(account.IsActive);
        Assert.True(account.AllowNegativeBalance);
        Assert.Equal(10, await _db.FinanceCategories.CountAsync());
        Assert.Equal(0m, await FinanceService.BalanceAsync(_db, account.Id));

        // کاتالوگ دسترسی‌ها: ۸۱ قبلی + ۶ مالی = ۸۷.
        Assert.Equal(145, AuthSeed.PermissionCodes.Count);
        var roleCodes = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permissionCodes = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        string[] PermissionsOf(string roleCode) => AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == roleCode)
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();

        var manager = PermissionsOf("finance-manager");
        Assert.Contains("finance.accounts.manage", manager);
        Assert.Contains("finance.documents.reverse", manager);

        var operatorPermissions = PermissionsOf("finance-operator");
        Assert.Contains("finance.documents.create", operatorPermissions);
        Assert.DoesNotContain("finance.accounts.manage", operatorPermissions);
        Assert.DoesNotContain("finance.documents.reverse", operatorPermissions);

        var viewer = PermissionsOf("finance-viewer");
        Assert.Contains("finance.entries.view", viewer);
        Assert.DoesNotContain("finance.documents.create", viewer);
        Assert.DoesNotContain("payments.create", viewer);
    }

    [Fact]
    public async Task Account_CreateMaskDuplicateAndIdempotentReplay()
    {
        var bank = await CreateBankAsync();
        Assert.Equal("****7890", FinanceService.Mask(bank.AccountNumber));
        Assert.Equal("****1234", FinanceService.Mask(bank.Iban));
        Assert.Equal("****7890", FinanceService.Mask(bank.CardNumber));
        Assert.Null(FinanceService.Mask(null));

        var duplicate = await FinanceService.CreateAccountAsync(_db,
            new TreasuryAccountRequest("BANK-1", "تکراری",
                TreasuryAccountTypes.Bank), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, duplicate.Status);

        var first = await FinanceService.CreateAccountAsync(_db,
            new TreasuryAccountRequest("CASH-2", "صندوق دوم",
                TreasuryAccountTypes.Cash, IdempotencyKey: "acc-key-1"),
            actor: FinanceManager);
        var replay = await FinanceService.CreateAccountAsync(_db,
            new TreasuryAccountRequest("CASH-2", "صندوق دوم",
                TreasuryAccountTypes.Cash, IdempotencyKey: "acc-key-1"),
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Created, first.Status);
        Assert.Equal(FinanceStatus.Replayed, replay.Status);
        Assert.Equal(first.Account!.Id, replay.Account!.Id);
        Assert.Equal(3, await _db.TreasuryAccounts.CountAsync());
    }

    [Fact]
    public async Task Documents_OpeningExpenseIncomeTransferAndBalances()
    {
        var bank = await CreateBankAsync();
        var cash = await DefaultAccountAsync();
        var rent = await CategoryAsync(FinanceCategoryKinds.Expense, "اجاره");
        var otherIncome = await CategoryAsync(
            FinanceCategoryKinds.Income, "درآمد متفرقه");

        var opening = await DocumentAsync(
            FinancialDocumentTypes.Opening, bank.Id, 1_000_000, key: "opn-1");
        Assert.Equal(FinanceStatus.Created, opening.Status);
        Assert.StartsWith("OPN-", opening.Document!.DocumentNumber);
        Assert.Equal(1_000_000m,
            await FinanceService.BalanceAsync(_db, bank.Id));

        // افتتاحیه‌ی دوم برای همان حساب ممنوع است.
        var secondOpening = await DocumentAsync(
            FinancialDocumentTypes.Opening, bank.Id, 5);
        Assert.Equal(FinanceStatus.Conflict, secondOpening.Status);

        var expense = await DocumentAsync(FinancialDocumentTypes.Expense,
            bank.Id, 200_000, categoryId: rent.Id, key: "exp-1");
        Assert.Equal(FinanceStatus.Created, expense.Status);
        Assert.Equal(800_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        // تکرار با همان کلید سند و ردیف دوم نمی‌سازد.
        var replay = await DocumentAsync(FinancialDocumentTypes.Expense,
            bank.Id, 200_000, categoryId: rent.Id, key: "exp-1");
        Assert.Equal(FinanceStatus.Replayed, replay.Status);
        Assert.Equal(expense.Document!.Id, replay.Document!.Id);
        Assert.Equal(800_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        // هزینه‌ی بیشتر از موجودی حساب بدون اجازه‌ی منفی رد می‌شود و
        // هیچ سند/ردیفی نمی‌ماند.
        var entriesBefore = await _db.FinancialEntries.CountAsync();
        var tooBig = await DocumentAsync(FinancialDocumentTypes.Expense,
            bank.Id, 900_000, categoryId: rent.Id);
        Assert.Equal(FinanceStatus.Conflict, tooBig.Status);
        Assert.Equal(entriesBefore, await _db.FinancialEntries.CountAsync());
        Assert.Equal(800_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        // دسته‌ی درآمد روی سند هزینه قابل استفاده نیست.
        var wrongKind = await DocumentAsync(FinancialDocumentTypes.Expense,
            bank.Id, 1000, categoryId: otherIncome.Id);
        Assert.Equal(FinanceStatus.BadRequest, wrongKind.Status);

        var income = await DocumentAsync(FinancialDocumentTypes.Income,
            bank.Id, 50_000, categoryId: otherIncome.Id);
        Assert.Equal(FinanceStatus.Created, income.Status);
        Assert.Equal(850_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        // انتقال دو ردیف هم‌مبلغ می‌سازد و جمع کل خزانه ثابت می‌ماند.
        var transfer = await DocumentAsync(FinancialDocumentTypes.Transfer,
            bank.Id, 300_000, counterId: cash.Id);
        Assert.Equal(FinanceStatus.Created, transfer.Status);
        Assert.Equal(2, transfer.Document!.Entries.Count);
        Assert.Equal(550_000m, await FinanceService.BalanceAsync(_db, bank.Id));
        Assert.Equal(300_000m, await FinanceService.BalanceAsync(_db, cash.Id));

        var sameAccount = await DocumentAsync(
            FinancialDocumentTypes.Transfer, bank.Id, 1000,
            counterId: bank.Id);
        Assert.Equal(FinanceStatus.BadRequest, sameAccount.Status);

        await AssertReconciledAsync();
    }

    [Fact]
    public async Task Documents_ReversalRestoresBalanceAndKeepsHistory()
    {
        var bank = await CreateBankAsync();
        var rent = await CategoryAsync(FinanceCategoryKinds.Expense, "اجاره");
        await DocumentAsync(FinancialDocumentTypes.Opening, bank.Id, 500_000);
        var expense = await DocumentAsync(FinancialDocumentTypes.Expense,
            bank.Id, 120_000, categoryId: rent.Id);
        Assert.Equal(380_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        var noReason = await FinanceService.ReverseDocumentAsync(
            _db, expense.Document!.Id, " ", null, actor: FinanceManager);
        Assert.Equal(FinanceStatus.BadRequest, noReason.Status);

        var reversal = await FinanceService.ReverseDocumentAsync(
            _db, expense.Document.Id, "مبلغ اشتباه ثبت شده بود", "rev-1",
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, reversal.Status);
        Assert.Equal(FinancialDocumentTypes.Reversal, reversal.Document!.Type);
        Assert.StartsWith("REV-", reversal.Document.DocumentNumber);
        Assert.Equal(500_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        var original = await FinanceService.LoadDocumentAsync(
            _db, expense.Document.Id);
        Assert.Equal(FinancialDocumentStatuses.Reversed, original!.Status);
        Assert.Equal(reversal.Document.Id, original.ReversedByDocumentId);
        // سابقه‌ی هر دو سند و ردیف‌هایشان در دفتر مانده است.
        Assert.Equal(3, await _db.FinancialEntries.CountAsync());

        // تکرار برگشت با همان کلید همان سند برگشتی را برمی‌گرداند.
        var replay = await FinanceService.ReverseDocumentAsync(
            _db, expense.Document.Id, "مبلغ اشتباه ثبت شده بود", "rev-1",
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Replayed, replay.Status);
        Assert.Equal(reversal.Document.Id, replay.Document!.Id);
        Assert.Equal(3, await _db.FinancialEntries.CountAsync());

        // برگشت دوباره با کلید دیگر و برگشت خود سند برگشتی ممنوع است.
        var again = await FinanceService.ReverseDocumentAsync(
            _db, expense.Document.Id, "دوباره", "rev-2",
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, again.Status);
        var reverseReversal = await FinanceService.ReverseDocumentAsync(
            _db, reversal.Document.Id, "برگشت برگشت", null,
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, reverseReversal.Status);

        await AssertReconciledAsync();
    }

    [Fact]
    public async Task Account_DefaultDeactivateAndInactiveRules()
    {
        var bank = await CreateBankAsync();
        var cash = await DefaultAccountAsync();

        // حساب پیش‌فرض غیرفعال نمی‌شود.
        var deactivateDefault = await FinanceService.SetAccountActiveAsync(
            _db, cash.Id, false, actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, deactivateDefault.Status);

        var setDefault = await FinanceService.SetDefaultAccountAsync(
            _db, bank.Id, actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, setDefault.Status);
        Assert.True(setDefault.Account!.IsDefault);
        Assert.False((await _db.TreasuryAccounts.AsNoTracking()
            .SingleAsync(a => a.Id == cash.Id)).IsDefault);
        Assert.Equal(1, await _db.TreasuryAccounts.CountAsync(a => a.IsDefault));

        // حالا صندوق قبلی غیرفعال می‌شود و سند تازه نمی‌گیرد.
        var deactivate = await FinanceService.SetAccountActiveAsync(
            _db, cash.Id, false, actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, deactivate.Status);
        var rent = await CategoryAsync(FinanceCategoryKinds.Expense, "اجاره");
        var onInactive = await DocumentAsync(FinancialDocumentTypes.Expense,
            cash.Id, 1000, categoryId: rent.Id);
        Assert.Equal(FinanceStatus.Conflict, onInactive.Status);

        // حساب غیرفعال پیش‌فرض نمی‌شود.
        var defaultInactive = await FinanceService.SetDefaultAccountAsync(
            _db, cash.Id, actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, defaultInactive.Status);
    }

    [Fact]
    public async Task CustomerReceipt_PostsEntryToDefaultAndExplicitAccount()
    {
        var bank = await CreateBankAsync();
        var cash = await DefaultAccountAsync();
        var customer = (await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-1", "فروشگاه نمونه"))).Customer!;

        var receipt = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 250_000,
                PaymentMethods.Card, IdempotencyKey: "pay-1"),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Created, receipt.Status);
        Assert.Equal(cash.Id, receipt.Payment!.TreasuryAccountId);
        Assert.Equal(250_000m, await FinanceService.BalanceAsync(_db, cash.Id));

        // تکرار دریافت ردیف دوم نمی‌سازد.
        var replay = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 250_000,
                PaymentMethods.Card, IdempotencyKey: "pay-1"),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Replayed, replay.Status);
        Assert.Equal(250_000m, await FinanceService.BalanceAsync(_db, cash.Id));

        var explicitReceipt = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 100_000,
                PaymentMethods.Transfer, TreasuryAccountId: bank.Id),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Created, explicitReceipt.Status);
        Assert.Equal(bank.Id, explicitReceipt.Payment!.TreasuryAccountId);
        Assert.Equal(100_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        // برگشت دریافت ردیف معکوس روی همان حساب می‌سازد.
        var reversed = await FulfillmentService.ReversePaymentAsync(_db,
            receipt.Payment.Id,
            new ReversePaymentRequest("دریافت اشتباه", "pay-rev-1"),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Ok, reversed.Status);
        Assert.Equal(0m, await FinanceService.BalanceAsync(_db, cash.Id));
        var entries = await _db.FinancialEntries.AsNoTracking()
            .Where(e => e.TreasuryAccountId == cash.Id)
            .OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(2, entries.Count);
        Assert.Equal(FinancialEntryTypes.CustomerReceipt, entries[0].EntryType);
        Assert.Equal(FinancialEntryTypes.CustomerReceiptReversal,
            entries[1].EntryType);
        Assert.Equal(entries[0].Id, entries[1].ReversalOfEntryId);
        Assert.Equal(0m, entries[1].BalanceAfter);

        await AssertReconciledAsync();
    }

    [Fact]
    public async Task SupplierPayment_InsufficientBalanceRejectedThenReversal()
    {
        var bank = await CreateBankAsync();
        await DocumentAsync(FinancialDocumentTypes.Opening, bank.Id, 400_000);
        var supplier = (await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest("S-1", "پخش نمونه"), 30)).Supplier!;

        // پرداخت بیشتر از موجودی بانک (بدون اجازه‌ی منفی) کل سند را
        // برمی‌گرداند؛ نه پرداخت می‌ماند نه ردیف دفتر.
        var tooBig = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 450_000,
                PaymentMethods.Transfer, TreasuryAccountId: bank.Id),
            actor: FinanceManager);
        Assert.Equal(PurchasingStatus.Conflict, tooBig.Status);
        Assert.Equal(0, await _db.SupplierPayments.CountAsync());
        Assert.Equal(400_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        var payment = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 150_000,
                PaymentMethods.Transfer, TreasuryAccountId: bank.Id,
                IdempotencyKey: "spay-1"),
            actor: FinanceManager);
        Assert.Equal(PurchasingStatus.Created, payment.Status);
        Assert.Equal(bank.Id, payment.Payment!.TreasuryAccountId);
        Assert.Equal(250_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        var replay = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 150_000,
                PaymentMethods.Transfer, TreasuryAccountId: bank.Id,
                IdempotencyKey: "spay-1"),
            actor: FinanceManager);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        Assert.Equal(250_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        var reversed = await SupplierFinanceService.ReversePaymentAsync(
            _db, payment.Payment.Id, "پرداخت اشتباه", "spay-rev-1",
            actor: FinanceManager);
        Assert.Equal(PurchasingStatus.Ok, reversed.Status);
        Assert.Equal(400_000m, await FinanceService.BalanceAsync(_db, bank.Id));

        await AssertReconciledAsync();
    }

    [Fact]
    public async Task Category_CreateDuplicateAndInactiveNotUsable()
    {
        var created = await FinanceService.CreateCategoryAsync(_db,
            new FinanceCategoryRequest(FinanceCategoryKinds.Expense,
                "تبلیغات", "cat-1"), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Created, created.Status);
        var duplicate = await FinanceService.CreateCategoryAsync(_db,
            new FinanceCategoryRequest(FinanceCategoryKinds.Expense,
                "تبلیغات"), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, duplicate.Status);

        var bank = await CreateBankAsync();
        await DocumentAsync(FinancialDocumentTypes.Opening, bank.Id, 100_000);
        await FinanceService.UpdateCategoryAsync(_db, created.Category!.Id,
            new UpdateFinanceCategoryRequest(IsActive: false),
            actor: FinanceManager);
        var onInactive = await DocumentAsync(FinancialDocumentTypes.Expense,
            bank.Id, 1000, categoryId: created.Category.Id);
        Assert.Equal(FinanceStatus.Conflict, onInactive.Status);
    }
}
