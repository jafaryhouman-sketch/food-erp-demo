using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// اصلاح ممیزی B: سند خودکار فقط از سند واقعی، ضدتکرار دیتابیس، آشتی،
// حقوق دوره‌ای با نرخ تنظیمات و تفکیک وظایف، مودیان از فاکتور واقعی و
// مشاهده‌گر مالی فقط خواندنی.
public class AuditBAccountingPayrollTaxTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;

    private static ActorContext Actor(int id) =>
        new(id, $"user{id}", $"کاربر {id}", ["finance-manager"], []);

    public AuditBAccountingPayrollTaxTests()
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

    private async Task<(Customer Customer, SalesInvoice Invoice)>
        SeedSalesInvoiceAsync(decimal grandTotal = 110000, decimal tax = 10000)
    {
        var company = new Company { Name = "شرکت نمونه" };
        _db.Companies.Add(company);
        await _db.SaveChangesAsync();
        var branch = new Branch { CompanyId = company.Id, Name = "شعبه اصلی" };
        _db.Branches.Add(branch);
        await _db.SaveChangesAsync();
        var warehouse = new Warehouse
        {
            BranchId = branch.Id, Code = "MAIN", Name = "انبار اصلی",
            Type = WarehouseTypes.Main, IsActive = true
        };
        var product = new Product
        {
            Code = "P-1", Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = 100000, IsActive = true
        };
        var customer = new Customer
        {
            BranchId = branch.Id, Code = "C-1", Name = "فروشگاه نمونه",
            Type = CustomerTypes.Retail, TaxId = "12345678901",
            CreditLimit = 1000000, PaymentTermsDays = 30, IsActive = true
        };
        _db.Warehouses.Add(warehouse);
        _db.Products.Add(product);
        _db.Customers.Add(customer);
        await _db.SaveChangesAsync();
        var order = new SalesOrder
        {
            OrderNumber = "SO-1", CustomerId = customer.Id,
            WarehouseId = warehouse.Id, Status = SalesOrderStatuses.Delivered,
            Subtotal = grandTotal - tax, TaxTotal = tax,
            GrandTotal = grandTotal
        };
        _db.SalesOrders.Add(order);
        await _db.SaveChangesAsync();
        var orderLine = new SalesOrderLine
        {
            SalesOrderId = order.Id, ProductId = product.Id, Quantity = 1,
            Unit = "عدد", BaseQuantity = 1, UnitPrice = grandTotal - tax,
            PriceSource = "BasePrice", LineSubtotal = grandTotal - tax,
            LineTaxAmount = tax, LineTotal = grandTotal,
            DeliveredQuantity = 1
        };
        _db.SalesOrderLines.Add(orderLine);
        var delivery = new SalesDelivery
        {
            DeliveryNumber = "DL-1", SalesOrderId = order.Id,
            CustomerId = customer.Id, DeliveredAt = DateTime.UtcNow
        };
        _db.SalesDeliveries.Add(delivery);
        await _db.SaveChangesAsync();
        var invoice = new SalesInvoice
        {
            InvoiceNumber = "INV-1", CustomerId = customer.Id,
            SalesOrderId = order.Id, SalesDeliveryId = delivery.Id,
            IssuedAt = DateTime.UtcNow, DueDate = DateTime.UtcNow.AddDays(30),
            PaymentTermsDays = 30, Subtotal = grandTotal - tax,
            TaxTotal = tax, GrandTotal = grandTotal
        };
        _db.SalesInvoices.Add(invoice);
        await _db.SaveChangesAsync();
        _db.SalesInvoiceLines.Add(new SalesInvoiceLine
        {
            SalesInvoiceId = invoice.Id, SalesOrderLineId = orderLine.Id,
            ProductId = product.Id, Quantity = 1,
            UnitPrice = grandTotal - tax, TaxRatePercent = 10,
            LineSubtotal = grandTotal - tax, LineTaxAmount = tax,
            LineTotal = grandTotal
        });
        await _db.SaveChangesAsync();
        return (customer, invoice);
    }

    [Fact]
    public async Task AutoPost_SalesInvoice_UsesRealAmounts_AndIsIdempotent()
    {
        var (_, invoice) = await SeedSalesInvoiceAsync();

        var first = await AccountingPayrollTaxService.AutoPostAsync(
            _db, "SalesInvoice", invoice.Id, Actor(1));
        var second = await AccountingPayrollTaxService.AutoPostAsync(
            _db, "SalesInvoice", invoice.Id, Actor(2));

        Assert.NotNull(first.Value);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
        Assert.Equal(1, await _db.JournalEntries.CountAsync());
        var lines = await _db.JournalLines
            .Include(l => l.ChartAccount).ToListAsync();
        Assert.Equal(110000, lines.Sum(l => l.Debit));
        Assert.Equal(110000, lines.Sum(l => l.Credit));
        Assert.Equal(100000, lines.Single(
            l => l.ChartAccount!.Code == "4000").Credit);
        Assert.Equal(10000, lines.Single(
            l => l.ChartAccount!.Code == "2100").Credit);
    }

    [Fact]
    public async Task AutoPost_UnknownOrFakeSource_IsRejected()
    {
        var missing = await AccountingPayrollTaxService.AutoPostAsync(
            _db, "SalesInvoice", 999, Actor(1));
        var fake = await AccountingPayrollTaxService.AutoPostAsync(
            _db, "WhateverUserSays", 1, Actor(1));
        Assert.Null(missing.Value);
        Assert.Null(fake.Value);
        Assert.Equal(0, await _db.JournalEntries.CountAsync());
    }

    [Fact]
    public async Task Journal_IdempotencyKey_UniqueInDatabase()
    {
        await AccountingPayrollTaxService.EnsureAccountsAsync(_db);
        var cash = await _db.ChartAccounts.SingleAsync(a => a.Code == "1000");
        var capital = await _db.ChartAccounts.SingleAsync(a => a.Code == "3000");
        var lines = new[]
        {
            new JournalLineRequest(cash.Id, 5000, 0, null),
            new JournalLineRequest(capital.Id, 0, 5000, null),
        };
        var first = await AccountingPayrollTaxService.PostJournalAsync(
            _db, new DateOnly(2026, 12, 1), "افتتاحیه دستی", "Manual", null,
            "key-1", lines, Actor(1));
        var repeat = await AccountingPayrollTaxService.PostJournalAsync(
            _db, new DateOnly(2026, 12, 1), "افتتاحیه دستی", "Manual", null,
            "key-1", lines, Actor(1));
        Assert.Equal(first.Value!.Id, repeat.Value!.Id);

        // درج مستقیم با همان کلید هم در دیتابیس رد می‌شود.
        _db.JournalEntries.Add(new JournalEntry
        {
            Number = "JE-999999", Date = new DateOnly(2026, 12, 1),
            Description = "تکراری", SourceType = "Manual",
            IdempotencyKey = "key-1", CreatedByUserId = 1
        });
        await Assert.ThrowsAsync<DbUpdateException>(
            () => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task Reconciliation_FindsMissing_AndPostMissingClosesIt()
    {
        var (customer, invoice) = await SeedSalesInvoiceAsync();
        _db.CustomerPayments.Add(new CustomerPayment
        {
            PaymentNumber = "PAY-1", CustomerId = customer.Id,
            Amount = 40000, Method = PaymentMethods.Cash,
            PaymentDate = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var before = await AccountingPayrollTaxService.ReconcileAsync(_db);
        Assert.Equal(2, before.MissingCount);
        Assert.Equal(0, before.PostedCount);

        var (posted, errors) =
            await AccountingPayrollTaxService.PostMissingAsync(_db, Actor(1));
        Assert.Equal(2, posted);
        Assert.Empty(errors);

        var after = await AccountingPayrollTaxService.ReconcileAsync(_db);
        Assert.Equal(0, after.MissingCount);
        Assert.Equal(2, after.PostedCount);
        Assert.Equal(0, after.MismatchedCount);
        Assert.NotNull(await _db.JournalEntries.SingleOrDefaultAsync(
            e => e.SourceType == "SalesInvoice"
                && e.SourceId == invoice.Id.ToString()));
    }

    private async Task<Employee> SeedEmployeeAsync(decimal salary = 17600000)
    {
        var employee = new Employee
        {
            Code = "E-1", FullName = "کارکن نمونه", BaseSalary = salary,
            IsActive = true
        };
        _db.Employees.Add(employee);
        await _db.SaveChangesAsync();
        return employee;
    }

    [Fact]
    public async Task Payroll_AttendanceFilteredToPeriod_RatesFromConfig()
    {
        var employee = await SeedEmployeeAsync();
        // اضافه‌کاری ماه قبل نباید دوباره پرداخت شود.
        await AccountingPayrollTaxService.UpsertAttendanceAsync(
            _db, employee.Id, new DateOnly(2026, 11, 15), true, 8, 100);
        await AccountingPayrollTaxService.UpsertAttendanceAsync(
            _db, employee.Id, new DateOnly(2026, 12, 15), true, 8, 10);
        // ثبت دوباره همان روز ردیف دوم نمی‌سازد.
        await AccountingPayrollTaxService.UpsertAttendanceAsync(
            _db, employee.Id, new DateOnly(2026, 12, 15), true, 8, 10);
        Assert.Equal(2, await _db.Attendances.CountAsync());

        var config = new PayrollConfig(
            InsuranceRatePercent: 7, EmployerInsuranceRatePercent: 23,
            TaxExemptThreshold: 20000000, TaxRatePercent: 10,
            OvertimeMultiplier: 1.4m, StandardMonthlyHours: 176);
        var run = await AccountingPayrollTaxService.CreatePayrollRunAsync(
            _db, "1405-09", new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 31), null, null, config, Actor(1));

        Assert.NotNull(run.Value);
        var slip = Assert.Single(run.Value!.Payslips);
        // اضافه‌کاری: 17,600,000/176*1.4*10 = 1,400,000
        Assert.Equal(19000000, slip.Gross);
        Assert.Equal(1330000, slip.Insurance);
        Assert.Equal(4370000, slip.EmployerInsurance);
        Assert.Equal(0, slip.Tax);
        Assert.Equal(17670000, slip.Net);
        Assert.Equal(7, run.Value.InsuranceRatePercent);
        Assert.Equal(1, run.Value.CreatedByUserId);

        // اجرای دوم برای همان دوره/بازه رد می‌شود.
        var duplicate = await AccountingPayrollTaxService.CreatePayrollRunAsync(
            _db, "1405-09-again", new DateOnly(2026, 12, 15),
            new DateOnly(2027, 1, 15), null, null, config, Actor(1));
        Assert.Null(duplicate.Value);
        Assert.Equal(409, duplicate.Status);
    }

    [Fact]
    public async Task Payroll_MakerCheckerPayerSeparated_DeductionsSeparateLiabilities()
    {
        var employee = await SeedEmployeeAsync(30000000);
        var config = new PayrollConfig();
        var created = await AccountingPayrollTaxService.CreatePayrollRunAsync(
            _db, "1405-09", new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 31), null,
            [new EmployeeDeductionRequest(employee.Id, 500000)],
            config, Actor(1));
        Assert.NotNull(created.Value);
        var run = created.Value!;
        // ناخالص 30M، بیمه 2.1M، مالیات (30-20)*10%=1M، سایر 0.5M
        Assert.Equal(26400000, run.TotalNet);

        var selfApprove = await AccountingPayrollTaxService.ApprovePayrollAsync(
            _db, run.Id, config, Actor(1));
        Assert.Null(selfApprove.Value);
        Assert.Equal(403, selfApprove.Status);

        var approved = await AccountingPayrollTaxService.ApprovePayrollAsync(
            _db, run.Id, config, Actor(2));
        Assert.NotNull(approved.Value);
        Assert.Equal(2, approved.Value!.ApprovedByUserId);

        var journal = await _db.JournalEntries.Include(e => e.Lines)
            .ThenInclude(l => l.ChartAccount)
            .SingleAsync(e => e.Id == approved.Value.JournalEntryId);
        decimal Credit(string code) => journal.Lines
            .Where(l => l.ChartAccount!.Code == code).Sum(l => l.Credit);
        Assert.Equal(26400000, Credit("2200"));       // حقوق پرداختنی = خالص
        Assert.Equal(2100000 + 6900000, Credit("2210")); // بیمه کارمند+کارفرما
        Assert.Equal(1000000, Credit("2220"));        // مالیات حقوق
        Assert.Equal(500000, Credit("2230"));         // سایر کسورات
        Assert.Equal(journal.Lines.Sum(l => l.Debit),
            journal.Lines.Sum(l => l.Credit));

        // سازنده و تأییدکننده نمی‌توانند پرداخت کنند؛ نفر سوم می‌تواند.
        Assert.Null((await AccountingPayrollTaxService.PayPayrollAsync(
            _db, run.Id, config, Actor(1))).Value);
        Assert.Null((await AccountingPayrollTaxService.PayPayrollAsync(
            _db, run.Id, config, Actor(2))).Value);
        var paid = await AccountingPayrollTaxService.PayPayrollAsync(
            _db, run.Id, config, Actor(3));
        Assert.NotNull(paid.Value);
        Assert.Equal("Paid", paid.Value!.Status);
        Assert.Equal(3, paid.Value.PaidByUserId);
    }

    [Fact]
    public async Task EInvoice_FromRealInvoiceOnly_AndUniquePerInvoice()
    {
        var (_, invoice) = await SeedSalesInvoiceAsync();

        var first = await AccountingPayrollTaxService.CreateEInvoiceAsync(
            _db, invoice.Id, null, Actor(1));
        var repeat = await AccountingPayrollTaxService.CreateEInvoiceAsync(
            _db, invoice.Id, null, Actor(1));
        Assert.NotNull(first.Value);
        Assert.Equal(first.Value!.Id, repeat.Value!.Id);
        Assert.Equal("فروشگاه نمونه", first.Value.BuyerName);
        Assert.Equal("12345678901", first.Value.BuyerTaxId);
        Assert.Equal(100000, first.Value.Subtotal);
        Assert.Equal(10000, first.Value.TaxAmount);
        Assert.Equal(110000, first.Value.Total);
        Assert.Equal("Ready", first.Value.Status);
        Assert.Contains("INV-1", first.Value.PayloadJson);

        var fake = await AccountingPayrollTaxService.CreateEInvoiceAsync(
            _db, 999, null, Actor(1));
        Assert.Null(fake.Value);
        Assert.Equal(404, fake.Status);
    }

    [Fact]
    public async Task FinanceViewer_IsReadOnlyForAccountingPayrollTax()
    {
        var roles = await _db.Roles.AsNoTracking().ToListAsync();
        var perms = await _db.Permissions.AsNoTracking()
            .ToDictionaryAsync(p => p.Id, p => p.Code);
        var grants = (await _db.RolePermissions.AsNoTracking().ToListAsync())
            .GroupBy(rp => roles.Single(r => r.Id == rp.RoleId).Code)
            .ToDictionary(g => g.Key,
                g => g.Select(rp => perms[rp.PermissionId]).ToHashSet());

        var viewer = grants["finance-viewer"];
        Assert.Contains("accounting.view", viewer);
        Assert.Contains("payroll.view", viewer);
        Assert.Contains("tax.view", viewer);
        foreach (var write in new[]
                 {
                     "accounting.manage", "accounting.post",
                     "payroll.manage", "payroll.approve", "payroll.pay",
                     "tax.manage"
                 })
            Assert.DoesNotContain(write, viewer);

        // مدیر مالی هر سه مرحله حقوق را دارد (تفکیک با نفر انجام می‌شود).
        Assert.Contains("payroll.approve", grants["finance-manager"]);
        Assert.Contains("payroll.pay", grants["finance-manager"]);
    }
}
