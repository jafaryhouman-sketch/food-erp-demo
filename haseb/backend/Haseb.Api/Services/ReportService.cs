using System.Globalization;
using System.Text;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// گزارش‌های مالی و عملیاتی فاز B (سند طراحی
// docs/design/finance-reports-fa.md بخش ۵). همه‌ی جمع‌ها سمت سرور و از
// روی همان اسناد اصلی محاسبه می‌شوند؛ هیچ جمعی در مرورگر حساب نمی‌شود
// و هیچ ستون مانده‌ی دستی خوانده نمی‌شود. سند برگشت‌خورده و ردیف
// برگشتی در جمع‌ها خنثی می‌شوند. گزارش مالیاتی فقط اطلاع‌رسانی است و
// اظهارنامه یا تکلیف مالیاتی نیست؛ روش ارزش‌گذاری موجودی هنوز تصمیم
// باز است و ارزش انبار با بهای واحد بچ و با همین برچسب گزارش می‌شود.

public record ReportRange(DateTime From, DateTime ToExclusive)
{
    public DateOnly FromDate => DateOnly.FromDateTime(From);
    public DateOnly ToDate => DateOnly.FromDateTime(ToExclusive.AddDays(-1));
}

// بازه‌ی گزارش بر اساس تاریخ سند؛ ورودی API میلادی است و نمایش و
// انتخاب تاریخ در رابط کاربری جلالی انجام می‌شود.
public static class ReportRanges
{
    public static (ReportRange? Range, string? Error) Normalize(
        DateTime? from, DateTime? to)
    {
        var toDate = (to ?? DateTime.UtcNow).Date;
        var fromDate = (from ?? toDate.AddDays(-29)).Date;
        if (fromDate > toDate)
            return (null, "تاریخ شروع گزارش نمی‌تواند بعد از تاریخ پایان باشد.");
        if ((toDate - fromDate).TotalDays > 731)
            return (null, "بازه‌ی گزارش حداکثر دو سال می‌تواند باشد؛ بازه‌ی کوتاه‌تری انتخاب کنید.");
        return (new ReportRange(
            DateTime.SpecifyKind(fromDate, DateTimeKind.Utc),
            DateTime.SpecifyKind(toDate.AddDays(1), DateTimeKind.Utc)), null);
    }
}

public record AgingRow(
    int PartyId, string PartyCode, string PartyName,
    decimal Current, decimal Days1To30, decimal Days31To60,
    decimal Days61To90, decimal Over90, decimal TotalOpen,
    decimal OverdueTotal, int OpenInvoiceCount, decimal UnappliedCredit,
    decimal Balance);

public record AgingReport(
    string Kind, DateOnly AsOf, IReadOnlyList<AgingRow> Rows,
    AgingRow Totals);

public record DueInvoiceRow(
    int PartyId, string PartyCode, string PartyName, int InvoiceId,
    string InvoiceNumber, DateOnly DueDate, int AgeDays, string Bucket,
    decimal GrandTotal, decimal AmountPaid, decimal AmountRemaining);

public record SalesReportRow(
    string Key, string Label, int DocumentCount, decimal Quantity,
    decimal Gross, decimal Discount, decimal Tax, decimal GrandTotal,
    decimal Returns, decimal Net);

public record SalesReport(
    DateOnly From, DateOnly To, string GroupBy,
    IReadOnlyList<SalesReportRow> Rows, SalesReportRow Totals,
    decimal NetSalesExcludingTax, decimal CostOfGoodsSold,
    decimal ReturnCost, decimal NetCostOfGoodsSold,
    decimal GrossProfit, decimal? GrossMarginPercent,
    decimal UnknownCostQuantity, int UnknownCostLineCount,
    bool GrossProfitIncomplete);

public record PurchaseReportRow(
    string Key, string Label, int DocumentCount, decimal Quantity,
    decimal Gross, decimal Discount, decimal Tax, decimal GrandTotal,
    decimal CreditNotes, decimal ReturnCredits, decimal Net);

public record CategoryTotalRow(
    int? CategoryId, string CategoryName, decimal Amount, int DocumentCount);

public record PurchaseReport(
    DateOnly From, DateOnly To, string GroupBy,
    IReadOnlyList<PurchaseReportRow> Rows, PurchaseReportRow Totals,
    IReadOnlyList<CategoryTotalRow> ExpensesByCategory,
    IReadOnlyList<CategoryTotalRow> IncomeByCategory);

public record CashFlowTypeRow(
    string EntryType, string EntryTypeLabel, decimal Inflow,
    decimal Outflow, decimal Net, int EntryCount);

public record CashFlowReport(
    DateOnly From, DateOnly To, int? TreasuryAccountId,
    decimal OpeningBalance, decimal Inflow, decimal Outflow,
    decimal NetCashFlow, decimal TransfersNet, decimal OpeningDocuments,
    decimal ClosingBalance, IReadOnlyList<CashFlowTypeRow> ByType,
    IReadOnlyList<CategoryTotalRow> ExpensesByCategory,
    IReadOnlyList<CategoryTotalRow> IncomeByCategory);

public record InventoryValuationRow(
    int WarehouseId, string WarehouseCode, string WarehouseName,
    string WarehouseType, int ProductId, string ProductCode,
    string ProductName, string Unit, string BatchCode,
    DateOnly? ExpiryDate, decimal Quantity, decimal ReservedQuantity,
    decimal? UnitCost, decimal? Value);

public record InventoryValuationReport(
    IReadOnlyList<InventoryValuationRow> Rows, decimal TotalValue,
    decimal UnknownCostQuantity, int UnknownCostRowCount,
    IReadOnlyList<CategoryTotalRow> ByWarehouse);

public record StockMovementSummaryRow(
    string MovementType, string MovementTypeLabel, string Direction,
    int MovementCount, decimal TotalQuantity);

public record StockMovementProductRow(
    int ProductId, string ProductCode, string ProductName, string Unit,
    decimal InQuantity, decimal OutQuantity, decimal NetQuantity);

public record StockMovementReport(
    DateOnly From, DateOnly To,
    IReadOnlyList<StockMovementSummaryRow> ByType,
    IReadOnlyList<StockMovementProductRow> ByProduct);

public record TaxSummaryReport(
    DateOnly From, DateOnly To, decimal SalesTax,
    decimal SalesReturnTax, decimal CollectedNet, decimal PurchaseTax,
    decimal PurchaseCreditNoteTax, decimal PurchaseReturnTax,
    decimal PaidNet, decimal NetTaxEstimate, string Note);

public static class ReportService
{
    public static readonly string[] BucketLabels =
        ["سررسیدنشده", "۱ تا ۳۰ روز گذشته", "۳۱ تا ۶۰ روز گذشته",
         "۶۱ تا ۹۰ روز گذشته", "بیش از ۹۰ روز گذشته"];

