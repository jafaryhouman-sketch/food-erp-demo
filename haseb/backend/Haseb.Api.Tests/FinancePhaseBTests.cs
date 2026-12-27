using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز B مالی و گزارش‌ها: چرخه‌ی عمر چک دریافتی/پرداختی (ردیف
// دفتر فقط هنگام وصول/پاس‌شدن، برگشت چک با برگرداندن طلب/بدهی و
// تخصیص‌ها) و گزارش‌های بخش ۵ سند طراحی با عددهای معلومِ کاشته‌شده تا
// فرمول سن بدهی/طلب، فروش و سود ناخالص، خرید، گردش نقدی، ارزش انبار و
// خلاصه‌ی مالیات دقیق اثبات شود. بررسی ۴۰۱/۴۰۳ واقعی endpointها در
// بررسی زمان اجرا با PostgreSQL انجام می‌شود.
public class FinancePhaseBTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private int _sequence;

    private static readonly ActorContext FinanceManager = new(
        9, "finance.manager", "مدیر مالی", new[] { "finance-manager" },
        new[]
        {
            "finance.accounts.view", "finance.accounts.manage",
            "finance.entries.view", "finance.documents.view",
            "finance.documents.create", "finance.documents.reverse",
            "finance.cheques.view", "finance.cheques.manage",
            "finance.reports.view",
            "payments.create", "payments.reverse",
            "supplier-payments.create", "supplier-payments.reverse"
        });

    public FinancePhaseBTests()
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

    private async Task<Customer> CustomerAsync(string code = "C-1") =>
        (await CustomerService.CreateAsync(_db,
            new CustomerRequest(code, "فروشگاه نمونه"))).Customer!;

    private async Task<Supplier> SupplierAsync(string code = "S-1") =>
        (await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest(code, "پخش نمونه"), 30)).Supplier!;

    private async Task<TreasuryAccount> BankAsync(
        string code = "BANK-1", bool allowNegative = false)
    {
        var result = await FinanceService.CreateAccountAsync(_db,
            new TreasuryAccountRequest(code, "حساب بانکی نمونه",
                TreasuryAccountTypes.Bank, BankName: "بانک نمونه",
                AllowNegativeBalance: allowNegative),
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Created, result.Status);
        return result.Account!;
    }

    private async Task<Warehouse> WarehouseAsync(int branchId)
    {
        var warehouse = new Warehouse
        {
            BranchId = branchId, Code = $"WH-{++_sequence}",
            Name = "انبار اصلی", Type = WarehouseTypes.Main
        };
        _db.Warehouses.Add(warehouse);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return warehouse;
    }

    private async Task<Product> ProductAsync()
    {
        var product = new Product
        {
            Code = $"P-{++_sequence}", Name = "کالای نمونه", Unit = "عدد",
            Price = 100
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return product;
    }

    // فاکتور فروش کاشته‌شده با سفارش/تحویل/ردیف/بچ برای گزارش و چک.
    private async Task<SalesInvoice> SalesInvoiceAsync(
        Customer customer, Warehouse warehouse, Product product,
        DateTime issuedAt, DateTime dueDate, decimal quantity,
        decimal subtotal, decimal lineDiscount, decimal tax,
        decimal? batchUnitCost)
    {
        var grand = subtotal - lineDiscount + tax;
        var order = new SalesOrder
        {
            OrderNumber = $"SO-T{++_sequence}", CustomerId = customer.Id,
            WarehouseId = warehouse.Id, Status = SalesOrderStatuses.Delivered,
            Subtotal = subtotal, LineDiscountTotal = lineDiscount,
            TaxTotal = tax, GrandTotal = grand,
            Lines =
            [
                new SalesOrderLine
                {
                    ProductId = product.Id, Quantity = quantity,
                    Unit = product.Unit, BaseQuantity = quantity,
                    UnitPrice = quantity == 0 ? 0 : subtotal / quantity,
                    LineSubtotal = subtotal,
                    LineDiscountAmount = lineDiscount,
                    LineTaxAmount = tax, LineTotal = grand
                }
            ]
        };
        _db.SalesOrders.Add(order);
        await _db.SaveChangesAsync();
        var batch = new StockBatch
        {
            ProductId = product.Id, BatchCode = $"B-{_sequence}",
            UnitCost = batchUnitCost
        };
        _db.StockBatches.Add(batch);
        await _db.SaveChangesAsync();
        var delivery = new SalesDelivery
        {
            DeliveryNumber = $"DLV-T{_sequence}", SalesOrderId = order.Id,
            CustomerId = customer.Id, DeliveredAt = issuedAt,
            Lines =
            [
                new SalesDeliveryLine
                {
                    SalesOrderLineId = order.Lines[0].Id,
                    ProductId = product.Id, StockBatchId = batch.Id,
                    Quantity = quantity
                }
            ]
        };
        _db.SalesDeliveries.Add(delivery);
        await _db.SaveChangesAsync();
        var invoice = new SalesInvoice
        {
            InvoiceNumber = $"INV-T{_sequence}", CustomerId = customer.Id,
            SalesOrderId = order.Id, SalesDeliveryId = delivery.Id,
            IssuedAt = issuedAt, DueDate = dueDate, PaymentTermsDays = 30,
            Subtotal = subtotal, LineDiscountTotal = lineDiscount,
            TaxTotal = tax, GrandTotal = grand,
            Lines =
            [
                new SalesInvoiceLine
                {
                    SalesOrderLineId = order.Lines[0].Id,
                    ProductId = product.Id, Quantity = quantity,
                    UnitPrice = quantity == 0 ? 0 : subtotal / quantity,
                    LineSubtotal = subtotal,
                    LineDiscountAmount = lineDiscount,
                    LineTaxAmount = tax, LineTotal = grand
                }
            ]
        };
        _db.SalesInvoices.Add(invoice);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return invoice;
    }

    private async Task<PurchaseInvoice> PurchaseInvoiceAsync(
        Supplier supplier, Product product, DateOnly issueDate,
        DateOnly dueDate, decimal quantity, decimal subtotal,
        decimal discount, decimal tax, string documentType =
            PurchaseInvoiceDocumentTypes.Invoice)
    {
        var grand = subtotal - discount + tax;
        var invoice = new PurchaseInvoice
        {
            InvoiceNumber = $"PI-T{++_sequence}",
            DocumentType = documentType, SupplierId = supplier.Id,
            SupplierInvoiceNumber = $"SUP-{_sequence}",
            IssueDate = issueDate, DueDate = dueDate, PaymentTermsDays = 30,
            Status = PurchaseInvoiceStatuses.Finalized,
            Subtotal = subtotal, DiscountTotal = discount,
            TaxTotal = tax, GrandTotal = grand,
            Lines =
            [
                new PurchaseInvoiceLine
                {
                    ProductId = product.Id, Quantity = quantity,
                    Unit = product.Unit, BaseQuantity = quantity,
                    UnitCost = quantity == 0 ? 0 : subtotal / quantity,
                    BaseUnitCost = quantity == 0 ? 0 : subtotal / quantity,
                    LineSubtotal = subtotal,
                    LineDiscountAmount = discount,
                    LineTaxAmount = tax, LineTotal = grand
                }
            ]
        };
        _db.PurchaseInvoices.Add(invoice);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return invoice;
    }

    [Fact]
    public void Seed_PermissionsAndRoleMatrix()
    {
        // کاتالوگ دسترسی‌ها: ۸۷ قبلی + ۳ فاز B + ۲ فاز C = ۹۲.
        Assert.Equal(145, AuthSeed.PermissionCodes.Count);
        var roleCodes = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permissionCodes = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        string[] PermissionsOf(string roleCode) => AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == roleCode)
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();

        var manager = PermissionsOf("finance-manager");
        Assert.Contains("finance.cheques.manage", manager);
        Assert.Contains("finance.reports.view", manager);

        var operatorPermissions = PermissionsOf("finance-operator");
        Assert.Contains("finance.cheques.manage", operatorPermissions);
        Assert.DoesNotContain("finance.reports.view", operatorPermissions);

        var viewer = PermissionsOf("finance-viewer");
        Assert.Contains("finance.cheques.view", viewer);
        Assert.Contains("finance.reports.view", viewer);
        Assert.DoesNotContain("finance.cheques.manage", viewer);
    }

    [Fact]
    public async Task ReceivedCheque_LifecyclePostsEntryOnlyOnClear()
    {
        var bank = await BankAsync();
        var customer = await CustomerAsync();
        var warehouse = await WarehouseAsync(customer.BranchId);
        var product = await ProductAsync();
        var invoice = await SalesInvoiceAsync(customer, warehouse, product,
            DateTime.UtcNow.AddDays(-5), DateTime.UtcNow.AddDays(25),
            10, 1_000_000, 0, 0, 50_000);

        var receipt = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 600_000,
                PaymentMethods.Cheque,
                Allocations: [new PaymentAllocationRequest(invoice.Id, 600_000)],
                IdempotencyKey: "chq-pay-1",
                Cheque: new ChequeDetails("123456", "بانک نمونه",
                    DateOnly.FromDateTime(DateTime.UtcNow.AddDays(20)))),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Created, receipt.Status);
        Assert.Null(receipt.Payment!.TreasuryAccountId);
        // تخصیص اثر دارد ولی هیچ ردیف دفتر نقدی ساخته نشده است.
        Assert.Equal(0, await _db.FinancialEntries.CountAsync());
        var summary = await FulfillmentService.SummarizeInvoiceAsync(
            _db, await FulfillmentService.LoadInvoiceAsync(_db, invoice.Id)
                ?? invoice);
        Assert.Equal(400_000m, summary.AmountRemaining);
        var cheque = await _db.Cheques.AsNoTracking().SingleAsync();
        Assert.Equal(ChequeStatuses.Received, cheque.Status);

        // وصول پیش از واگذاری و برگشت مستقیم سند هر دو بسته‌اند.
        var earlyClear = await ChequeService.ClearAsync(_db, cheque.Id,
            new ChequeTransitionRequest(bank.Id), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, earlyClear.Status);
        var directReverse = await FulfillmentService.ReversePaymentAsync(
            _db, receipt.Payment.Id,
            new ReversePaymentRequest("اشتباه"), actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Conflict, directReverse.Status);

        var deposited = await ChequeService.DepositAsync(_db, cheque.Id,
            new ChequeTransitionRequest(bank.Id,
                IdempotencyKey: "dep-1"), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, deposited.Status);
        Assert.Equal(0, await _db.FinancialEntries.CountAsync());
        var depositReplay = await ChequeService.DepositAsync(_db, cheque.Id,
            new ChequeTransitionRequest(bank.Id,
                IdempotencyKey: "dep-1"), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Replayed, depositReplay.Status);

        var cleared = await ChequeService.ClearAsync(_db, cheque.Id,
            new ChequeTransitionRequest(IdempotencyKey: "clr-1"),
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, cleared.Status);
        Assert.Equal(ChequeStatuses.Cleared, cleared.Cheque!.Status);
        Assert.Equal(bank.Id, cleared.Cheque.TreasuryAccountId);
        Assert.Equal(600_000m, await FinanceService.BalanceAsync(_db, bank.Id));
        var entry = await _db.FinancialEntries.AsNoTracking().SingleAsync();
        Assert.Equal(FinancialEntryTypes.CustomerReceipt, entry.EntryType);
        Assert.Equal(600_000m, entry.Amount);

        var clearReplay = await ChequeService.ClearAsync(_db, cheque.Id,
            new ChequeTransitionRequest(IdempotencyKey: "clr-1"),
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Replayed, clearReplay.Status);
        Assert.Equal(1, await _db.FinancialEntries.CountAsync());

        // چک وصول‌شده برگشت نمی‌خورد؛ اصلاح با برگشت سند دریافت است.
        var bounce = await ChequeService.BounceAsync(_db, cheque.Id,
            new ChequeTransitionRequest(Reason: "کسری موجودی"),
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, bounce.Status);

        var reversed = await FulfillmentService.ReversePaymentAsync(_db,
            receipt.Payment.Id,
            new ReversePaymentRequest("وصول اشتباه ثبت شده بود"),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Ok, reversed.Status);
        Assert.Equal(0m, await FinanceService.BalanceAsync(_db, bank.Id));
        var after = await _db.Cheques.AsNoTracking().SingleAsync();
        Assert.Equal(ChequeStatuses.Reversed, after.Status);
        var summaryAfter = await FulfillmentService.SummarizeInvoiceAsync(
            _db, invoice);
        Assert.Equal(1_000_000m, summaryAfter.AmountRemaining);
    }

    [Fact]
    public async Task ReceivedCheque_BounceRestoresReceivableWithoutEntry()
    {
        var customer = await CustomerAsync();
        var warehouse = await WarehouseAsync(customer.BranchId);
        var product = await ProductAsync();
        var invoice = await SalesInvoiceAsync(customer, warehouse, product,
            DateTime.UtcNow.AddDays(-40), DateTime.UtcNow.AddDays(-10),
            5, 500_000, 0, 0, 50_000);

        var receipt = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 500_000,
                PaymentMethods.Cheque,
                Allocations: [new PaymentAllocationRequest(invoice.Id, 500_000)],
                Cheque: new ChequeDetails("777", "بانک نمونه",
                    DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)))),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Created, receipt.Status);
        Assert.Equal(0m, (await FulfillmentService.SummarizeInvoiceAsync(
            _db, invoice)).AmountRemaining);

        // چک تکراری فعال از همان مشتری/بانک/شماره رد می‌شود.
        var duplicate = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 100_000,
                PaymentMethods.Cheque,
                Cheque: new ChequeDetails("777", "بانک نمونه",
                    DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)))),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Conflict, duplicate.Status);
        Assert.Equal(1, await _db.CustomerPayments.CountAsync());

        var cheque = await _db.Cheques.AsNoTracking().SingleAsync();
        var bounced = await ChequeService.BounceAsync(_db, cheque.Id,
            new ChequeTransitionRequest(Reason: "کسری موجودی",
                IdempotencyKey: "bnc-1"), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, bounced.Status);
        Assert.Equal(ChequeStatuses.Bounced, bounced.Cheque!.Status);
        // طلب و تخصیص برگشت و هیچ ردیف دفتری ساخته نشد.
        Assert.Equal(500_000m, (await FulfillmentService
            .SummarizeInvoiceAsync(_db, invoice)).AmountRemaining);
        Assert.Equal(0, await _db.FinancialEntries.CountAsync());
        var payment = await _db.CustomerPayments.AsNoTracking().SingleAsync();
        Assert.True(payment.IsReversed);
        Assert.Contains("چک برگشتی", payment.ReversalReason);

        var replay = await ChequeService.BounceAsync(_db, cheque.Id,
            new ChequeTransitionRequest(Reason: "کسری موجودی",
                IdempotencyKey: "bnc-1"), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Replayed, replay.Status);
    }

    [Fact]
    public async Task IssuedCheque_ClearRespectsBalanceAndBounceRestoresPayable()
    {
        var bank = await BankAsync();
        var supplier = await SupplierAsync();
        var product = await ProductAsync();
        var invoice = await PurchaseInvoiceAsync(supplier, product,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-10)),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(20)),
            8, 800_000, 0, 0);

        var payment = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 800_000,
                PaymentMethods.Cheque,
                Allocations: [new SupplierPaymentAllocationRequest(
                    invoice.Id, 800_000)],
                Cheque: new ChequeDetails("9001", "بانک نمونه",
                    DateOnly.FromDateTime(DateTime.UtcNow.AddDays(15)))),
            actor: FinanceManager);
        Assert.Equal(PurchasingStatus.Created, payment.Status);
        Assert.Null(payment.Payment!.TreasuryAccountId);
        Assert.Equal(0, await _db.FinancialEntries.CountAsync());
        Assert.Equal(0m, (await SupplierFinanceService.ComputePayableAsync(
            _db, supplier.Id))!.PayableBalance);

        var cheque = await _db.Cheques.AsNoTracking().SingleAsync();
        // پاس‌کردن با موجودی ناکافی بانک رد می‌شود و چک صادرشده می‌ماند.
        var tooEarly = await ChequeService.ClearAsync(_db, cheque.Id,
            new ChequeTransitionRequest(bank.Id), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Conflict, tooEarly.Status);
        Assert.Equal(ChequeStatuses.Issued,
            (await _db.Cheques.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(0, await _db.FinancialEntries.CountAsync());

        await FinanceService.CreateDocumentAsync(_db,
            new FinancialDocumentRequest(FinancialDocumentTypes.Opening,
                bank.Id, 1_000_000), actor: FinanceManager);
        var cleared = await ChequeService.ClearAsync(_db, cheque.Id,
            new ChequeTransitionRequest(bank.Id,
                IdempotencyKey: "sp-clr-1"), actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, cleared.Status);
        Assert.Equal(200_000m, await FinanceService.BalanceAsync(_db, bank.Id));
        var entry = await _db.FinancialEntries.AsNoTracking()
            .SingleAsync(e => e.EntryType
                == FinancialEntryTypes.SupplierPayment);
        Assert.Equal(-800_000m, entry.Amount);

        // چک دوم برگشت می‌خورد و بدهی تأمین‌کننده برمی‌گردد.
        var invoice2 = await PurchaseInvoiceAsync(supplier, product,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-5)),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(25)),
            3, 300_000, 0, 0);
        var payment2 = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 300_000,
                PaymentMethods.Cheque,
                Allocations: [new SupplierPaymentAllocationRequest(
                    invoice2.Id, 300_000)],
                Cheque: new ChequeDetails("9002", "بانک نمونه",
                    DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)))),
            actor: FinanceManager);
        Assert.Equal(PurchasingStatus.Created, payment2.Status);
        Assert.Equal(0m, (await SupplierFinanceService.ComputePayableAsync(
            _db, supplier.Id))!.PayableBalance);
        var cheque2 = await _db.Cheques.AsNoTracking()
            .SingleAsync(c => c.ChequeNumber == "9002");
        var bounced = await ChequeService.BounceAsync(_db, cheque2.Id,
            new ChequeTransitionRequest(Reason: "عدم تطابق امضا"),
            actor: FinanceManager);
        Assert.Equal(FinanceStatus.Ok, bounced.Status);
        Assert.Equal(300_000m, (await SupplierFinanceService
            .ComputePayableAsync(_db, supplier.Id))!.PayableBalance);
        Assert.Equal(200_000m, await FinanceService.BalanceAsync(_db, bank.Id));
    }

    [Fact]
    public async Task Cheque_ValidationRules()
    {
        var customer = await CustomerAsync();
        var missing = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 100_000,
                PaymentMethods.Cheque), actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.BadRequest, missing.Status);

        var wrongMethod = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 100_000,
                PaymentMethods.Cash,
                Cheque: new ChequeDetails("1", "بانک",
                    DateOnly.FromDateTime(DateTime.UtcNow))),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.BadRequest, wrongMethod.Status);
        Assert.Equal(0, await _db.CustomerPayments.CountAsync());
    }

    [Fact]
    public async Task CustomerAging_BucketsPrepaymentAndBalance()
    {
        var customer = await CustomerAsync();
        var warehouse = await WarehouseAsync(customer.BranchId);
        var product = await ProductAsync();
        var asOf = new DateOnly(2026, 1, 31);
        DateTime Due(int y, int m, int d) =>
            new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

        // سررسیدنشده ۱۰۰، ۱۶ روزه (مانده ۲۰۰ از ۲۵۰)، ۴۲ روزه ۳۰۰،
        // ۷۲ روزه ۴۰۰، ۱۵۲ روزه ۵۰۰.
        await SalesInvoiceAsync(customer, warehouse, product,
            Due(2026, 1, 20), Due(2026, 2, 10), 1, 100, 0, 0, 10);
        var partial = await SalesInvoiceAsync(customer, warehouse, product,
            Due(2025, 12, 16), Due(2026, 1, 15), 1, 250, 0, 0, 10);
        await SalesInvoiceAsync(customer, warehouse, product,
            Due(2025, 11, 20), Due(2025, 12, 20), 1, 300, 0, 0, 10);
        await SalesInvoiceAsync(customer, warehouse, product,
            Due(2025, 10, 21), Due(2025, 11, 20), 1, 400, 0, 0, 10);
        await SalesInvoiceAsync(customer, warehouse, product,
            Due(2025, 8, 2), Due(2025, 9, 1), 1, 500, 0, 0, 10);

        _db.CustomerPayments.AddRange(
            new CustomerPayment
            {
                PaymentNumber = "PAY-T1", CustomerId = customer.Id,
                Amount = 50, Method = PaymentMethods.Cash,
                PaymentDate = Due(2026, 1, 20),
                Allocations =
                [
                    new PaymentAllocation
                    {
                        SalesInvoiceId = partial.Id, Amount = 50
                    }
                ]
            },
            // پیش‌دریافت مصرف‌نشده ۷۰؛ جدا از سطل‌ها نشان داده می‌شود.
            new CustomerPayment
            {
                PaymentNumber = "PAY-T2", CustomerId = customer.Id,
                Amount = 70, Method = PaymentMethods.Cash,
                PaymentDate = Due(2026, 1, 25)
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var report = await ReportService.CustomerAgingAsync(_db, asOf);
        var row = Assert.Single(report.Rows);
        Assert.Equal(100m, row.Current);
        Assert.Equal(200m, row.Days1To30);
        Assert.Equal(300m, row.Days31To60);
        Assert.Equal(400m, row.Days61To90);
        Assert.Equal(500m, row.Over90);
        Assert.Equal(1500m, row.TotalOpen);
        Assert.Equal(1400m, row.OverdueTotal);
        Assert.Equal(5, row.OpenInvoiceCount);
        Assert.Equal(70m, row.UnappliedCredit);
        // مانده = فاکتورها ۱۵۵۰ − دریافت‌ها ۱۲۰.
        Assert.Equal(1430m, row.Balance);
        Assert.Equal(1500m, report.Totals.TotalOpen);

        var due = await ReportService.CustomerDueAsync(_db, asOf, 7);
        Assert.Equal(4, due.Count);
        Assert.Equal(1400m, due.Sum(d => d.AmountRemaining));
        Assert.Equal("بیش از ۹۰ روز گذشته", due[0].Bucket);
    }

    [Fact]
    public async Task SupplierAging_BucketsAndPrepayment()
    {
        var supplier = await SupplierAsync();
        var product = await ProductAsync();
        var asOf = new DateOnly(2026, 1, 31);
        await PurchaseInvoiceAsync(supplier, product,
            new DateOnly(2026, 1, 10), new DateOnly(2026, 2, 9),
            1, 200, 0, 0);
        await PurchaseInvoiceAsync(supplier, product,
            new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31),
            1, 350, 0, 0);
        _db.SupplierPayments.Add(new SupplierPayment
        {
            PaymentNumber = "SPAY-T1", SupplierId = supplier.Id,
            Amount = 40, Method = PaymentMethods.Transfer,
            PaymentDate = new DateTime(2026, 1, 28, 0, 0, 0,
                DateTimeKind.Utc)
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var report = await ReportService.SupplierAgingAsync(_db, asOf);
        var row = Assert.Single(report.Rows);
        Assert.Equal(200m, row.Current);
        Assert.Equal(0m, row.Days1To30);
        Assert.Equal(350m, row.Days31To60);
        Assert.Equal(550m, row.TotalOpen);
        Assert.Equal(350m, row.OverdueTotal);
        Assert.Equal(40m, row.UnappliedCredit);
        Assert.Equal(510m, row.Balance);
    }

    // کاشت فروش/خرید ژانویه ۲۰۲۶ با عددهای معلوم برای گزارش فروش،
    // سود ناخالص، خرید و مالیات.
    private async Task SeedJanuaryTradeAsync()
    {
        var customer = await CustomerAsync();
        var warehouse = await WarehouseAsync(customer.BranchId);
        var product = await ProductAsync();
        var supplier = await SupplierAsync();
        DateTime At(int day) => new(2026, 1, day, 0, 0, 0,
            DateTimeKind.Utc);

        // فاکتور A: ناخالص ۱۰۰۰، تخفیف ۱۰۰، مالیات ۹۰، جمع ۹۹۰؛
        // بهای بچ ۵۰ × ۱۰ = ۵۰۰.
        var invoiceA = await SalesInvoiceAsync(customer, warehouse, product,
            At(10), At(10).AddDays(30), 10, 1000, 100, 90, 50);
        // فاکتور B: ناخالص ۵۰۰، مالیات ۵۰، جمع ۵۵۰؛ بهای بچ نامعلوم.
        await SalesInvoiceAsync(customer, warehouse, product,
            At(20), At(20).AddDays(30), 5, 500, 0, 50, null);

        // مرجوعی تأییدشده: بستانکاری ۹۹ (بدون مالیات ۹۰، مالیات ۹)،
        // پذیرفته ۱ عدد با بهای بچ ۵۰.
        var orderLine = await _db.SalesOrderLines.AsNoTracking()
            .SingleAsync(l => l.SalesOrderId == invoiceA.SalesOrderId);
        var batch = await _db.StockBatches.AsNoTracking()
            .FirstAsync(b => b.ProductId == product.Id
                && b.UnitCost == 50);
        _db.SalesReturns.Add(new SalesReturn
        {
            ReturnNumber = "RET-T1", CustomerId = customer.Id,
            SalesOrderId = invoiceA.SalesOrderId,
            SalesInvoiceId = invoiceA.Id,
            QuarantineWarehouseId = warehouse.Id,
            Status = SalesReturnStatuses.Approved, Reason = "آسیب",
            CreatedAt = At(24), InspectedAt = At(25),
            CreditNoteNumber = "CN-T1", CreditAmount = 99,
            Lines =
            [
                new SalesReturnLine
                {
                    SalesOrderLineId = orderLine.Id, ProductId = product.Id,
                    StockBatchId = batch.Id, Quantity = 1,
                    AcceptedQuantity = 1, UnitPrice = 100,
                    CreditAmount = 99
                }
            ]
        });

        // خرید: فاکتور ۱۹۸۰ (ناخالص ۲۰۰۰، تخفیف ۲۰۰، مالیات ۱۸۰)،
        // سند برگشتی ۱۹۸ (مالیات ۱۸)، برگشت کالا ۱۱۰ با نرخ مالیات
        // ۱۰٪ (مالیات ۱۰).
        await PurchaseInvoiceAsync(supplier, product,
            new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 4),
            20, 2000, 200, 180);
        await PurchaseInvoiceAsync(supplier, product,
            new DateOnly(2026, 1, 15), new DateOnly(2026, 2, 14),
            2, 200, 20, 18, PurchaseInvoiceDocumentTypes.CreditNote);
        var receipt = new PurchaseReceipt
        {
            ReceiptNumber = "GR-T1", SupplierId = supplier.Id,
            WarehouseId = warehouse.Id,
            ReceiptDate = new DateOnly(2026, 1, 5),
            Lines =
            [
                new PurchaseReceiptLine
                {
                    ProductId = product.Id, Quantity = 20,
                    Unit = product.Unit, BaseQuantity = 20,
                    WarehouseId = warehouse.Id, UnitCost = 100,
                    BaseUnitCost = 100
                }
            ]
        };
        _db.PurchaseReceipts.Add(receipt);
        await _db.SaveChangesAsync();
        _db.PurchaseReturns.Add(new PurchaseReturn
        {
            ReturnNumber = "PRT-T1", SupplierId = supplier.Id,
            Status = PurchaseReturnStatuses.Approved, Reason = "خرابی",
            TotalCreditAmount = 110, CreditAmount = 110,
            CreatedAt = At(19), DecidedAt = At(20),
            Lines =
            [
                new PurchaseReturnLine
                {
                    PurchaseReceiptLineId = receipt.Lines[0].Id, ProductId = product.Id,
                    WarehouseId = warehouse.Id, Quantity = 1,
                    Unit = product.Unit, BaseQuantity = 1,
                    BaseUnitCost = 100, TaxRatePercent = 10,
                    CreditAmount = 110
                }
            ]
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private static ReportRange January2026 => new(
        new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task SalesReport_TotalsMarginAndUnknownCost()
    {
        await SeedJanuaryTradeAsync();
        var report = await ReportService.SalesAsync(
            _db, January2026, "product");
        Assert.Equal(1500m, report.Totals.Gross);
        Assert.Equal(100m, report.Totals.Discount);
        Assert.Equal(140m, report.Totals.Tax);
        Assert.Equal(1540m, report.Totals.GrandTotal);
        Assert.Equal(99m, report.Totals.Returns);
        Assert.Equal(1441m, report.Totals.Net);
        // فروش خالص بدون مالیات = ۱۵۴۰ − ۱۴۰ − ۹۰.
        Assert.Equal(1310m, report.NetSalesExcludingTax);
        Assert.Equal(500m, report.CostOfGoodsSold);
        Assert.Equal(50m, report.ReturnCost);
        Assert.Equal(450m, report.NetCostOfGoodsSold);
        Assert.Equal(860m, report.GrossProfit);
        Assert.Equal(65.65m, report.GrossMarginPercent);
        Assert.True(report.GrossProfitIncomplete);
        Assert.Equal(5m, report.UnknownCostQuantity);

        var byDay = await ReportService.SalesAsync(
            _db, January2026, "day");
        Assert.Equal(3, byDay.Rows.Count);
        Assert.Equal(990m, byDay.Rows[0].Net);
        Assert.Equal(-99m, byDay.Rows[2].Net);
    }

    [Fact]
    public async Task PurchaseAndTaxReports_ExactTotals()
    {
        await SeedJanuaryTradeAsync();
        var purchases = await ReportService.PurchasesAsync(
            _db, January2026, "supplier");
        Assert.Equal(2000m, purchases.Totals.Gross);
        Assert.Equal(200m, purchases.Totals.Discount);
        Assert.Equal(180m, purchases.Totals.Tax);
        Assert.Equal(1980m, purchases.Totals.GrandTotal);
        Assert.Equal(198m, purchases.Totals.CreditNotes);
        Assert.Equal(110m, purchases.Totals.ReturnCredits);
        Assert.Equal(1672m, purchases.Totals.Net);

        var tax = await ReportService.TaxSummaryAsync(_db, January2026);
        Assert.Equal(140m, tax.SalesTax);
        Assert.Equal(9m, tax.SalesReturnTax);
        Assert.Equal(131m, tax.CollectedNet);
        Assert.Equal(180m, tax.PurchaseTax);
        Assert.Equal(18m, tax.PurchaseCreditNoteTax);
        Assert.Equal(10m, tax.PurchaseReturnTax);
        Assert.Equal(152m, tax.PaidNet);
        Assert.Equal(-21m, tax.NetTaxEstimate);
    }

    [Fact]
    public async Task CashFlow_OpeningInOutTransferAndClosing()
    {
        var bank = await BankAsync();
        var cash = await _db.TreasuryAccounts.AsNoTracking()
            .SingleAsync(a => a.IsDefault);
        var customer = await CustomerAsync();
        var rent = await _db.FinanceCategories.AsNoTracking()
            .SingleAsync(c => c.Kind == FinanceCategoryKinds.Expense
                && c.Name == "اجاره");
        var otherIncome = await _db.FinanceCategories.AsNoTracking()
            .SingleAsync(c => c.Kind == FinanceCategoryKinds.Income
                && c.Name == "سایر درآمدها");
        DateTime At(int y, int m, int d) =>
            new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

        async Task Document(string type, int accountId, decimal amount,
            DateTime date, int? counterId = null, int? categoryId = null)
        {
            var result = await FinanceService.CreateDocumentAsync(_db,
                new FinancialDocumentRequest(type, accountId, amount,
                    counterId, categoryId, date),
                actor: FinanceManager);
            Assert.Equal(FinanceStatus.Created, result.Status);
        }

        await Document(FinancialDocumentTypes.Opening, bank.Id, 1000,
            At(2025, 12, 31));
        var receipt = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 500,
                PaymentMethods.Card, PaymentDate: At(2026, 1, 10),
                TreasuryAccountId: bank.Id), actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Created, receipt.Status);
        await Document(FinancialDocumentTypes.Expense, bank.Id, 200,
            At(2026, 1, 12), categoryId: rent.Id);
        await Document(FinancialDocumentTypes.Income, bank.Id, 50,
            At(2026, 1, 15), categoryId: otherIncome.Id);
        await Document(FinancialDocumentTypes.Transfer, bank.Id, 100,
            At(2026, 1, 20), counterId: cash.Id);

        var all = await ReportService.CashFlowAsync(_db, January2026, null);
        Assert.Equal(1000m, all.OpeningBalance);
        Assert.Equal(550m, all.Inflow);
        Assert.Equal(200m, all.Outflow);
        Assert.Equal(350m, all.NetCashFlow);
        Assert.Equal(0m, all.TransfersNet);
        Assert.Equal(1350m, all.ClosingBalance);
        Assert.Equal(200m, Assert.Single(all.ExpensesByCategory).Amount);
        Assert.Equal(50m, Assert.Single(all.IncomeByCategory).Amount);

        var bankOnly = await ReportService.CashFlowAsync(
            _db, January2026, bank.Id);
        Assert.Equal(-100m, bankOnly.TransfersNet);
        Assert.Equal(1250m, bankOnly.ClosingBalance);
    }

    [Fact]
    public async Task InventoryValuationAndStockMovements()
    {
        var customer = await CustomerAsync();
        var warehouse = await WarehouseAsync(customer.BranchId);
        var product = await ProductAsync();
        var knownBatch = new StockBatch
        {
            ProductId = product.Id, BatchCode = "B-KNOWN", UnitCost = 50
        };
        var unknownBatch = new StockBatch
        {
            ProductId = product.Id, BatchCode = "B-UNKNOWN",
            UnitCost = null
        };
        _db.StockBatches.AddRange(knownBatch, unknownBatch);
        await _db.SaveChangesAsync();
        _db.InventoryBalances.AddRange(
            new InventoryBalance
            {
                WarehouseId = warehouse.Id, ProductId = product.Id,
                StockBatchId = knownBatch.Id, Quantity = 10,
                ReservedQuantity = 2
            },
            new InventoryBalance
            {
                WarehouseId = warehouse.Id, ProductId = product.Id,
                StockBatchId = unknownBatch.Id, Quantity = 4
            });
        DateTime At(int day) => new(2026, 1, day, 0, 0, 0,
            DateTimeKind.Utc);
        _db.StockMovements.AddRange(
            new StockMovement
            {
                ProductId = product.Id, Type = "in",
                MovementType = MovementTypes.PurchaseReceipt,
                WarehouseId = warehouse.Id,
                StockBatchId = knownBatch.Id, Quantity = 10,
                BalanceAfter = 10, CreatedAt = At(5)
            },
            new StockMovement
            {
                ProductId = product.Id, Type = "out",
                MovementType = MovementTypes.SalesIssue,
                WarehouseId = warehouse.Id,
                StockBatchId = knownBatch.Id, Quantity = 3,
                BalanceAfter = 7, CreatedAt = At(6)
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var valuation = await ReportService.InventoryValuationAsync(_db);
        Assert.Equal(500m, valuation.TotalValue);
        Assert.Equal(4m, valuation.UnknownCostQuantity);
        Assert.Equal(1, valuation.UnknownCostRowCount);

        var movements = await ReportService.StockMovementsAsync(
            _db, January2026);
        Assert.Equal(2, movements.ByType.Count);
        var byProduct = Assert.Single(movements.ByProduct);
        Assert.Equal(10m, byProduct.InQuantity);
        Assert.Equal(3m, byProduct.OutQuantity);
        Assert.Equal(7m, byProduct.NetQuantity);
    }

    [Fact]
    public async Task Csv_PersianHeadersAndTotals()
    {
        await SeedJanuaryTradeAsync();
        var csv = await ReportService.CsvAsync(_db, "sales",
            January2026, "day", new DateOnly(2026, 1, 31), 7, null);
        Assert.NotNull(csv);
        Assert.Contains("فروش خالص", csv!.Value.Content);
        Assert.Contains("جمع کل", csv.Value.Content);
        Assert.Contains("1441", csv.Value.Content);
        Assert.Null(await ReportService.CsvAsync(_db, "unknown",
            January2026, "day", new DateOnly(2026, 1, 31), 7, null));
    }
}
