using System.Globalization;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// داشبورد مدیریتی و هشدارهای مالی فاز C (سند طراحی
// docs/design/finance-reports-fa.md بخش ۶). همه‌ی شاخص‌ها از همان
// تعریف‌های گزارش‌های فاز B (بخش ۵) می‌آیند تا داشبورد و گزارش از هم
// جدا نشوند: فروش/سود از ReportService.SalesAsync، خرید/هزینه از
// PurchasesAsync، گردش نقدی از CashFlowAsync، طلب/بدهی از Aging و ارزش
// انبار از InventoryValuationAsync. دریافت/پرداخت/هزینه‌ی دوره از ردیف‌های
// دفتر اسناد مالی است (برگشت‌ها خنثی می‌شوند). داشبورد و هشدارها فقط
// خواندنی‌اند و هیچ سندی نمی‌سازند.

public record FinanceAlertSettings(
    int ChequeDueSoonDays = 7,
    decimal LowTreasuryBalanceThreshold = 0m);

public record DashboardAccountBalance(
    int AccountId, string Code, string Name, string Type,
    string TypeLabel, bool IsActive, bool IsDefault, decimal Balance);

public record DashboardSeriesPoint(
    DateOnly Date, decimal Sales, decimal Receipts, decimal Payments,
    decimal Expenses);

public record DashboardPending(
    int Count, decimal TotalAmount,
    IReadOnlyDictionary<string, int> ByStatus);

public record ManagementDashboard(
    DateTime GeneratedAt, string Period, string PeriodLabel,
    DateOnly From, DateOnly To,
    // نقدینگی و مانده‌ها (لحظه‌ای)
    decimal CashBalance, decimal BankBalance, decimal TotalTreasuryBalance,
    IReadOnlyList<DashboardAccountBalance> Accounts,
    decimal ReceivablesTotal, decimal ReceivablesOverdue,
    int ReceivablesOpenInvoiceCount, decimal CustomerUnappliedCredit,
    decimal PayablesTotal, decimal PayablesOverdue,
    int PayablesOpenInvoiceCount, decimal SupplierPrepayments,
    decimal InventoryValue, decimal InventoryUnknownCostQuantity,
    int InventoryUnknownCostRowCount,
    // دوره‌ی انتخاب‌شده
    decimal PeriodSales, decimal PeriodSalesExcludingTax,
    decimal PeriodGrossProfit, decimal? PeriodGrossMarginPercent,
    bool PeriodGrossProfitIncomplete,
    decimal PeriodPurchases, decimal PeriodReceipts,
    decimal PeriodPayments, decimal PeriodExpenses,
    decimal PeriodOtherIncome, decimal PeriodNetCashFlow,
    int PeriodSalesInvoiceCount,
    // امروز و ماه جلالی جاری (جدول بخش ۶ سند طراحی)
    decimal SalesToday, decimal SalesThisMonth,
    decimal GrossProfitThisMonth, bool GrossProfitThisMonthIncomplete,
    decimal ExpensesThisMonth, decimal NetCashFlowThisMonth,
    // عملیات در انتظار و هشدارهای انبار
    DashboardPending PendingOrders, DashboardPending PendingPurchaseOrders,
    int LowStockAlertCount, int NearExpiryAlertCount,
    int ExpiredAlertCount, int InventoryAlertCount,
    int FinanceAlertCount, int FinanceCriticalAlertCount,
    IReadOnlyList<DashboardSeriesPoint> DailySeries);

public static class FinanceAlertTypes
{
    public const string OverdueCustomerInvoice = "OverdueCustomerInvoice";
    public const string OverdueSupplierInvoice = "OverdueSupplierInvoice";
    public const string ChequeDueSoon = "ChequeDueSoon";
    public const string ChequeOverdue = "ChequeOverdue";
    public const string LowTreasuryBalance = "LowTreasuryBalance";
    public const string NegativeTreasuryBalance = "NegativeTreasuryBalance";

    public static readonly string[] All =
    {
        OverdueCustomerInvoice, OverdueSupplierInvoice, ChequeDueSoon,
        ChequeOverdue, LowTreasuryBalance, NegativeTreasuryBalance
    };