    // سن بدهی/طلب: امروز − سررسید (روز)؛ سطل‌ها طبق سند طراحی بخش ۵٫۴.
    public static int BucketIndex(int ageDays) => ageDays switch
    {
        <= 0 => 0,
        <= 30 => 1,
        <= 60 => 2,
        <= 90 => 3,
        _ => 4
    };

    private static decimal Money(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    // ---- سن طلب مشتریان و سن بدهی تأمین‌کنندگان ----

    // branchId: ایزولاسیون شعبه‌ای؛ خالی یعنی همه‌ی شعبه‌ها.
    public static async Task<AgingReport> CustomerAgingAsync(
        HasebDbContext db, DateOnly asOf, CancellationToken ct = default,
        int? branchId = null)
    {
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Include(i => i.Customer)
            .Where(i => branchId == null || i.Customer!.BranchId == branchId)
            .ToListAsync(ct);
        var paid = await FulfillmentService.InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);
        var open = invoices
            .Select(i => (Invoice: i,
                Remaining: i.GrandTotal - Math.Min(paid[i.Id], i.GrandTotal)))
            .Where(x => x.Remaining > 0).ToList();

        // مشتری دارای پیش‌دریافت بدون فاکتور باز هم در گزارش می‌آید تا
        // بستانکاری مصرف‌نشده گم نشود.
        var candidateIds = open.Select(x => x.Invoice.CustomerId)
            .Union(await db.CustomerPayments.AsNoTracking()
                .Where(p => !p.IsReversed).Select(p => p.CustomerId)
                .Distinct().ToListAsync(ct))
            .Union(await db.SalesReturns.AsNoTracking()
                .Where(r => r.Status == SalesReturnStatuses.Approved
                    && r.CreditAmount > 0)
                .Select(r => r.CustomerId).Distinct().ToListAsync(ct))
            .ToList();
        var customers = await db.Customers.AsNoTracking()
            .Where(c => candidateIds.Contains(c.Id)
                && (branchId == null || c.BranchId == branchId))
            .ToDictionaryAsync(c => c.Id, ct);

        var rows = new List<AgingRow>();
        foreach (var customerId in candidateIds)
        {
            if (!customers.TryGetValue(customerId, out var customer))
                continue;
            var buckets = new decimal[5];
            var mine = open.Where(x => x.Invoice.CustomerId == customerId)
                .ToList();
            foreach (var (invoice, remaining) in mine)
            {
                var age = asOf.DayNumber
                    - DateOnly.FromDateTime(invoice.DueDate).DayNumber;
                buckets[BucketIndex(age)] += remaining;
            }
            var financials = await FulfillmentService
                .ComputeFinancialsAsync(db, customerId, ct);
            if (mine.Count == 0 && financials.UnappliedCredit <= 0)
                continue;
            rows.Add(new AgingRow(customer.Id, customer.Code, customer.Name,
                buckets[0], buckets[1], buckets[2], buckets[3], buckets[4],
                buckets.Sum(), buckets.Skip(1).Sum(), mine.Count,
                financials.UnappliedCredit, financials.Balance));
        }
        rows = rows.OrderByDescending(r => r.TotalOpen)
            .ThenBy(r => r.PartyName).ToList();
        return new AgingReport("customer", asOf, rows, TotalsOf(rows));
    }

    public static async Task<AgingReport> SupplierAgingAsync(
        HasebDbContext db, DateOnly asOf, CancellationToken ct = default)
    {
        var invoices = await db.PurchaseInvoices.AsNoTracking()
            .Include(i => i.Supplier)
            .Where(i => i.DocumentType == PurchaseInvoiceDocumentTypes.Invoice
                && i.Status == PurchaseInvoiceStatuses.Finalized)
            .ToListAsync(ct);
        var paid = await SupplierFinanceService.InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);
        var open = invoices
            .Select(i => (Invoice: i,
                Remaining: i.GrandTotal - Math.Min(paid[i.Id], i.GrandTotal)))
            .Where(x => x.Remaining > 0).ToList();

        var candidateIds = open.Select(x => x.Invoice.SupplierId)
            .Union(await db.SupplierPayments.AsNoTracking()
                .Where(p => !p.IsReversed).Select(p => p.SupplierId)
                .Distinct().ToListAsync(ct))
            .Union(await db.PurchaseReturns.AsNoTracking()
                .Where(r => r.Status == PurchaseReturnStatuses.Approved
                    && r.CreditAmount > 0)
                .Select(r => r.SupplierId).Distinct().ToListAsync(ct))
            .ToList();
        var suppliers = await db.Suppliers.AsNoTracking()
            .Where(s => candidateIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, ct);

