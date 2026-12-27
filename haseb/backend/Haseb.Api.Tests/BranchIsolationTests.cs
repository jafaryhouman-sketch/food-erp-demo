using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// ایزولاسیون شعبه‌ای (یافته‌ی High ممیزی AppSec): کاربر شعبه‌دار داده‌ی
// شعبه‌ی دیگر را در سفارش، خرید و خزانه نمی‌بیند (فیلتر سراسری لایه‌ی
// داده) و سند بین‌شعبه‌ای ناهماهنگ هم ثبت نمی‌شود. مدیر همه را می‌بیند.
public class BranchIsolationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private int _branchA, _branchB, _warehouseA, _warehouseB;
    private int _customerA, _customerB, _supplierA, _supplierB;
    private int _orderA, _orderB, _poA, _poB, _accountA, _accountB;

    public BranchIsolationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new HasebDbContext(new DbContextOptionsBuilder<HasebDbContext>()
            .UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        SeedAsync().GetAwaiter().GetResult();
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

    private async Task SeedAsync()
    {
        var company = new Company { Name = "شرکت" };
        _db.Companies.Add(company);
        await _db.SaveChangesAsync();
        var a = new Branch { CompanyId = company.Id, Name = "شعبه الف" };
        var b = new Branch { CompanyId = company.Id, Name = "شعبه ب" };
        _db.Branches.AddRange(a, b);
        await _db.SaveChangesAsync();
        _branchA = a.Id; _branchB = b.Id;

        async Task SeedBranch(int branchId, string tag)
        {
            var wh = new Warehouse { BranchId = branchId, Code = "MAIN",
                Name = "انبار " + tag, Type = WarehouseTypes.Main, IsActive = true };
            var customer = new Customer { BranchId = branchId, Code = "C-" + tag,
                Name = "مشتری " + tag, Type = CustomerTypes.Retail, IsActive = true };
            var supplier = new Supplier { BranchId = branchId, Code = "S-" + tag,
                Name = "تأمین‌کننده " + tag, IsActive = true };
            var account = new TreasuryAccount { BranchId = branchId,
                Code = "CASH-" + tag, Name = "صندوق " + tag,
                Type = TreasuryAccountTypes.Cash, IsActive = true };
            _db.AddRange(wh, customer, supplier, account);
            await _db.SaveChangesAsync();
            var order = new SalesOrder { CustomerId = customer.Id,
                WarehouseId = wh.Id, Status = SalesOrderStatuses.Draft };
            var po = new PurchaseOrder { SupplierId = supplier.Id,
                WarehouseId = wh.Id, Status = PurchaseOrderStatuses.Draft };
            _db.AddRange(order, po);
            await _db.SaveChangesAsync();
            if (tag == "A")
            {
                _warehouseA = wh.Id; _customerA = customer.Id;
                _supplierA = supplier.Id; _accountA = account.Id;
                _orderA = order.Id; _poA = po.Id;
            }
            else
            {
                _warehouseB = wh.Id; _customerB = customer.Id;
                _supplierB = supplier.Id; _accountB = account.Id;
                _orderB = order.Id; _poB = po.Id;
            }
        }
        await SeedBranch(_branchA, "A");
        await SeedBranch(_branchB, "B");
        _db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task BranchUserSeesOnlyOwnBranchData()
    {
        _db.BranchScopeId = _branchA;
        Assert.Equal([_customerA],
            await _db.Customers.Select(c => c.Id).ToListAsync());
        Assert.Equal([_supplierA],
            await _db.Suppliers.Select(s => s.Id).ToListAsync());
        Assert.Equal([_orderA],
            await _db.SalesOrders.Select(o => o.Id).ToListAsync());
        Assert.Equal([_poA],
            await _db.PurchaseOrders.Select(o => o.Id).ToListAsync());
        // حساب پیش‌فرض seed هم شعبه‌ی اول است؛ حساب شعبه‌ی ب نباید بیاید.
        var accounts = await _db.TreasuryAccounts.Select(t => t.Id).ToListAsync();
        Assert.Contains(_accountA, accounts);
        Assert.DoesNotContain(_accountB, accounts);
        Assert.Equal([_warehouseA],
            await _db.Warehouses.Select(w => w.Id).ToListAsync());
        // دسترسی مستقیم IDOR به رکورد شعبه‌ی دیگر: دیده نمی‌شود (۴۰۴).
        Assert.Null(await _db.SalesOrders
            .SingleOrDefaultAsync(o => o.Id == _orderB));
        Assert.Null(await _db.PurchaseOrders
            .SingleOrDefaultAsync(o => o.Id == _poB));
        Assert.Null(await _db.TreasuryAccounts
            .SingleOrDefaultAsync(t => t.Id == _accountB));
        Assert.Null(await _db.Customers
            .SingleOrDefaultAsync(c => c.Id == _customerB));
    }

    [Fact]
    public async Task AdminWithoutScopeSeesAllBranches()
    {
        _db.BranchScopeId = null;
        Assert.Equal(2, await _db.SalesOrders.CountAsync());
        Assert.Equal(2, await _db.PurchaseOrders.CountAsync());
        Assert.True(await _db.TreasuryAccounts.CountAsync() >= 2);
        Assert.Equal(2, await _db.Customers.CountAsync());
    }

    [Fact]
    public async Task CrossBranchOrderAndPurchaseAreRejected()
    {
        var product = new Product { Code = "P-1", Name = "کالا",
            Category = "مواد غذایی", Unit = "عدد", Price = 1000,
            IsActive = true };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();

        var order = await OrderService.CreateDraftAsync(_db,
            new OrderRequest(_customerA, _warehouseB,
                [new OrderLineRequest(product.Id, 1, null, null, 0)]),
            new SalesSettings());
        Assert.Null(order.Order);
        Assert.Contains("شعبه", order.Error);

        var po = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(_supplierA, _warehouseB,
                [new PurchaseOrderLineRequest(product.Id, 1, null, 500, 0)]),
            new PurchasingSettings());
        Assert.Null(po.Order);
        Assert.Contains("شعبه", po.Error);
    }

    [Fact]
    public async Task BranchUserTreasuryAccountForcedToOwnBranch()
    {
        _db.BranchScopeId = _branchA;
        var actor = new ActorContext(7, "cashier", "صندوقدار",
            ["finance-manager"], ["finance.accounts.manage"],
            BranchId: _branchA);
        var result = await FinanceService.CreateAccountAsync(_db,
            new TreasuryAccountRequest("CASH-X", "صندوق تازه", "Cash",
                BranchId: _branchB),
            actor: actor);
        Assert.NotNull(result.Account);
        Assert.Equal(_branchA, result.Account!.BranchId);
    }
}