    public static string Label(string type) => type switch
    {
        OverdueCustomerInvoice => "فاکتور فروش سررسیدگذشته",
        OverdueSupplierInvoice => "فاکتور خرید سررسیدگذشته",
        ChequeDueSoon => "چک نزدیک سررسید",
        ChequeOverdue => "چک سررسیدگذشته",
        LowTreasuryBalance => "مانده‌ی پایین حساب خزانه",
        NegativeTreasuryBalance => "مانده‌ی منفی حساب خزانه",
        _ => type
    };
}

public record FinanceAlert(
    string Type, string TypeLabel, string Severity, string SeverityLabel,
    string Title, string Message, decimal? Amount = null,
    DateOnly? DueDate = null, int? DaysOverdue = null,
    int? DaysToDue = null, int? PartyId = null, string? PartyName = null,
    int? InvoiceId = null, string? InvoiceNumber = null,
    int? ChequeId = null, string? ChequeNumber = null,
    string? ChequeDirection = null, string? ChequeDirectionLabel = null,
    string? BankName = null, int? TreasuryAccountId = null,
    string? TreasuryAccountName = null, decimal? Balance = null,
    decimal? Threshold = null);

public record FinanceAlertReport(
    DateTime GeneratedAt, DateOnly AsOf, FinanceAlertSettings Settings,
    IReadOnlyDictionary<string, int> CountsByType,
    IReadOnlyDictionary<string, int> CountsBySeverity,
    decimal OverdueReceivablesTotal, decimal OverduePayablesTotal,
    decimal OpenChequesDueSoonTotal,
    IReadOnlyList<FinanceAlert> Alerts);

public record ReconciliationCheck(
    string Code, string Title, decimal Expected, decimal Actual,
    decimal Difference, bool Ok, string Note);

public record ReconciliationReport(
    DateTime GeneratedAt, bool AllOk,
    IReadOnlyList<ReconciliationCheck> Checks);

public static class DashboardService
{
    // بازه‌ی داشبورد: today (امروز)، week (۷ روز اخیر با امروز)،
    // month (ماه جلالی جاری از یکم ماه تا امروز) یا custom (از/تا).
    public static (ReportRange? Range, string Period, string Label,
        string? Error) ResolvePeriod(
        string? period, DateTime? from, DateTime? to, DateTime utcNow)
    {
        var today = DateOnly.FromDateTime(utcNow);
        switch ((period ?? "month").Trim().ToLowerInvariant())
        {
            case "today":
                return (Range(today, today), "today", "امروز", null);
            case "week":
                return (Range(today.AddDays(-6), today), "week",
                    "۷ روز اخیر", null);
            case "month":
            {
                var pc = new PersianCalendar();
                var first = new DateOnly(
                    pc.GetYear(utcNow), pc.GetMonth(utcNow), 1,
                    pc);
                return (Range(first, today), "month",
                    "ماه جلالی جاری", null);
            }
            case "custom":
            {
                var (range, error) = ReportRanges.Normalize(from, to);
                return error is null
                    ? (range, "custom", "بازه‌ی انتخابی", null)
                    : (null, "custom", "بازه‌ی انتخابی", error);
            }
            default:
                return (null, period ?? "", "",
                    "دوره‌ی داشبورد معتبر نیست؛ today، week، month یا custom انتخاب کنید.");
        }
    }

