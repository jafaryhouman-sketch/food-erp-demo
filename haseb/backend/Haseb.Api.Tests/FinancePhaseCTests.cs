using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز C مالی: داشبورد مدیریتی، هشدارهای مالی و مغایرت‌گیری با
// عددهای معلومِ کاشته‌شده نسبت به امروز تا شاخص‌ها دقیقاً با تعریف‌های
// گزارش‌های فاز B (بخش ۵ سند طراحی) آشتی کنند. بررسی ۴۰۱/۴۰۳ واقعی
// endpointها در بررسی زمان اجرا با PostgreSQL انجام می‌شود.
public class FinancePhaseCTests : IDisposable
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
            "finance.reports.view", "finance.dashboard.view",
            "finance.alerts.view",
            "payments.create", "payments.reverse",
            "supplier-payments.create", "supplier-payments.reverse"
        });

    public FinancePhaseCTests()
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

    private static DateTime Today => DateTime.UtcNow.Date;
    private static DateOnly TodayOnly => DateOnly.FromDateTime(Today);

    [Fact]
    public void Seed_DashboardAndAlertPermissions()
    {
        // کاتالوگ دسترسی‌ها: ۹۰ قبلی + ۲ فاز C = ۹۲.
        Assert.Equal(146, AuthSeed.PermissionCodes.Count);
        var roleCodes = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permissionCodes = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        string[] PermissionsOf(string roleCode) => AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == roleCode)
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();

        Assert.Contains("finance.dashboard.view",
            PermissionsOf("finance-manager"));
        Assert.Contains("finance.alerts.view",
            PermissionsOf("finance-manager"));
        Assert.Contains("finance.dashboard.view",
            PermissionsOf("finance-viewer"));
        Assert.Contains("finance.alerts.view",
            PermissionsOf("finance-operator"));
        Assert.DoesNotContain("finance.dashboard.view",
            PermissionsOf("finance-operator"));
        Assert.DoesNotContain("finance.dashboard.view",
            PermissionsOf("sales-manager"));
    }

    [Fact]
    public void ResolvePeriod_TodayWeekMonthCustomAndInvalid()
    {
        var now = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        var today = DashboardService.ResolvePeriod("today", null, null, now);
        Assert.Null(today.Error);
        Assert.Equal(new DateOnly(2026, 12, 26), today.Range!.FromDate);
        Assert.Equal(today.Range.FromDate, today.Range.ToDate);

        var week = DashboardService.ResolvePeriod("week", null, null, now);
        Assert.Equal(new DateOnly(2026, 12, 20), week.Range!.FromDate);
        Assert.Equal(new DateOnly(2026, 12, 26), week.Range.ToDate);

        // ۲۶ دسامبر ۲۰۲۶ = ۵ دی ۱۴۰۵؛ ماه جلالی جاری از ۲۲ دسامبر شروع
        // می‌شود.
        var month = DashboardService.ResolvePeriod("month", null, null, now);
        Assert.Equal(new DateOnly(2026, 12, 22), month.Range!.FromDate);
        Assert.Equal(new DateOnly(2026, 12, 26), month.Range.ToDate);

        var custom = DashboardService.ResolvePeriod("custom",
            new DateTime(2026, 12, 1), new DateTime(2026, 12, 10), now);
        Assert.Null(custom.Error);
        Assert.Equal(new DateOnly(2026, 12, 1), custom.Range!.FromDate);

        var invalid = DashboardService.ResolvePeriod("year", null, null, now);
        Assert.NotNull(invalid.Error);
        var reversed = DashboardService.ResolvePeriod("custom",
            new DateTime(2026, 12, 10), new DateTime(2026, 12, 1), now);
        Assert.NotNull(reversed.Error);
    }

    // چرخه‌ی معلوم: افتتاحیه‌ی بانک ۱۰۰۰۰، فاکتور فروش امروز ۹۹۰
    // (سررسید ۴۰ روز گذشته)، فاکتور خرید ۱۹۸۰ (سررسید ۱۰ روز گذشته)،
    // دریافت مشتری ۵۰۰ به بانک، هزینه ۲۰۰، پرداخت تأمین‌کننده ۸۰۰ و
    // چک دریافتی ۳۰۰ با سررسید ۳ روز آینده.
    private async Task SeedCycleAsync()
    {
        var customer = (await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-1", "فروشگاه نمونه"))).Customer!;
        var supplier = (await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest("S-1", "پخش نمونه"), 30)).Supplier!;
        var bank = (await FinanceService.CreateAccountAsync(_db,
            new TreasuryAccountRequest("BANK-1", "حساب بانکی نمونه",
                TreasuryAccountTypes.Bank, BankName: "بانک نمونه"),
            actor: FinanceManager)).Account!;
        var warehouse = new Warehouse
        {
            BranchId = customer.BranchId, Code = "WH-1",
            Name = "انبار اصلی", Type = WarehouseTypes.Main
        };
        _db.Warehouses.Add(warehouse);
        var product = new Product
        {
            Code = "P-1", Name = "کالای نمونه", Unit = "عدد", Price = 100
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        async Task Document(string type, decimal amount, DateTime date,
            int? categoryId = null)
        {
            var result = await FinanceService.CreateDocumentAsync(_db,
                new FinancialDocumentRequest(type, bank.Id, amount,
                    FinanceCategoryId: categoryId, DocumentDate: date),
                actor: FinanceManager);
            Assert.Equal(FinanceStatus.Created, result.Status);
        }
        await Document(FinancialDocumentTypes.Opening, 10000,
            Today.AddDays(-10));
        var rent = await _db.FinanceCategories.AsNoTracking()
            .SingleAsync(c => c.Kind == FinanceCategoryKinds.Expense
                && c.Name == "اجاره");
        await Document(FinancialDocumentTypes.Expense, 200, Today, rent.Id);

        // فاکتور فروش امروز: ناخالص ۱۰۰۰، تخفیف ۱۰۰، مالیات ۹۰، جمع
        // ۹۹۰؛ بهای بچ ۵۰ × ۱۰ = ۵۰۰؛ سود ناخالص بدون مالیات =
        // (۹۹۰−۹۰) − ۵۰۰ = ۴۰۰.
        var order = new SalesOrder
        {
            OrderNumber = "SO-C1", CustomerId = customer.Id,
            WarehouseId = warehouse.Id,
            Status = SalesOrderStatuses.Delivered,
            Subtotal = 1000, LineDiscountTotal = 100, TaxTotal = 90,
            GrandTotal = 990,
            Lines =
            [
                new SalesOrderLine
                {
                    ProductId = product.Id, Quantity = 10, Unit = "عدد",
                    BaseQuantity = 10, UnitPrice = 100,
                    LineSubtotal = 1000, LineDiscountAmount = 100,
                    LineTaxAmount = 90, LineTotal = 990
                }
            ]
        };
        _db.SalesOrders.Add(order);
        await _db.SaveChangesAsync();
        var batch = new StockBatch
        {
            ProductId = product.Id, BatchCode = "B-C1", UnitCost = 50
        };
        _db.StockBatches.Add(batch);
        await _db.SaveChangesAsync();
        var delivery = new SalesDelivery
        {
            DeliveryNumber = "DLV-C1", SalesOrderId = order.Id,
            CustomerId = customer.Id, DeliveredAt = Today,
            Lines =
            [
                new SalesDeliveryLine
                {
                    SalesOrderLineId = order.Lines[0].Id,
                    ProductId = product.Id, StockBatchId = batch.Id,
                    Quantity = 10
                }
            ]
        };
        _db.SalesDeliveries.Add(delivery);
        await _db.SaveChangesAsync();
        var salesInvoice = new SalesInvoice
        {
            InvoiceNumber = "INV-C1", CustomerId = customer.Id,
            SalesOrderId = order.Id, SalesDeliveryId = delivery.Id,
            IssuedAt = Today, DueDate = Today.AddDays(-40),
            PaymentTermsDays = 30, Subtotal = 1000,
            LineDiscountTotal = 100, TaxTotal = 90, GrandTotal = 990,
            Lines =
            [
                new SalesInvoiceLine
                {
                    SalesOrderLineId = order.Lines[0].Id,
                    ProductId = product.Id, Quantity = 10, UnitPrice = 100,
                    LineSubtotal = 1000, LineDiscountAmount = 100,
                    LineTaxAmount = 90, LineTotal = 990
                }
            ]
        };
        _db.SalesInvoices.Add(salesInvoice);
        // سفارش در انتظار جدا از فاکتور.
        _db.SalesOrders.Add(new SalesOrder
        {
            OrderNumber = "SO-C2", CustomerId = customer.Id,
            WarehouseId = warehouse.Id,
            Status = SalesOrderStatuses.Confirmed, GrandTotal = 700
        });
        _db.PurchaseOrders.Add(new PurchaseOrder
        {
            OrderNumber = "PO-C1", SupplierId = supplier.Id,
            WarehouseId = warehouse.Id,
            Status = PurchaseOrderStatuses.Confirmed, GrandTotal = 1500
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        // فاکتور خرید: ناخالص ۲۰۰۰، تخفیف ۲۰۰، مالیات ۱۸۰، جمع ۱۹۸۰.
        var purchaseInvoice = new PurchaseInvoice
        {
            InvoiceNumber = "PI-C1",
            DocumentType = PurchaseInvoiceDocumentTypes.Invoice,
            SupplierId = supplier.Id, SupplierInvoiceNumber = "SUP-C1",
            IssueDate = TodayOnly.AddDays(-5),
            DueDate = TodayOnly.AddDays(-10), PaymentTermsDays = 30,
            Status = PurchaseInvoiceStatuses.Finalized,
            Subtotal = 2000, DiscountTotal = 200, TaxTotal = 180,
            GrandTotal = 1980,
            Lines =
            [
                new PurchaseInvoiceLine
                {
                    ProductId = product.Id, Quantity = 20, Unit = "عدد",
                    BaseQuantity = 20, UnitCost = 100, BaseUnitCost = 100,
                    LineSubtotal = 2000, LineDiscountAmount = 200,
                    LineTaxAmount = 180, LineTotal = 1980
                }
            ]
        };
        _db.PurchaseInvoices.Add(purchaseInvoice);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        // تخصیص صریح به فاکتورها؛ دریافت بدون تخصیص پیش‌پرداخت است و
        // طلب/بدهی فاکتور باز را کم نمی‌کند.
        var receipt = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 500, PaymentMethods.Card,
                PaymentDate: Today, TreasuryAccountId: bank.Id,
                Allocations: [new PaymentAllocationRequest(
                    salesInvoice.Id, 500)]),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Created, receipt.Status);
        var chequeReceipt = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 300,
                PaymentMethods.Cheque, PaymentDate: Today,
                Allocations: [new PaymentAllocationRequest(
                    salesInvoice.Id, 300)],
                Cheque: new ChequeDetails("7001", "بانک نمونه",
                    TodayOnly.AddDays(3))),
            actor: FinanceManager);
        Assert.Equal(FulfillmentStatus.Created, chequeReceipt.Status);
        var supplierPayment = await SupplierFinanceService
            .CreatePaymentAsync(_db,
                new SupplierPaymentRequest(supplier.Id, 800,
                    PaymentMethods.Transfer, PaymentDate: Today,
                    Allocations: [new SupplierPaymentAllocationRequest(
                        purchaseInvoice.Id, 800)],
                    TreasuryAccountId: bank.Id),
                actor: FinanceManager);
        Assert.Equal(PurchasingStatus.Created, supplierPayment.Status);
        _sequence++;
    }

    [Fact]
    public async Task Dashboard_ExactKpisSeriesAndPending()
    {
        await SeedCycleAsync();
        var (range, period, label, error) = DashboardService.ResolvePeriod(
            "today", null, null, DateTime.UtcNow);
        Assert.Null(error);
        var dashboard = await DashboardService.GetDashboardAsync(
            _db, range!, period, label, new AlertThresholds(),
            new FinanceAlertSettings());

        // بانک: ۱۰۰۰۰ افتتاحیه + ۵۰۰ دریافت − ۲۰۰ هزینه − ۸۰۰ پرداخت =
        // ۹۵۰۰؛ صندوق پیش‌فرض صفر است.
        Assert.Equal(9500m, dashboard.BankBalance);
        Assert.Equal(0m, dashboard.CashBalance);
        Assert.Equal(9500m, dashboard.TotalTreasuryBalance);
        // طلب: فاکتور ۹۹۰ منهای تخصیص دریافت ۵۰۰ و چک ۳۰۰ = ۱۹۰ و
        // همه‌اش سررسیدگذشته است. بدهی: ۱۹۸۰ − ۸۰۰ = ۱۱۸۰ سررسیدگذشته.
        Assert.Equal(190m, dashboard.ReceivablesTotal);
        Assert.Equal(190m, dashboard.ReceivablesOverdue);
        Assert.Equal(1180m, dashboard.PayablesTotal);
        Assert.Equal(1180m, dashboard.PayablesOverdue);
        // فروش امروز ۹۹۰، سود ناخالص ۴۰۰، دریافت ۵۰۰ (چک هنوز وصول
        // نشده و در دفتر نیست)، پرداخت ۸۰۰، هزینه ۲۰۰.
        Assert.Equal(990m, dashboard.PeriodSales);
        Assert.Equal(990m, dashboard.SalesToday);
        Assert.Equal(400m, dashboard.PeriodGrossProfit);
        Assert.False(dashboard.PeriodGrossProfitIncomplete);
        Assert.Equal(500m, dashboard.PeriodReceipts);
        Assert.Equal(800m, dashboard.PeriodPayments);
        Assert.Equal(200m, dashboard.PeriodExpenses);
        Assert.Equal(-500m, dashboard.PeriodNetCashFlow);
        Assert.Equal(1, dashboard.PendingOrders.Count);
        Assert.Equal(700m, dashboard.PendingOrders.TotalAmount);
        Assert.Equal(1, dashboard.PendingPurchaseOrders.Count);
        Assert.Equal(1500m, dashboard.PendingPurchaseOrders.TotalAmount);
        var point = Assert.Single(dashboard.DailySeries);
        Assert.Equal(990m, point.Sales);
        Assert.Equal(500m, point.Receipts);
        Assert.Equal(800m, point.Payments);
        Assert.Equal(200m, point.Expenses);
        Assert.True(dashboard.FinanceAlertCount >= 3);
    }

    [Fact]
    public async Task FinanceAlerts_OverdueChequeAndThresholds()
    {
        await SeedCycleAsync();
        var report = await DashboardService.GetFinanceAlertsAsync(
            _db, new FinanceAlertSettings(
                ChequeDueSoonDays: 7, LowTreasuryBalanceThreshold: 10000));

        var customer = Assert.Single(report.Alerts,
            a => a.Type == FinanceAlertTypes.OverdueCustomerInvoice);
        Assert.Equal(AlertSeverities.Critical, customer.Severity);
        Assert.Equal(190m, customer.Amount);
        Assert.Equal(40, customer.DaysOverdue);
        var supplier = Assert.Single(report.Alerts,
            a => a.Type == FinanceAlertTypes.OverdueSupplierInvoice);
        Assert.Equal(AlertSeverities.Warning, supplier.Severity);
        Assert.Equal(1180m, supplier.Amount);
        var cheque = Assert.Single(report.Alerts,
            a => a.Type == FinanceAlertTypes.ChequeDueSoon);
        Assert.Equal(300m, cheque.Amount);
        Assert.Equal(3, cheque.DaysToDue);
        // بانک ۹۵۰۰ پایین‌تر از آستانه‌ی ۱۰۰۰۰ و صندوق صفر هم پایین‌تر
        // است؛ هیچ مانده‌ی منفی‌ای نیست.
        Assert.Equal(2, report.CountsByType[
            FinanceAlertTypes.LowTreasuryBalance]);
        Assert.Equal(0, report.CountsByType[
            FinanceAlertTypes.NegativeTreasuryBalance]);
        Assert.Equal(190m, report.OverdueReceivablesTotal);
        Assert.Equal(1180m, report.OverduePayablesTotal);
        Assert.Equal(300m, report.OpenChequesDueSoonTotal);
        // ضدتکرار: برای هر موجودیت و نوع فقط یک هشدار.
        Assert.Equal(report.Alerts.Count, report.Alerts
            .GroupBy(a => (a.Type, a.InvoiceId, a.ChequeId,
                a.TreasuryAccountId)).Count());

        // با آستانه‌ی صفر و بازه‌ی چک صفر، هشدار مانده و چک نزدیک
        // سررسید ساخته نمی‌شود.
        var quiet = await DashboardService.GetFinanceAlertsAsync(
            _db, new FinanceAlertSettings(0, 0m));
        Assert.Equal(0, quiet.CountsByType[
            FinanceAlertTypes.LowTreasuryBalance]);
        Assert.Equal(0, quiet.CountsByType[
            FinanceAlertTypes.ChequeDueSoon]);
    }

    [Fact]
    public async Task Reconciliation_AllChecksOk()
    {
        await SeedCycleAsync();
        var report = await DashboardService.ReconcileAsync(
            _db, new AlertThresholds(), new FinanceAlertSettings());
        Assert.True(report.AllOk,
            string.Join("؛ ", report.Checks.Where(c => !c.Ok)
                .Select(c => $"{c.Code}: {c.Expected} != {c.Actual}")));
        Assert.All(report.Checks, c => Assert.Equal(0m, c.Difference));
        Assert.Contains(report.Checks,
            c => c.Code == "dashboard-series-vs-sales");
    }

    // مسیر سریع داشبورد (جمع‌های سن طلب/بدهی و شمارش هشدارها) باید دقیقاً
    // همان عددهای گزارش کامل و فهرست کامل هشدارها را بدهد.
    [Fact]
    public async Task DashboardFastPaths_MatchFullReportsAndAlerts()
    {
        await SeedCycleAsync();
        var today = TodayOnly;

        var customerFull = await ReportService.CustomerAgingAsync(
            _db, today);
        var customerTotals = await ReportService
            .CustomerAgingTotalsAsync(_db, today);
        Assert.Equal(customerFull.Totals.TotalOpen,
            customerTotals.TotalOpen);
        Assert.Equal(customerFull.Totals.OverdueTotal,
            customerTotals.OverdueTotal);
        Assert.Equal(customerFull.Totals.OpenInvoiceCount,
            customerTotals.OpenInvoiceCount);
        Assert.Equal(customerFull.Totals.UnappliedCredit,
            customerTotals.UnappliedCredit);
        Assert.Equal(1, customerTotals.OverdueInvoiceCount);
        Assert.Equal(1, customerTotals.OverdueCriticalCount);

        var supplierFull = await ReportService.SupplierAgingAsync(
            _db, today);
        var supplierTotals = await ReportService
            .SupplierAgingTotalsAsync(_db, today);
        Assert.Equal(supplierFull.Totals.TotalOpen,
            supplierTotals.TotalOpen);
        Assert.Equal(supplierFull.Totals.OverdueTotal,
            supplierTotals.OverdueTotal);
        Assert.Equal(supplierFull.Totals.OpenInvoiceCount,
            supplierTotals.OpenInvoiceCount);
        Assert.Equal(supplierFull.Totals.UnappliedCredit,
            supplierTotals.UnappliedCredit);
        Assert.Equal(1, supplierTotals.OverdueInvoiceCount);
        Assert.Equal(0, supplierTotals.OverdueCriticalCount);

        var settings = new FinanceAlertSettings();
        var fullAlerts = await DashboardService.GetFinanceAlertsAsync(
            _db, settings);
        var balances = await FinanceService.AccountsWithBalancesAsync(_db);
        var (total, critical) = await DashboardService
            .GetFinanceAlertCountsAsync(_db, settings, balances,
                customerTotals.OverdueInvoiceCount,
                customerTotals.OverdueCriticalCount,
                supplierTotals.OverdueInvoiceCount,
                supplierTotals.OverdueCriticalCount);
        Assert.Equal(fullAlerts.Alerts.Count, total);
        Assert.Equal(
            fullAlerts.CountsBySeverity[AlertSeverities.Critical],
            critical);

        var thresholds = new AlertThresholds();
        var fullInventory = await InventoryAlertService.GetAlertsAsync(
            _db, thresholds);
        var counts = await InventoryAlertService.GetAlertCountsAsync(
            _db, thresholds);
        foreach (var type in AlertTypes.All)
            Assert.Equal(fullInventory.CountsByType[type], counts[type]);
        Assert.Equal(fullInventory.Alerts.Count, counts.Values.Sum());

        var (range, period, label, _) = DashboardService.ResolvePeriod(
            "month", null, null, DateTime.UtcNow);
        var dashboard = await DashboardService.GetDashboardAsync(
            _db, range!, period, label, thresholds, settings);
        Assert.Equal(total, dashboard.FinanceAlertCount);
        Assert.Equal(critical, dashboard.FinanceCriticalAlertCount);
        Assert.Equal(fullInventory.Alerts.Count,
            dashboard.InventoryAlertCount);
        Assert.Equal(customerTotals.TotalOpen,
            dashboard.ReceivablesTotal);
        Assert.Equal(supplierTotals.TotalOpen, dashboard.PayablesTotal);
    }
}