        var rows = new List<AgingRow>();
        foreach (var supplierId in candidateIds)
        {
            if (!suppliers.TryGetValue(supplierId, out var supplier))
                continue;
            var buckets = new decimal[5];
            var mine = open.Where(x => x.Invoice.SupplierId == supplierId)
                .ToList();
            foreach (var (invoice, remaining) in mine)
                buckets[BucketIndex(asOf.DayNumber - invoice.DueDate.DayNumber)]
                    += remaining;
            var payable = await SupplierFinanceService
                .ComputePayableAsync(db, supplierId, ct);
            var unapplied = payable?.PrepaymentBalance ?? 0m;
            if (mine.Count == 0 && unapplied <= 0)
                continue;
            rows.Add(new AgingRow(supplier.Id, supplier.Code, supplier.Name,
                buckets[0], buckets[1], buckets[2], buckets[3], buckets[4],
                buckets.Sum(), buckets.Skip(1).Sum(), mine.Count,
                unapplied, payable?.PayableBalance ?? 0m));
        }
        rows = rows.OrderByDescending(r => r.TotalOpen)
            .ThenBy(r => r.PartyName).ToList();
        return new AgingReport("supplier", asOf, rows, TotalsOf(rows));
    }

    private static AgingRow TotalsOf(IReadOnlyList<AgingRow> rows) => new(
        0, "", "جمع کل",
        rows.Sum(r => r.Current), rows.Sum(r => r.Days1To30),
        rows.Sum(r => r.Days31To60), rows.Sum(r => r.Days61To90),
        rows.Sum(r => r.Over90), rows.Sum(r => r.TotalOpen),
        rows.Sum(r => r.OverdueTotal), rows.Sum(r => r.OpenInvoiceCount),
        rows.Sum(r => r.UnappliedCredit), rows.Sum(r => r.Balance));

    // فاکتورهای باز سررسیدگذشته و نزدیک سررسید (تا N روز آینده).
    public static async Task<List<DueInvoiceRow>> CustomerDueAsync(
        HasebDbContext db, DateOnly asOf, int withinDays,
        CancellationToken ct = default, int? branchId = null)
    {
        var limit = asOf.AddDays(Math.Clamp(withinDays, 0, 365));
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Include(i => i.Customer)
            .Where(i => (branchId == null || i.Customer!.BranchId == branchId)
                && i.DueDate < limit.AddDays(1)
                .ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
            .ToListAsync(ct);
        var paid = await FulfillmentService.InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);
        return invoices
            .Select(i => (Invoice: i, Paid: Math.Min(paid[i.Id], i.GrandTotal)))
            .Where(x => x.Invoice.GrandTotal - x.Paid > 0)
            .Select(x =>
            {
                var due = DateOnly.FromDateTime(x.Invoice.DueDate);
                var age = asOf.DayNumber - due.DayNumber;
                return new DueInvoiceRow(x.Invoice.CustomerId,
                    x.Invoice.Customer?.Code ?? "",
                    x.Invoice.Customer?.Name ?? "", x.Invoice.Id,
                    x.Invoice.InvoiceNumber, due, age,
                    BucketLabels[BucketIndex(age)], x.Invoice.GrandTotal,
                    x.Paid, x.Invoice.GrandTotal - x.Paid);
            })
            .OrderBy(r => r.DueDate).ThenBy(r => r.InvoiceId).ToList();
    }

    public static async Task<List<DueInvoiceRow>> SupplierDueAsync(
        HasebDbContext db, DateOnly asOf, int withinDays,
        CancellationToken ct = default)
    {
        var limit = asOf.AddDays(Math.Clamp(withinDays, 0, 365));
        var invoices = await db.PurchaseInvoices.AsNoTracking()
            .Include(i => i.Supplier)
            .Where(i => i.DocumentType == PurchaseInvoiceDocumentTypes.Invoice
                && i.Status == PurchaseInvoiceStatuses.Finalized
                && i.DueDate <= limit)
            .ToListAsync(ct);
        var paid = await SupplierFinanceService.InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);
        return invoices
            .Select(i => (Invoice: i, Paid: Math.Min(paid[i.Id], i.GrandTotal)))
            .Where(x => x.Invoice.GrandTotal - x.Paid > 0)
            .Select(x =>
            {
                var age = asOf.DayNumber - x.Invoice.DueDate.DayNumber;
                return new DueInvoiceRow(x.Invoice.SupplierId,
                    x.Invoice.Supplier?.Code ?? "",
                    x.Invoice.Supplier?.Name ?? "", x.Invoice.Id,
                    x.Invoice.InvoiceNumber, x.Invoice.DueDate, age,
                    BucketLabels[BucketIndex(age)], x.Invoice.GrandTotal,
                    x.Paid, x.Invoice.GrandTotal - x.Paid);
            })
            .OrderBy(r => r.DueDate).ThenBy(r => r.InvoiceId).ToList();
    }

    // ---- فروش و سود ناخالص (بخش ۵٫۲) ----

    // سهم بدون مالیات بستانکاری مرجوعی: بستانکاری سهمی از جمع ردیف
    // سفارش (با مالیات) است، پس سهم مالیات با همان نسبت ردیف جدا
    // می‌شود؛ حدس نرخ تازه‌ای زده نمی‌شود.
    private static async Task<(decimal ExTax, decimal Tax)>
        SalesReturnTaxSplitAsync(
            HasebDbContext db, IReadOnlyList<SalesReturn> returns,
            CancellationToken ct)
    {
        if (returns.Count == 0)
            return (0m, 0m);
        var lineIds = returns.SelectMany(r => r.Lines)
            .Select(l => l.SalesOrderLineId).Distinct().ToList();
        var orderLines = await db.SalesOrderLines.AsNoTracking()
            .Where(l => lineIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, ct);
        decimal exTax = 0m, tax = 0m;
        foreach (var line in returns.SelectMany(r => r.Lines))
        {
            if (orderLines.TryGetValue(line.SalesOrderLineId, out var ol)
                && ol.LineTotal > 0)
            {
                var lineTax = Money(line.CreditAmount
                    * ol.LineTaxAmount / ol.LineTotal);
                tax += lineTax;
                exTax += line.CreditAmount - lineTax;
            }
            else
                exTax += line.CreditAmount;
        }
        return (exTax, tax);
    }

    private static async Task<List<SalesReturn>> ApprovedSalesReturnsAsync(
        HasebDbContext db, ReportRange range, CancellationToken ct)
    {
        var returns = await db.SalesReturns.AsNoTracking()
            .Include(r => r.Customer)
            .Include(r => r.Lines).ThenInclude(l => l.Product)
            .Include(r => r.Lines).ThenInclude(l => l.StockBatch)
            .Where(r => r.Status == SalesReturnStatuses.Approved)
            .ToListAsync(ct);
        return returns.Where(r =>
        {
            var at = r.InspectedAt ?? r.CreatedAt;
            return at >= range.From && at < range.ToExclusive;
        }).ToList();
    }

    public static async Task<SalesReport> SalesAsync(
        HasebDbContext db, ReportRange range, string groupBy,
        CancellationToken ct = default, int? branchId = null)
    {
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Include(i => i.Customer)
            .Include(i => i.Lines).ThenInclude(l => l.Product)
            .Where(i => i.IssuedAt >= range.From
                && i.IssuedAt < range.ToExclusive
                && (branchId == null || i.Customer!.BranchId == branchId))
            .ToListAsync(ct);
        var returns = (await ApprovedSalesReturnsAsync(db, range, ct))
            .Where(r => branchId == null || r.Customer?.BranchId == branchId)
            .ToList();
        var (returnsExTax, _) =
            await SalesReturnTaxSplitAsync(db, returns, ct);

        var totals = new SalesReportRow("", "جمع کل", invoices.Count,
            invoices.SelectMany(i => i.Lines).Sum(l => l.Quantity),
            invoices.Sum(i => i.Subtotal),
            invoices.Sum(i => i.LineDiscountTotal + i.OrderDiscountTotal),
            invoices.Sum(i => i.TaxTotal),
            invoices.Sum(i => i.GrandTotal),
            returns.Sum(r => r.CreditAmount), 0m);
        totals = totals with { Net = totals.GrandTotal - totals.Returns };
        var netExTax = totals.GrandTotal - totals.Tax - returnsExTax;

        // بهای تمام‌شده از بچ تحویل‌شده‌ی همان فاکتورها؛ ردیف بدون
        // بهای بچ جدا شمرده می‌شود و سود «ناقص» برچسب می‌خورد.
        var deliveryIds = invoices.Select(i => i.SalesDeliveryId)
            .Distinct().ToList();
        var deliveryLines = await db.SalesDeliveryLines.AsNoTracking()
            .Include(l => l.StockBatch)
            .Where(l => deliveryIds.Contains(l.SalesDeliveryId))
            .ToListAsync(ct);
        decimal cogs = 0m, unknownQty = 0m;
        var unknownLines = 0;
        foreach (var line in deliveryLines)
        {
            if (line.StockBatch?.UnitCost is { } cost)
                cogs += Money(line.Quantity * cost);
            else
            {
                unknownQty += line.Quantity;
                unknownLines++;
            }
        }
        decimal returnCost = 0m;
        foreach (var line in returns.SelectMany(r => r.Lines))
        {
            var accepted = line.AcceptedQuantity ?? 0m;
            if (accepted <= 0)
                continue;
            if (line.StockBatch?.UnitCost is { } cost)
                returnCost += Money(accepted * cost);
            else
            {
                unknownQty += accepted;
                unknownLines++;
            }
        }
        var netCogs = cogs - returnCost;
        var grossProfit = netExTax - netCogs;

        List<SalesReportRow> rows;
        if (groupBy == "product")
        {
            var byProduct = invoices.SelectMany(i => i.Lines)
                .GroupBy(l => l.ProductId)
                .ToDictionary(g => g.Key, g => new SalesReportRow(
                    g.Key.ToString(),
                    $"{g.First().Product?.Code} — {g.First().Product?.Name}",
                    g.Select(l => l.SalesInvoiceId).Distinct().Count(),
                    g.Sum(l => l.Quantity), g.Sum(l => l.LineSubtotal),
                    g.Sum(l => l.LineDiscountAmount
                        + l.OrderDiscountAllocated),
                    g.Sum(l => l.LineTaxAmount), g.Sum(l => l.LineTotal),
                    0m, 0m));
            foreach (var line in returns.SelectMany(r => r.Lines))
            {
                byProduct.TryGetValue(line.ProductId, out var row);
                row ??= new SalesReportRow(line.ProductId.ToString(),
                    $"{line.Product?.Code} — {line.Product?.Name}",
                    0, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
                byProduct[line.ProductId] = row with
                {
                    Returns = row.Returns + line.CreditAmount
                };
            }
            rows = byProduct.Values
                .Select(r => r with { Net = r.GrandTotal - r.Returns })
                .OrderByDescending(r => r.Net).ToList();
        }
        else if (groupBy == "customer")
        {
            var byCustomer = invoices.GroupBy(i => i.CustomerId)
                .ToDictionary(g => g.Key, g => new SalesReportRow(
                    g.Key.ToString(),
                    $"{g.First().Customer?.Code} — {g.First().Customer?.Name}",
                    g.Count(),
                    g.SelectMany(i => i.Lines).Sum(l => l.Quantity),
                    g.Sum(i => i.Subtotal),
                    g.Sum(i => i.LineDiscountTotal + i.OrderDiscountTotal),
                    g.Sum(i => i.TaxTotal), g.Sum(i => i.GrandTotal),
                    0m, 0m));
            foreach (var salesReturn in returns)
            {
                byCustomer.TryGetValue(salesReturn.CustomerId, out var row);
                row ??= new SalesReportRow(
                    salesReturn.CustomerId.ToString(),
                    $"{salesReturn.Customer?.Code} — {salesReturn.Customer?.Name}",
                    0, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
                byCustomer[salesReturn.CustomerId] = row with
                {
                    Returns = row.Returns + salesReturn.CreditAmount
                };
            }
            rows = byCustomer.Values
                .Select(r => r with { Net = r.GrandTotal - r.Returns })
                .OrderByDescending(r => r.Net).ToList();
        }
        else
        {
            groupBy = "day";
            var byDay = invoices
                .GroupBy(i => DateOnly.FromDateTime(i.IssuedAt))
                .ToDictionary(g => g.Key, g => new SalesReportRow(
                    g.Key.ToString("yyyy-MM-dd"),
                    g.Key.ToString("yyyy-MM-dd"), g.Count(),
                    g.SelectMany(i => i.Lines).Sum(l => l.Quantity),
                    g.Sum(i => i.Subtotal),
                    g.Sum(i => i.LineDiscountTotal + i.OrderDiscountTotal),
                    g.Sum(i => i.TaxTotal), g.Sum(i => i.GrandTotal),
                    0m, 0m));
            foreach (var salesReturn in returns)
            {
                var day = DateOnly.FromDateTime(
                    salesReturn.InspectedAt ?? salesReturn.CreatedAt);
                byDay.TryGetValue(day, out var row);
                row ??= new SalesReportRow(day.ToString("yyyy-MM-dd"),
                    day.ToString("yyyy-MM-dd"), 0, 0m, 0m, 0m, 0m, 0m,
                    0m, 0m);
                byDay[day] = row with
                {
                    Returns = row.Returns + salesReturn.CreditAmount
                };
            }
            rows = byDay.OrderBy(kv => kv.Key).Select(kv => kv.Value)
                .Select(r => r with { Net = r.GrandTotal - r.Returns })
                .ToList();
        }

        return new SalesReport(range.FromDate, range.ToDate, groupBy, rows,
            totals, netExTax, cogs, returnCost, netCogs, grossProfit,
            netExTax > 0 ? Money(grossProfit / netExTax * 100m) : null,
            unknownQty, unknownLines, unknownLines > 0);
    }

    // ---- خرید و هزینه (بخش ۵٫۳) ----

    private static async Task<List<CategoryTotalRow>>
        DocumentCategoriesAsync(
            HasebDbContext db, ReportRange range, string documentType,
            CancellationToken ct)
    {
        var documents = await db.FinancialDocuments.AsNoTracking()
            .Include(d => d.FinanceCategory)
            .Where(d => d.Type == documentType
                && d.Status == FinancialDocumentStatuses.Finalized
                && d.DocumentDate >= range.From
                && d.DocumentDate < range.ToExclusive)
            .ToListAsync(ct);
        return documents.GroupBy(d => d.FinanceCategoryId)
            .Select(g => new CategoryTotalRow(g.Key,
                g.First().FinanceCategory?.Name ?? "بدون دسته‌بندی",
                g.Sum(d => d.Amount), g.Count()))
            .OrderByDescending(r => r.Amount).ToList();
    }

    public static async Task<PurchaseReport> PurchasesAsync(
        HasebDbContext db, ReportRange range, string groupBy,
        CancellationToken ct = default)
    {
        var documents = await db.PurchaseInvoices.AsNoTracking()
            .Include(i => i.Supplier)
            .Include(i => i.Lines).ThenInclude(l => l.Product)
            .Where(i => i.IssueDate >= range.FromDate
                && i.IssueDate <= range.ToDate)
            .ToListAsync(ct);
        var invoices = documents.Where(d =>
            d.DocumentType == PurchaseInvoiceDocumentTypes.Invoice).ToList();
        var creditNotes = documents.Where(d =>
            d.DocumentType == PurchaseInvoiceDocumentTypes.CreditNote)
            .ToList();
        var returns = await db.PurchaseReturns.AsNoTracking()
            .Include(r => r.Supplier)
            .Include(r => r.Lines).ThenInclude(l => l.Product)
            .Where(r => r.Status == PurchaseReturnStatuses.Approved
                && r.DecidedAt >= range.From
                && r.DecidedAt < range.ToExclusive)
            .ToListAsync(ct);

        var totals = new PurchaseReportRow("", "جمع کل", invoices.Count,
            invoices.SelectMany(i => i.Lines).Sum(l => l.BaseQuantity),
            invoices.Sum(i => i.Subtotal),
            invoices.Sum(i => i.DiscountTotal),
            invoices.Sum(i => i.TaxTotal),
            invoices.Sum(i => i.GrandTotal),
            creditNotes.Sum(i => i.GrandTotal),
            returns.Sum(r => r.CreditAmount), 0m);
        totals = totals with
        {
            Net = totals.GrandTotal - totals.CreditNotes
                - totals.ReturnCredits
        };

        List<PurchaseReportRow> rows;
        if (groupBy == "product")
        {
            // ردیف فاکتور مثبت و ردیف سند برگشتی منفی شمرده می‌شود تا
            // جمع ردیف‌های کالا با جمع کل آشتی کند.
            var byProduct = new Dictionary<int, PurchaseReportRow>();
            void AddLine(PurchaseInvoiceLine line, int sign)
            {
                byProduct.TryGetValue(line.ProductId, out var row);
                row ??= new PurchaseReportRow(line.ProductId.ToString(),
                    $"{line.Product?.Code} — {line.Product?.Name}",
                    0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
                byProduct[line.ProductId] = row with
                {
                    Quantity = row.Quantity + sign * line.BaseQuantity,
                    Gross = row.Gross + sign * line.LineSubtotal,
                    Discount = row.Discount
                        + sign * line.LineDiscountAmount,
                    Tax = row.Tax + sign * line.LineTaxAmount,
                    GrandTotal = row.GrandTotal + sign * line.LineTotal
                };
            }
            foreach (var line in invoices.SelectMany(i => i.Lines))
                AddLine(line, 1);
            foreach (var line in creditNotes.SelectMany(i => i.Lines))
                AddLine(line, -1);
            foreach (var line in returns.SelectMany(r => r.Lines))
            {
                byProduct.TryGetValue(line.ProductId, out var row);
                row ??= new PurchaseReportRow(line.ProductId.ToString(),
                    $"{line.Product?.Code} — {line.Product?.Name}",
                    0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
                byProduct[line.ProductId] = row with
                {
                    ReturnCredits = row.ReturnCredits + line.CreditAmount
                };
            }
            rows = byProduct.Values
                .Select(r => r with
                {
                    Net = r.GrandTotal - r.CreditNotes - r.ReturnCredits
                })
                .OrderByDescending(r => r.Net).ToList();
        }
        else if (groupBy == "day")
        {
            var byDay = invoices.GroupBy(i => i.IssueDate)
                .ToDictionary(g => g.Key, g => new PurchaseReportRow(
                    g.Key.ToString("yyyy-MM-dd"),
                    g.Key.ToString("yyyy-MM-dd"), g.Count(),
                    g.SelectMany(i => i.Lines).Sum(l => l.BaseQuantity),
                    g.Sum(i => i.Subtotal), g.Sum(i => i.DiscountTotal),
                    g.Sum(i => i.TaxTotal), g.Sum(i => i.GrandTotal),
                    0m, 0m, 0m));
            foreach (var note in creditNotes)
            {
                byDay.TryGetValue(note.IssueDate, out var row);
                row ??= new PurchaseReportRow(
                    note.IssueDate.ToString("yyyy-MM-dd"),
                    note.IssueDate.ToString("yyyy-MM-dd"),
                    0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
                byDay[note.IssueDate] = row with
                {
                    CreditNotes = row.CreditNotes + note.GrandTotal
                };
            }
            foreach (var purchaseReturn in returns)
            {
                var day = DateOnly.FromDateTime(
                    purchaseReturn.DecidedAt ?? purchaseReturn.CreatedAt);
                byDay.TryGetValue(day, out var row);
                row ??= new PurchaseReportRow(day.ToString("yyyy-MM-dd"),
                    day.ToString("yyyy-MM-dd"), 0, 0m, 0m, 0m, 0m, 0m,
                    0m, 0m, 0m);
                byDay[day] = row with
                {
                    ReturnCredits = row.ReturnCredits
                        + purchaseReturn.CreditAmount
                };
            }
            rows = byDay.OrderBy(kv => kv.Key).Select(kv => kv.Value)
                .Select(r => r with
                {
                    Net = r.GrandTotal - r.CreditNotes - r.ReturnCredits
                }).ToList();
        }
        else
        {
            groupBy = "supplier";
            var bySupplier = invoices.GroupBy(i => i.SupplierId)
                .ToDictionary(g => g.Key, g => new PurchaseReportRow(
                    g.Key.ToString(),
                    $"{g.First().Supplier?.Code} — {g.First().Supplier?.Name}",
                    g.Count(),
                    g.SelectMany(i => i.Lines).Sum(l => l.BaseQuantity),
                    g.Sum(i => i.Subtotal), g.Sum(i => i.DiscountTotal),
                    g.Sum(i => i.TaxTotal), g.Sum(i => i.GrandTotal),
                    0m, 0m, 0m));
            foreach (var note in creditNotes)
            {
                bySupplier.TryGetValue(note.SupplierId, out var row);
                row ??= new PurchaseReportRow(note.SupplierId.ToString(),
                    $"{note.Supplier?.Code} — {note.Supplier?.Name}",
                    0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
                bySupplier[note.SupplierId] = row with
                {
                    CreditNotes = row.CreditNotes + note.GrandTotal
                };
            }
            foreach (var purchaseReturn in returns)
            {
                bySupplier.TryGetValue(purchaseReturn.SupplierId,
                    out var row);
                row ??= new PurchaseReportRow(
                    purchaseReturn.SupplierId.ToString(),
                    $"{purchaseReturn.Supplier?.Code} — {purchaseReturn.Supplier?.Name}",
                    0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
                bySupplier[purchaseReturn.SupplierId] = row with
                {
                    ReturnCredits = row.ReturnCredits
                        + purchaseReturn.CreditAmount
                };
            }
            rows = bySupplier.Values
                .Select(r => r with
                {
                    Net = r.GrandTotal - r.CreditNotes - r.ReturnCredits
                })
                .OrderByDescending(r => r.Net).ToList();
        }

        return new PurchaseReport(range.FromDate, range.ToDate, groupBy,
            rows, totals,
            await DocumentCategoriesAsync(db, range,
                FinancialDocumentTypes.Expense, ct),
            await DocumentCategoriesAsync(db, range,
                FinancialDocumentTypes.Income, ct));
    }

    // ---- گردش نقدی (بخش ۵٫۱) ----

    private static bool IsTransferOrOpening(string entryType) =>
        entryType is FinancialEntryTypes.TransferIn
            or FinancialEntryTypes.TransferOut
            or FinancialEntryTypes.TransferInReversal
            or FinancialEntryTypes.TransferOutReversal
            or FinancialEntryTypes.Opening
            or FinancialEntryTypes.OpeningReversal;

    public static async Task<CashFlowReport> CashFlowAsync(
        HasebDbContext db, ReportRange range, int? treasuryAccountId,
        CancellationToken ct = default)
    {
        var query = db.FinancialEntries.AsNoTracking()
            .Include(e => e.FinanceCategory).AsQueryable();
        if (treasuryAccountId is not null)
            query = query.Where(e =>
                e.TreasuryAccountId == treasuryAccountId);
        var openingBalance = await query
            .Where(e => e.EntryDate < range.From)
            .SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        var entries = await query
            .Where(e => e.EntryDate >= range.From
                && e.EntryDate < range.ToExclusive)
            .ToListAsync(ct);

        var operating = entries
            .Where(e => !IsTransferOrOpening(e.EntryType)).ToList();
        var inflow = operating.Where(e => e.Amount > 0).Sum(e => e.Amount);
        var outflow = -operating.Where(e => e.Amount < 0)
            .Sum(e => e.Amount);
        var transfersNet = entries.Where(e => e.EntryType is
                FinancialEntryTypes.TransferIn
                or FinancialEntryTypes.TransferOut
                or FinancialEntryTypes.TransferInReversal
                or FinancialEntryTypes.TransferOutReversal)
            .Sum(e => e.Amount);
        var openingDocuments = entries.Where(e => e.EntryType is
                FinancialEntryTypes.Opening
                or FinancialEntryTypes.OpeningReversal)
            .Sum(e => e.Amount);
        var net = inflow - outflow;
        var closing = openingBalance + net + transfersNet
            + openingDocuments;

        var byType = entries.GroupBy(e => e.EntryType)
            .Select(g => new CashFlowTypeRow(g.Key,
                FinancialEntryTypes.Label(g.Key),
                g.Where(e => e.Amount > 0).Sum(e => e.Amount),
                -g.Where(e => e.Amount < 0).Sum(e => e.Amount),
                g.Sum(e => e.Amount), g.Count()))
            .OrderBy(r => r.EntryType).ToList();

        // تفکیک دسته‌ای از روی ردیف دفتر (با برگشت‌ها خنثی‌شده) تا با
        // ورودی/خروجی گردش نقدی آشتی کند.
        List<CategoryTotalRow> ByCategory(string positive, string negative)
        {
            return entries
                .Where(e => e.EntryType == positive
                    || e.EntryType == negative)
                .GroupBy(e => e.FinanceCategoryId)
                .Select(g => new CategoryTotalRow(g.Key,
                    g.First().FinanceCategory?.Name ?? "بدون دسته‌بندی",
                    Math.Abs(g.Sum(e => e.Amount)), g.Count()))
                .Where(r => r.Amount != 0)
                .OrderByDescending(r => r.Amount).ToList();
        }

        return new CashFlowReport(range.FromDate, range.ToDate,
            treasuryAccountId, openingBalance, inflow, outflow, net,
            transfersNet, openingDocuments, closing, byType,
            ByCategory(FinancialEntryTypes.Expense,
                FinancialEntryTypes.ExpenseReversal),
            ByCategory(FinancialEntryTypes.Income,
                FinancialEntryTypes.IncomeReversal));
    }

    // ---- موجودی و ارزش انبار (بخش ۵٫۵) ----

    public static async Task<InventoryValuationReport>
        InventoryValuationAsync(
            HasebDbContext db, CancellationToken ct = default,
            int? branchId = null)
    {
        var balances = await db.InventoryBalances.AsNoTracking()
            .Include(b => b.Warehouse)
            .Include(b => b.Product)
            .Include(b => b.StockBatch)
            .Where(b => b.Quantity > 0
                && (branchId == null || b.Warehouse!.BranchId == branchId))
            .ToListAsync(ct);
        var rows = balances.Select(b => new InventoryValuationRow(
                b.WarehouseId, b.Warehouse?.Code ?? "",
                b.Warehouse?.Name ?? "", b.Warehouse?.Type ?? "",
                b.ProductId, b.Product?.Code ?? "", b.Product?.Name ?? "",
                b.Product?.Unit ?? "", b.StockBatch?.BatchCode ?? "",
                b.StockBatch?.ExpiryDate, b.Quantity, b.ReservedQuantity,
                b.StockBatch?.UnitCost,
                b.StockBatch?.UnitCost is { } cost
                    ? Money(b.Quantity * cost) : null))
            .OrderBy(r => r.WarehouseName).ThenBy(r => r.ProductName)
            .ThenBy(r => r.BatchCode).ToList();
        var byWarehouse = rows.GroupBy(r => r.WarehouseId)
            .Select(g => new CategoryTotalRow(g.Key,
                $"{g.First().WarehouseCode} — {g.First().WarehouseName}",
                g.Sum(r => r.Value ?? 0m), g.Count()))
            .OrderByDescending(r => r.Amount).ToList();
        return new InventoryValuationReport(rows,
            rows.Sum(r => r.Value ?? 0m),
            rows.Where(r => r.UnitCost is null).Sum(r => r.Quantity),
            rows.Count(r => r.UnitCost is null), byWarehouse);
    }

    // ---- خلاصه‌ی گردش انبار ----

    public static string MovementTypeLabel(string movementType) =>
        movementType switch
        {
            MovementTypes.PurchaseReceipt => "رسید خرید",
            MovementTypes.PurchaseReturn => "برگشت به تأمین‌کننده",
            MovementTypes.SalesIssue => "خروج فروش",
            MovementTypes.TransferOut => "انتقال خروجی",
            MovementTypes.TransferIn => "انتقال ورودی",
            MovementTypes.ReturnToQuarantine => "برگشت به قرنطینه",
            MovementTypes.ReturnToStock => "بازگشت به موجودی",
            MovementTypes.AdjustmentIn => "تعدیل ورودی",
            MovementTypes.AdjustmentOut => "تعدیل خروجی",
            MovementTypes.ExpiryWriteOff => "ضایعات انقضا",
            MovementTypes.DamageWriteOff => "ضایعات آسیب",
            MovementTypes.OpeningBalance => "موجودی افتتاحیه",
            _ => movementType
        };

    public static async Task<StockMovementReport> StockMovementsAsync(
        HasebDbContext db, ReportRange range,
        CancellationToken ct = default, int? branchId = null)
    {
        var branchWarehouseIds = branchId is null ? null
            : await db.Warehouses.AsNoTracking()
                .Where(w => w.BranchId == branchId.Value)
                .Select(w => w.Id).ToListAsync(ct);
        var movements = await db.StockMovements.AsNoTracking()
            .Include(m => m.Product)
            .Where(m => m.CreatedAt >= range.From
                && m.CreatedAt < range.ToExclusive
                && (branchWarehouseIds == null
                    || branchWarehouseIds.Contains(m.WarehouseId)))
            .ToListAsync(ct);
        var byType = movements
            .GroupBy(m => (m.MovementType, m.Type))
            .Select(g => new StockMovementSummaryRow(g.Key.MovementType,
                MovementTypeLabel(g.Key.MovementType),
                g.Key.Type == "in" ? "ورود" : "خروج",
                g.Count(), g.Sum(m => m.Quantity)))
            .OrderBy(r => r.MovementType).ToList();
        var byProduct = movements.GroupBy(m => m.ProductId)
            .Select(g => new StockMovementProductRow(g.Key,
                g.First().Product?.Code ?? "",
                g.First().Product?.Name ?? "",
                g.First().Product?.Unit ?? "",
                g.Where(m => m.Type == "in").Sum(m => m.Quantity),
                g.Where(m => m.Type == "out").Sum(m => m.Quantity),
                g.Where(m => m.Type == "in").Sum(m => m.Quantity)
                    - g.Where(m => m.Type == "out").Sum(m => m.Quantity)))
            .OrderBy(r => r.ProductName).ToList();
        return new StockMovementReport(range.FromDate, range.ToDate,
            byType, byProduct);
    }

    // ---- خلاصه‌ی مالیات (فقط اطلاع‌رسانی) ----

    public static async Task<TaxSummaryReport> TaxSummaryAsync(
        HasebDbContext db, ReportRange range,
        CancellationToken ct = default)
    {
        var salesTax = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.IssuedAt >= range.From
                && i.IssuedAt < range.ToExclusive)
            .SumAsync(i => (decimal?)i.TaxTotal, ct) ?? 0m;
        var salesReturns = await ApprovedSalesReturnsAsync(db, range, ct);
        var (_, salesReturnTax) =
            await SalesReturnTaxSplitAsync(db, salesReturns, ct);

        var purchaseDocuments = await db.PurchaseInvoices.AsNoTracking()
            .Where(i => i.IssueDate >= range.FromDate
                && i.IssueDate <= range.ToDate)
            .ToListAsync(ct);
        var purchaseTax = purchaseDocuments
            .Where(d => d.DocumentType
                == PurchaseInvoiceDocumentTypes.Invoice)
            .Sum(d => d.TaxTotal);
        var creditNoteTax = purchaseDocuments
            .Where(d => d.DocumentType
                == PurchaseInvoiceDocumentTypes.CreditNote)
            .Sum(d => d.TaxTotal);
        var purchaseReturns = await db.PurchaseReturns.AsNoTracking()
            .Include(r => r.Lines)
            .Where(r => r.Status == PurchaseReturnStatuses.Approved
                && r.DecidedAt >= range.From
                && r.DecidedAt < range.ToExclusive)
            .ToListAsync(ct);
        // بستانکاری برگشت خرید با مالیات است؛ سهم مالیات از نرخ
        // عکس‌برداری‌شده‌ی همان ردیف جدا می‌شود.
        var purchaseReturnTax = purchaseReturns
            .SelectMany(r => r.Lines)
            .Sum(l => l.TaxRatePercent > 0
                ? Money(l.CreditAmount * l.TaxRatePercent
                    / (100m + l.TaxRatePercent))
                : 0m);

        var collected = salesTax - salesReturnTax;
        var paid = purchaseTax - creditNoteTax - purchaseReturnTax;
        return new TaxSummaryReport(range.FromDate, range.ToDate, salesTax,
            salesReturnTax, collected, purchaseTax, creditNoteTax,
            purchaseReturnTax, paid, collected - paid,
            "این خلاصه فقط اطلاع‌رسانی داخلی است و اظهارنامه یا تکلیف مالیاتی نیست؛ مالیات روی فاکتورها همان است که هنگام صدور عکس‌برداری شده و گزارش رسمی با سامانه‌ی حسابداری/مشاور مالیاتی است.");
    }

    // ---- خروجی CSV با سربرگ فارسی ----

    private static string CsvCell(object? value)
    {
        var text = value switch
        {
            null => "",
            decimal d => d.ToString("0.##", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd"),
            _ => value.ToString() ?? ""
        };
        return text.Contains(',') || text.Contains('"')
                || text.Contains('\n')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }

    private static string Csv(
        IEnumerable<string> headers,
        IEnumerable<IReadOnlyList<object?>> rows)
    {
        var builder = new StringBuilder();
        // BOM تا اکسل فارسی را درست باز کند.
        builder.Append('\uFEFF');
        builder.AppendLine(string.Join(",", headers.Select(CsvCell)));
        foreach (var row in rows)
            builder.AppendLine(string.Join(",", row.Select(CsvCell)));
        return builder.ToString();
    }

    // خروجی CSV هر گزارش از همان محاسبه‌ی گزارش ساخته می‌شود تا عدد
    // فایل با عدد صفحه یکی باشد. نام ناشناخته null برمی‌گرداند.
    public static async Task<(string FileName, string Content)?> CsvAsync(
        HasebDbContext db, string report, ReportRange range,
        string groupBy, DateOnly asOf, int withinDays,
        int? treasuryAccountId, CancellationToken ct = default,
        int? branchId = null)
    {
        switch (report)
        {
            case "customer-aging":
            case "supplier-aging":
            {
                var aging = report == "customer-aging"
                    ? await CustomerAgingAsync(db, asOf, ct, branchId)
                    : await SupplierAgingAsync(db, asOf, ct);
                var party = report == "customer-aging"
                    ? "مشتری" : "تأمین‌کننده";
                object?[] Row(AgingRow r) =>
                [
                    r.PartyCode, r.PartyName, r.Current, r.Days1To30,
                    r.Days31To60, r.Days61To90, r.Over90, r.TotalOpen,
                    r.OverdueTotal, r.OpenInvoiceCount, r.UnappliedCredit,
                    r.Balance
                ];
                return ($"{report}-{asOf:yyyy-MM-dd}.csv", Csv(
                    ["کد", party, "سررسیدنشده", "۱ تا ۳۰ روز گذشته",
                     "۳۱ تا ۶۰ روز گذشته", "۶۱ تا ۹۰ روز گذشته",
                     "بیش از ۹۰ روز گذشته", "جمع مانده‌ی باز",
                     "جمع سررسیدگذشته", "تعداد فاکتور باز",
                     "پیش‌دریافت/پیش‌پرداخت مصرف‌نشده", "مانده‌ی کل"],
                    aging.Rows.Select(Row).Append(Row(aging.Totals))));
            }
            case "customer-due":
            case "supplier-due":
            {
                var due = report == "customer-due"
                    ? await CustomerDueAsync(db, asOf, withinDays, ct, branchId)
                    : await SupplierDueAsync(db, asOf, withinDays, ct);
                var party = report == "customer-due"
                    ? "مشتری" : "تأمین‌کننده";
                return ($"{report}-{asOf:yyyy-MM-dd}.csv", Csv(
                    ["کد", party, "شماره فاکتور", "سررسید", "سن (روز)",
                     "سطل سن", "جمع فاکتور", "پرداخت‌شده", "مانده"],
                    due.Select(r => (IReadOnlyList<object?>)
                    [
                        r.PartyCode, r.PartyName, r.InvoiceNumber,
                        r.DueDate, r.AgeDays, r.Bucket, r.GrandTotal,
                        r.AmountPaid, r.AmountRemaining
                    ])));
            }
            case "sales":
            {
                var sales = await SalesAsync(db, range, groupBy, ct, branchId);
                object?[] Row(SalesReportRow r) =>
                [
                    r.Label, r.DocumentCount, r.Quantity, r.Gross,
                    r.Discount, r.Tax, r.GrandTotal, r.Returns, r.Net
                ];
                return ($"sales-{range.FromDate:yyyy-MM-dd}-{range.ToDate:yyyy-MM-dd}.csv",
                    Csv(["گروه", "تعداد فاکتور", "مقدار", "فروش ناخالص",
                         "تخفیف", "مالیات", "جمع فاکتورها",
                         "بستانکاری مرجوعی", "فروش خالص"],
                        sales.Rows.Select(Row).Append(Row(sales.Totals))));
            }
            case "purchases":
            {
                var purchases = await PurchasesAsync(db, range, groupBy, ct);
                object?[] Row(PurchaseReportRow r) =>
                [
                    r.Label, r.DocumentCount, r.Quantity, r.Gross,
                    r.Discount, r.Tax, r.GrandTotal, r.CreditNotes,
                    r.ReturnCredits, r.Net
                ];
                return ($"purchases-{range.FromDate:yyyy-MM-dd}-{range.ToDate:yyyy-MM-dd}.csv",
                    Csv(["گروه", "تعداد فاکتور", "مقدار", "خرید ناخالص",
                         "تخفیف", "مالیات", "جمع فاکتورها",
                         "سندهای برگشتی", "بستانکاری برگشت کالا",
                         "خرید خالص"],
                        purchases.Rows.Select(Row)
                            .Append(Row(purchases.Totals))));
            }
            case "cash-flow":
            {
                var cash = await CashFlowAsync(db, range,
                    treasuryAccountId, ct);
                var rows = new List<IReadOnlyList<object?>>
                {
                    new object?[] { "مانده‌ی آغاز دوره", cash.OpeningBalance },
                    new object?[] { "ورودی", cash.Inflow },
                    new object?[] { "خروجی", cash.Outflow },
                    new object?[] { "خالص گردش نقدی", cash.NetCashFlow },
                    new object?[] { "خالص انتقال بین حساب‌ها", cash.TransfersNet },
                    new object?[] { "اسناد افتتاحیه‌ی دوره", cash.OpeningDocuments },
                    new object?[] { "مانده‌ی پایان دوره", cash.ClosingBalance }
                };
                rows.AddRange(cash.ByType.Select(r =>
                    (IReadOnlyList<object?>)new object?[]
                    {
                        $"نوع ردیف: {r.EntryTypeLabel}", r.Net,
                        r.Inflow, r.Outflow, r.EntryCount
                    }));
                return ($"cash-flow-{range.FromDate:yyyy-MM-dd}-{range.ToDate:yyyy-MM-dd}.csv",
                    Csv(["شرح", "مبلغ خالص", "ورودی", "خروجی", "تعداد ردیف"],
                        rows));
            }
            case "inventory-valuation":
            {
                var valuation = await InventoryValuationAsync(db, ct, branchId);
                return ($"inventory-valuation-{asOf:yyyy-MM-dd}.csv", Csv(
                    ["انبار", "کد کالا", "کالا", "واحد", "بچ", "انقضا",
                     "موجودی فیزیکی", "رزروشده", "بهای واحد بچ",
                     "ارزش (موجودی × بهای بچ)"],
                    valuation.Rows.Select(r => (IReadOnlyList<object?>)
                    [
                        $"{r.WarehouseCode} — {r.WarehouseName}",
                        r.ProductCode, r.ProductName, r.Unit, r.BatchCode,
                        r.ExpiryDate, r.Quantity, r.ReservedQuantity,
                        r.UnitCost, r.Value
                    ]).Append(new object?[]
                    {
                        "جمع کل ارزش انبار (به بهای واحد بچ)", null, null,
                        null, null, null, null, null, null,
                        valuation.TotalValue
                    })));
            }
            case "stock-movements":
            {
                var movements = await StockMovementsAsync(db, range, ct, branchId);
                return ($"stock-movements-{range.FromDate:yyyy-MM-dd}-{range.ToDate:yyyy-MM-dd}.csv",
                    Csv(["نوع گردش", "جهت", "تعداد گردش", "مقدار کل"],
                        movements.ByType.Select(r =>
                            (IReadOnlyList<object?>)new object?[]
                            {
                                r.MovementTypeLabel, r.Direction,
                                r.MovementCount, r.TotalQuantity
                            })));
            }
            case "tax-summary":
            {
                var tax = await TaxSummaryAsync(db, range, ct);
                return ($"tax-summary-{range.FromDate:yyyy-MM-dd}-{range.ToDate:yyyy-MM-dd}.csv",
                    Csv(["شرح", "مبلغ"], new List<IReadOnlyList<object?>>
                    {
                        new object?[] { "مالیات فروش", tax.SalesTax },
                        new object?[] { "مالیات مرجوعی فروش", tax.SalesReturnTax },
                        new object?[] { "مالیات وصولی خالص", tax.CollectedNet },
                        new object?[] { "مالیات خرید", tax.PurchaseTax },
                        new object?[] { "مالیات سند برگشتی خرید", tax.PurchaseCreditNoteTax },
                        new object?[] { "مالیات برگشت کالا به تأمین‌کننده", tax.PurchaseReturnTax },
                        new object?[] { "مالیات پرداختی خالص", tax.PaidNet },
                        new object?[] { "برآورد خالص مالیات (اطلاع‌رسانی)", tax.NetTaxEstimate }
                    }));
            }
            default:
                return null;
        }
    }
}