    private static ReportRange Range(DateOnly from, DateOnly to) => new(
        from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    public static async Task<ManagementDashboard> GetDashboardAsync(
        HasebDbContext db, ReportRange range, string period,
        string periodLabel, AlertThresholds inventoryThresholds,
        FinanceAlertSettings financeSettings,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var todayRange = Range(today, today);
        var (monthRange, _, _, _) = ResolvePeriod("month", null, null, now);

        var balances = await FinanceService.AccountsWithBalancesAsync(db, ct);
        var active = balances.Where(b => b.Account.IsActive).ToList();
        var accounts = balances.Select(b => new DashboardAccountBalance(
            b.Account.Id, b.Account.Code, b.Account.Name, b.Account.Type,
            b.Account.Type == TreasuryAccountTypes.Bank ? "بانک" : "صندوق",
            b.Account.IsActive, b.Account.IsDefault, b.Balance)).ToList();

        var customerAging = await ReportService
            .CustomerAgingTotalsAsync(db, today, ct);
        var supplierAging = await ReportService
            .SupplierAgingTotalsAsync(db, today, ct);
        var valuation = await ReportService
            .InventoryValuationTotalsAsync(db, ct);

        var sales = await ReportService.SalesAsync(db, range, "day", ct);
        var purchasesNet = await ReportService.PurchasesNetAsync(
            db, range, ct);
        // فروش امروز اگر امروز داخل بازه باشد از ردیف روزانه‌ی همان
        // گزارش فروش خوانده می‌شود و گزارش جدا لازم نیست.
        decimal? salesTodayNet = range.FromDate <= today
                && today <= range.ToDate
            ? sales.Rows
                .Where(r => r.Key == today.ToString("yyyy-MM-dd"))
                .Select(r => (decimal?)r.Net).FirstOrDefault() ?? 0m
            : null;
        var salesToday = salesTodayNet is null
            ? await ReportService.SalesAsync(db, todayRange, "day", ct)
            : null;
        var salesMonth = range.FromDate == monthRange!.FromDate
                && range.ToDate == monthRange.ToDate
            ? sales
            : await ReportService.SalesAsync(db, monthRange, "day", ct);

        // جمع دفتر دوره به تفکیک نوع سند با یک کوئری تجمیعی (قبلاً پنج
        // کوئری جدا + خواندن همه‌ی ردیف‌های بازه برای سری روزانه).
        var entrySums = await db.FinancialEntries.AsNoTracking()
            .Where(e => e.EntryDate >= range.From
                && e.EntryDate < range.ToExclusive)
            .GroupBy(e => e.EntryType)
            .Select(g => new
            {
                EntryType = g.Key,
                Total = g.Sum(e => e.Amount)
            })
            .ToDictionaryAsync(x => x.EntryType, x => x.Total, ct);
        decimal EntrySum(params string[] types) =>
            types.Sum(t => entrySums.GetValueOrDefault(t));
        var receipts = EntrySum(FinancialEntryTypes.CustomerReceipt,
            FinancialEntryTypes.CustomerReceiptReversal);
        var payments = -EntrySum(FinancialEntryTypes.SupplierPayment,
            FinancialEntryTypes.SupplierPaymentReversal);
        var expenses = -EntrySum(FinancialEntryTypes.Expense,
            FinancialEntryTypes.ExpenseReversal);
        var otherIncome = EntrySum(FinancialEntryTypes.Income,
            FinancialEntryTypes.IncomeReversal);
        // گردش نقدی خالص همان جمع ردیف‌های عملیاتی دفتر است (ورودی منهای
        // خروجی گزارش گردش نقدی، بدون انتقال و افتتاحیه)؛ از همان جمع
        // نوعی خوانده می‌شود و گزارش گردش نقدی جدا لازم نیست.
        static decimal NetCashFlowOf(
            IReadOnlyDictionary<string, decimal> sums) => sums
            .Where(kv => kv.Key is not (
                FinancialEntryTypes.TransferIn
                or FinancialEntryTypes.TransferOut
                or FinancialEntryTypes.TransferInReversal
                or FinancialEntryTypes.TransferOutReversal
                or FinancialEntryTypes.Opening
                or FinancialEntryTypes.OpeningReversal))
            .Sum(kv => kv.Value);
        var netCashFlow = NetCashFlowOf(entrySums);
        decimal expensesMonth;
        decimal netCashFlowMonth;
        if (range.FromDate == monthRange.FromDate
            && range.ToDate == monthRange.ToDate)
        {
            expensesMonth = expenses;
            netCashFlowMonth = netCashFlow;
        }
        else
        {
            var monthSums = await db.FinancialEntries.AsNoTracking()
                .Where(e => e.EntryDate >= monthRange.From
                    && e.EntryDate < monthRange.ToExclusive)
                .GroupBy(e => e.EntryType)
                .Select(g => new
                {
                    EntryType = g.Key,
                    Total = g.Sum(e => e.Amount)
                })
                .ToDictionaryAsync(x => x.EntryType, x => x.Total, ct);
            expensesMonth = -(monthSums.GetValueOrDefault(
                    FinancialEntryTypes.Expense)
                + monthSums.GetValueOrDefault(
                    FinancialEntryTypes.ExpenseReversal));
            netCashFlowMonth = NetCashFlowOf(monthSums);
        }

        // سری روزانه: فروش خالص از ردیف‌های روزانه‌ی همان گزارش فروش و
        // دریافت/پرداخت/هزینه از دفتر؛ روز بی‌سند صفر است تا نمودار پیوسته
        // بماند.
        var salesByDay = sales.Rows
            .Where(r => DateOnly.TryParse(r.Key, out _))
            .ToDictionary(r => DateOnly.Parse(r.Key), r => r.Net);
        var dailyEntries = await db.FinancialEntries.AsNoTracking()
            .Where(e => e.EntryDate >= range.From
                && e.EntryDate < range.ToExclusive)
            .GroupBy(e => new { Day = e.EntryDate.Date, e.EntryType })
            .Select(g => new
            {
                g.Key.Day, g.Key.EntryType,
                Total = g.Sum(e => e.Amount)
            })
            .ToListAsync(ct);
        var dailyByDay = dailyEntries
            .GroupBy(e => DateOnly.FromDateTime(e.Day))
            .ToDictionary(
                g => g.Key,
                g => g.ToDictionary(e => e.EntryType, e => e.Total));
        decimal DaySum(DateOnly day, params string[] types) =>
            dailyByDay.TryGetValue(day, out var daySums)
                ? types.Sum(t => daySums.GetValueOrDefault(t))
                : 0m;
        var series = new List<DashboardSeriesPoint>();
        for (var day = range.FromDate; day <= range.ToDate;
             day = day.AddDays(1))
            series.Add(new DashboardSeriesPoint(day,
                salesByDay.GetValueOrDefault(day),
                DaySum(day, FinancialEntryTypes.CustomerReceipt,
                    FinancialEntryTypes.CustomerReceiptReversal),
                -DaySum(day, FinancialEntryTypes.SupplierPayment,
                    FinancialEntryTypes.SupplierPaymentReversal),
                -DaySum(day, FinancialEntryTypes.Expense,
                    FinancialEntryTypes.ExpenseReversal)));

        var pendingOrders = await PendingOrdersAsync(db, ct);
        var pendingPos = await PendingPurchaseOrdersAsync(db, ct);
        // داشبورد فقط شمارش هشدارها را نشان می‌دهد؛ فهرست کامل هشدار
        // انبار/مالی (با متن هر هشدار) برای آن ساخته نمی‌شود.
        var inventoryAlertCounts = await InventoryAlertService
            .GetAlertCountsAsync(db, inventoryThresholds, ct);
        var (financeAlertCount, financeCriticalCount) =
            await GetFinanceAlertCountsAsync(
                db, financeSettings, balances,
                customerAging.OverdueInvoiceCount,
                customerAging.OverdueCriticalCount,
                supplierAging.OverdueInvoiceCount,
                supplierAging.OverdueCriticalCount, ct);

        return new ManagementDashboard(
            now, period, periodLabel, range.FromDate, range.ToDate,
            active.Where(b => b.Account.Type == TreasuryAccountTypes.Cash)
                .Sum(b => b.Balance),
            active.Where(b => b.Account.Type == TreasuryAccountTypes.Bank)
                .Sum(b => b.Balance),
            active.Sum(b => b.Balance), accounts,
            customerAging.TotalOpen,
            customerAging.OverdueTotal,
            customerAging.OpenInvoiceCount,
            customerAging.UnappliedCredit,
            supplierAging.TotalOpen,
            supplierAging.OverdueTotal,
            supplierAging.OpenInvoiceCount,
            supplierAging.UnappliedCredit,
            valuation.TotalValue, valuation.UnknownCostQuantity,
            valuation.UnknownCostRowCount,
            sales.Totals.Net, sales.NetSalesExcludingTax,
            sales.GrossProfit, sales.GrossMarginPercent,
            sales.GrossProfitIncomplete,
            purchasesNet, receipts, payments, expenses,
            otherIncome, netCashFlow, sales.Totals.DocumentCount,
            salesTodayNet ?? salesToday!.Totals.Net, salesMonth.Totals.Net,
            salesMonth.GrossProfit, salesMonth.GrossProfitIncomplete,
            expensesMonth, netCashFlowMonth,
            pendingOrders, pendingPos,
            inventoryAlertCounts.GetValueOrDefault(
                AlertTypes.LowAvailableStock),
            inventoryAlertCounts.GetValueOrDefault(
                AlertTypes.NearExpiry),
            inventoryAlertCounts.GetValueOrDefault(
                AlertTypes.ExpiredPending),
            inventoryAlertCounts.Values.Sum(),
            financeAlertCount,
            financeCriticalCount,
            series);
    }

    private static async Task<DashboardPending> PendingOrdersAsync(
        HasebDbContext db, CancellationToken ct)
    {
        var pending = await db.SalesOrders.AsNoTracking()
            .Where(o => o.Status != SalesOrderStatuses.Completed
                && o.Status != SalesOrderStatuses.Cancelled
                && o.Status != SalesOrderStatuses.Delivered)
            .GroupBy(o => o.Status)
            .Select(g => new
            {
                Status = g.Key,
                Count = g.Count(),
                Total = g.Sum(o => o.GrandTotal)
            })
            .ToListAsync(ct);
        return new DashboardPending(pending.Sum(p => p.Count),
            pending.Sum(p => p.Total),
            pending.ToDictionary(p => p.Status ?? "", p => p.Count));
    }

    private static async Task<DashboardPending> PendingPurchaseOrdersAsync(
        HasebDbContext db, CancellationToken ct)
    {
        var pending = await db.PurchaseOrders.AsNoTracking()
            .Where(o => o.Status != PurchaseOrderStatuses.Completed
                && o.Status != PurchaseOrderStatuses.Cancelled
                && o.Status != PurchaseOrderStatuses.Received)
            .GroupBy(o => o.Status)
            .Select(g => new
            {
                Status = g.Key,
                Count = g.Count(),
                Total = g.Sum(o => o.GrandTotal)
            })
            .ToListAsync(ct);
        return new DashboardPending(pending.Sum(p => p.Count),
            pending.Sum(p => p.Total),
            pending.ToDictionary(p => p.Status ?? "", p => p.Count));
    }

    // فقط شمارش کل و بحرانی هشدارهای مالی برای داشبورد، با همان قواعد
    // GetFinanceAlertsAsync ولی بدون ساخت متن هشدار برای هر فاکتور/چک و
    // بدون محاسبه‌ی دوباره‌ی مانده‌ی حساب‌های خزانه.
    public static async Task<(int Total, int Critical)>
        GetFinanceAlertCountsAsync(
            HasebDbContext db, FinanceAlertSettings settings,
            IReadOnlyList<TreasuryAccountBalance> balances,
            int overdueCustomerInvoices, int overdueCustomerCritical,
            int overdueSupplierInvoices, int overdueSupplierCritical,
            CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        // شمارش فاکتورهای سررسیدگذشته از همان محاسبه‌ی سن طلب/بدهی
        // داشبورد می‌آید (مانده‌ی مثبت و سررسید قبل از امروز؛ بحرانی
        // یعنی بیش از ۳۰ روز) تا فاکتورها دوباره خوانده نشوند.
        var total = overdueCustomerInvoices + overdueSupplierInvoices;
        var critical = overdueCustomerCritical
            + overdueSupplierCritical;

        var chequeLimit = today.AddDays(
            Math.Clamp(settings.ChequeDueSoonDays, 0, 365));
        var chequeDueDates = await db.Cheques.AsNoTracking()
            .Where(c => (c.Status == ChequeStatuses.Received
                    || c.Status == ChequeStatuses.Deposited
                    || c.Status == ChequeStatuses.Issued)
                && c.DueDate <= chequeLimit)
            .Select(c => c.DueDate)
            .ToListAsync(ct);
        foreach (var dueDate in chequeDueDates)
        {
            var daysToDue = dueDate.DayNumber - today.DayNumber;
            total++;
            if (daysToDue < 0 || daysToDue <= 1)
                critical++;
        }

        foreach (var balance in balances.Where(b => b.Account.IsActive))
        {
            if (balance.Balance < 0)
            {
                total++;
                critical++;
            }
            else if (balance.Balance
                     < settings.LowTreasuryBalanceThreshold)
                total++;
        }
        return (total, critical);
    }

    // هشدارهای مالی: فاکتور سررسیدگذشته‌ی مشتری/تأمین‌کننده (همان تعریف
    // مانده‌ی گزارش سررسید فاز B)، چک باز نزدیک/گذشته از سررسید و مانده‌ی
    // پایین/منفی حساب فعال خزانه با آستانه‌ی قابل تنظیم. برای هر موجودیت
    // و نوع فقط یک هشدار ساخته می‌شود (ضدتکرار).
    public static async Task<FinanceAlertReport> GetFinanceAlertsAsync(
        HasebDbContext db, FinanceAlertSettings settings,
        CancellationToken ct = default,
        IReadOnlyList<TreasuryAccountBalance>? precomputedBalances = null)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var alerts = new List<FinanceAlert>();

        foreach (var row in await ReportService.CustomerDueAsync(
                     db, today, 0, ct))
        {
            if (row.AgeDays <= 0)
                continue;
            alerts.Add(new FinanceAlert(
                FinanceAlertTypes.OverdueCustomerInvoice,
                FinanceAlertTypes.Label(
                    FinanceAlertTypes.OverdueCustomerInvoice),
                row.AgeDays > 30
                    ? AlertSeverities.Critical : AlertSeverities.Warning,
                AlertSeverities.Label(row.AgeDays > 30
                    ? AlertSeverities.Critical : AlertSeverities.Warning),
                $"فاکتور {row.InvoiceNumber} مشتری «{row.PartyName}» سررسیدگذشته است",
                $"مانده‌ی فاکتور {row.AmountRemaining:N0} است و {row.AgeDays} روز از سررسید آن گذشته است.",
                row.AmountRemaining, row.DueDate, row.AgeDays, null,
                row.PartyId, row.PartyName, row.InvoiceId,
                row.InvoiceNumber));
        }
        foreach (var row in await ReportService.SupplierDueAsync(
                     db, today, 0, ct))
        {
            if (row.AgeDays <= 0)
                continue;
            alerts.Add(new FinanceAlert(
                FinanceAlertTypes.OverdueSupplierInvoice,
                FinanceAlertTypes.Label(
                    FinanceAlertTypes.OverdueSupplierInvoice),
                row.AgeDays > 30
                    ? AlertSeverities.Critical : AlertSeverities.Warning,
                AlertSeverities.Label(row.AgeDays > 30
                    ? AlertSeverities.Critical : AlertSeverities.Warning),
                $"فاکتور خرید {row.InvoiceNumber} تأمین‌کننده‌ی «{row.PartyName}» سررسیدگذشته است",
                $"مانده‌ی فاکتور {row.AmountRemaining:N0} است و {row.AgeDays} روز از سررسید آن گذشته است.",
                row.AmountRemaining, row.DueDate, row.AgeDays, null,
                row.PartyId, row.PartyName, row.InvoiceId,
                row.InvoiceNumber));
        }

        var chequeLimit = today.AddDays(
            Math.Clamp(settings.ChequeDueSoonDays, 0, 365));
        var cheques = await db.Cheques.AsNoTracking()
            .Where(c => (c.Status == ChequeStatuses.Received
                    || c.Status == ChequeStatuses.Deposited
                    || c.Status == ChequeStatuses.Issued)
                && c.DueDate <= chequeLimit)
            .OrderBy(c => c.DueDate).ThenBy(c => c.Id)
            .Select(c => new
            {
                c.Id, c.Direction, c.Status, c.ChequeNumber, c.BankName,
                c.DueDate, c.Amount, c.CustomerId, c.SupplierId,
                CustomerName = c.Customer != null ? c.Customer.Name : null,
                SupplierName = c.Supplier != null ? c.Supplier.Name : null
            })
            .ToListAsync(ct);
        foreach (var cheque in cheques)
        {
            var daysToDue = cheque.DueDate.DayNumber - today.DayNumber;
            var overdue = daysToDue < 0;
            var type = overdue
                ? FinanceAlertTypes.ChequeOverdue
                : FinanceAlertTypes.ChequeDueSoon;
            var severity = overdue || daysToDue <= 1
                ? AlertSeverities.Critical
                : daysToDue <= 3
                    ? AlertSeverities.Warning : AlertSeverities.Info;
            var party = cheque.Direction == ChequeDirections.Issued
                ? cheque.SupplierName : cheque.CustomerName;
            alerts.Add(new FinanceAlert(type, FinanceAlertTypes.Label(type),
                severity, AlertSeverities.Label(severity),
                $"چک {ChequeDirections.Label(cheque.Direction)} {cheque.ChequeNumber} بانک {cheque.BankName}"
                    + (overdue ? " سررسیدگذشته است" : " نزدیک سررسید است"),
                overdue
                    ? $"مبلغ چک {cheque.Amount:N0} است و {-daysToDue} روز از سررسید آن گذشته ولی هنوز وصول/پاس نشده است."
                    : $"مبلغ چک {cheque.Amount:N0} است و سررسید آن {daysToDue} روز دیگر است؛ وضعیت فعلی: {ChequeStatuses.Label(cheque.Status)}.",
                cheque.Amount, cheque.DueDate,
                overdue ? -daysToDue : null, overdue ? null : daysToDue,
                cheque.CustomerId ?? cheque.SupplierId, party,
                ChequeId: cheque.Id, ChequeNumber: cheque.ChequeNumber,
                ChequeDirection: cheque.Direction,
                ChequeDirectionLabel: ChequeDirections.Label(
                    cheque.Direction),
                BankName: cheque.BankName));
        }

        foreach (var balance in (precomputedBalances
                     ?? await FinanceService
                         .AccountsWithBalancesAsync(db, ct))
                 .Where(b => b.Account.IsActive))
        {
            if (balance.Balance < 0)
                alerts.Add(new FinanceAlert(
                    FinanceAlertTypes.NegativeTreasuryBalance,
                    FinanceAlertTypes.Label(
                        FinanceAlertTypes.NegativeTreasuryBalance),
                    AlertSeverities.Critical,
                    AlertSeverities.Label(AlertSeverities.Critical),
                    $"مانده‌ی حساب «{balance.Account.Name}» منفی است",
                    $"مانده‌ی حساب {balance.Balance:N0} است؛ دریافت تازه یا انتقال از حساب دیگر لازم است.",
                    balance.Balance, TreasuryAccountId: balance.Account.Id,
                    TreasuryAccountName: balance.Account.Name,
                    Balance: balance.Balance,
                    Threshold: settings.LowTreasuryBalanceThreshold));
            else if (balance.Balance
                     < settings.LowTreasuryBalanceThreshold)
                alerts.Add(new FinanceAlert(
                    FinanceAlertTypes.LowTreasuryBalance,
                    FinanceAlertTypes.Label(
                        FinanceAlertTypes.LowTreasuryBalance),
                    AlertSeverities.Warning,
                    AlertSeverities.Label(AlertSeverities.Warning),
                    $"مانده‌ی حساب «{balance.Account.Name}» پایین‌تر از آستانه است",
                    $"مانده‌ی حساب {balance.Balance:N0} و آستانه‌ی هشدار {settings.LowTreasuryBalanceThreshold:N0} است.",
                    balance.Balance, TreasuryAccountId: balance.Account.Id,
                    TreasuryAccountName: balance.Account.Name,
                    Balance: balance.Balance,
                    Threshold: settings.LowTreasuryBalanceThreshold));
        }

        var sorted = alerts
            .GroupBy(a => (a.Type, a.InvoiceId, a.ChequeId,
                a.TreasuryAccountId))
            .Select(g => g.First())
            .OrderBy(a => AlertSeverities.Rank(a.Severity))
            .ThenBy(a => a.DueDate ?? DateOnly.MaxValue)
            .ThenBy(a => a.Type).ThenBy(a => a.InvoiceId ?? 0)
            .ThenBy(a => a.ChequeId ?? 0)
            .ThenBy(a => a.TreasuryAccountId ?? 0)
            .ToList();
        return new FinanceAlertReport(now, today, settings,
            FinanceAlertTypes.All.ToDictionary(
                t => t, t => sorted.Count(a => a.Type == t)),
            AlertSeverities.All.ToDictionary(
                s => s, s => sorted.Count(a => a.Severity == s)),
            sorted.Where(a => a.Type
                    == FinanceAlertTypes.OverdueCustomerInvoice)
                .Sum(a => a.Amount ?? 0m),
            sorted.Where(a => a.Type
                    == FinanceAlertTypes.OverdueSupplierInvoice)
                .Sum(a => a.Amount ?? 0m),
            sorted.Where(a => a.Type is FinanceAlertTypes.ChequeDueSoon
                    or FinanceAlertTypes.ChequeOverdue)
                .Sum(a => a.Amount ?? 0m),
            sorted);
    }

    // مغایرت‌گیری پایانی فاز C: آشتی دفتر خزانه، مانده‌ی مشتری/تأمین‌کننده
    // با سن طلب/بدهی و جمع گزارش‌ها با داشبورد. هر بررسی اختلاف را نشان
    // می‌دهد؛ اختلاف غیرصفر یعنی باگ، نه داده‌ی قابل ویرایش.
    public static async Task<ReconciliationReport> ReconcileAsync(
        HasebDbContext db, AlertThresholds inventoryThresholds,
        FinanceAlertSettings financeSettings,
        CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var checks = new List<ReconciliationCheck>();
        void Add(string code, string title, decimal expected,
            decimal actual, string note) => checks.Add(
            new ReconciliationCheck(code, title, expected, actual,
                actual - expected, actual == expected, note));

        var balances = await FinanceService.AccountsWithBalancesAsync(db, ct);
        foreach (var balance in balances)
            Add($"treasury-account-{balance.Account.Id}",
                $"آشتی دفتر حساب «{balance.Account.Name}»",
                balance.Balance, balance.LastBalanceAfter ?? 0m,
                "جمع ردیف‌های دفتر باید با مانده‌ی پس از آخرین ردیف برابر باشد.");

        var (monthRange, _, _, _) = ResolvePeriod(
            "month", null, null, DateTime.UtcNow);
        var cashFlow = await ReportService.CashFlowAsync(
            db, monthRange!, null, ct);
        Add("cash-flow-closing-vs-treasury",
            "مانده‌ی پایان گردش نقدی ماه با جمع مانده‌ی حساب‌ها",
            balances.Sum(b => b.Balance), cashFlow.ClosingBalance,
            "گردش نقدی همه‌ی حساب‌ها (فعال و غیرفعال) را می‌بیند.");

        var customerAging = await ReportService.CustomerAgingAsync(
            db, today, ct);
        Add("receivables-vs-customer-balances",
            "طلب فاکتورهای باز منهای پیش‌دریافت با جمع مانده‌ی مشتریان",
            customerAging.Totals.Balance,
            customerAging.Totals.TotalOpen
                - customerAging.Totals.UnappliedCredit,
            "مانده‌ی مشتری = مانده‌ی فاکتورهای باز − بستانکاری مصرف‌نشده.");
        var supplierAging = await ReportService.SupplierAgingAsync(
            db, today, ct);
        Add("payables-vs-supplier-balances",
            "بدهی فاکتورهای باز منهای پیش‌پرداخت با جمع مانده‌ی تأمین‌کنندگان",
            supplierAging.Totals.Balance,
            supplierAging.Totals.TotalOpen
                - supplierAging.Totals.UnappliedCredit,
            "مانده‌ی تأمین‌کننده = مانده‌ی فاکتورهای باز − پیش‌پرداخت مصرف‌نشده.");

        var dashboard = await GetDashboardAsync(db, monthRange!, "month",
            "ماه جلالی جاری", inventoryThresholds, financeSettings, ct);
        var sales = await ReportService.SalesAsync(db, monthRange!, "day", ct);
        Add("dashboard-sales-vs-report", "فروش ماه داشبورد با گزارش فروش",
            sales.Totals.Net, dashboard.SalesThisMonth,
            "هر دو از تعریف بخش ۵٫۲ سند طراحی می‌آیند.");
        Add("dashboard-receivables-vs-aging",
            "طلب داشبورد با سن طلب مشتریان",
            customerAging.Totals.TotalOpen, dashboard.ReceivablesTotal,
            "جمع مانده‌ی فاکتورهای باز فروش.");
        Add("dashboard-payables-vs-aging",
            "بدهی داشبورد با سن بدهی تأمین‌کنندگان",
            supplierAging.Totals.TotalOpen, dashboard.PayablesTotal,
            "جمع مانده‌ی فاکتورهای باز خرید.");
        Add("dashboard-cashflow-vs-report",
            "گردش نقدی خالص ماه داشبورد با گزارش گردش نقدی",
            cashFlow.NetCashFlow, dashboard.NetCashFlowThisMonth,
            "هر دو از تعریف بخش ۵٫۱ سند طراحی می‌آیند.");
        var seriesSales = dashboard.DailySeries.Sum(p => p.Sales);
        Add("dashboard-series-vs-sales",
            "جمع سری روزانه‌ی فروش با فروش ماه",
            dashboard.SalesThisMonth, seriesSales,
            "نمودار روزانه باید دقیقاً به شاخص فروش برسد.");

        return new ReconciliationReport(DateTime.UtcNow,
            checks.All(c => c.Ok), checks);
    }
}
