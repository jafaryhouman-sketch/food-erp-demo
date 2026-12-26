using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز A چرخه‌ی مشتری و سفارش: مشتری (کد یکتا، اعتبارسنجی،
// Idempotency، غیرفعال‌سازی و حذف بدون سابقه)، لیست قیمت (پیش‌فرض یکتا،
// بازه‌ی اثر و هم‌پوشانی)، تعیین قیمت سه‌لایه و مانده‌ی صفر مشتری.
public class CustomerOrderPhaseATests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public CustomerOrderPhaseATests()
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

    private async Task<Product> AddProductAsync(string code = "P-1", decimal price = 1000)
    {
        var product = new Product
        {
            Code = code, Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = price, IsActive = true,
            TrackBatch = true, TrackExpiry = true
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task<Customer> AddCustomerAsync(
        string code = "C-1", int? priceListId = null, decimal creditLimit = 5000000)
    {
        var result = await CustomerService.CreateAsync(_db, new CustomerRequest(
            code, "فروشگاه نمونه", CustomerTypes.Retail, "آقای نمونه",
            "09120000000", "تهران", "خیابان نمونه", null,
            creditLimit, null, priceListId));
        Assert.Equal(CustomerStatus.Created, result.Status);
        return result.Customer!;
    }

    private async Task<PriceList> AddPriceListAsync(
        string code, bool isDefault = false, bool isActive = true)
    {
        var result = await CustomerService.CreatePriceListAsync(_db,
            new PriceListRequest(code, $"لیست {code}", null, isActive, isDefault));
        Assert.Equal(CustomerStatus.Created, result.Status);
        return result.PriceList!;
    }

    [Fact]
    public async Task CreateCustomer_DefaultsAndDuplicateCodeConflict()
    {
        var customer = await AddCustomerAsync();
        Assert.Equal(30, customer.PaymentTermsDays);
        Assert.Equal(5000000, customer.CreditLimit);
        Assert.True(customer.IsActive);
        Assert.Equal(DateTimeKind.Utc, customer.CreatedAt.Kind);

        var duplicate = await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-1", "مشتری دیگر"));
        Assert.Equal(CustomerStatus.Conflict, duplicate.Status);
        Assert.Contains("تکراری", duplicate.Error);
        Assert.Equal(1, await _db.Customers.CountAsync());
    }

    [Fact]
    public async Task CreateCustomer_ValidationIsPersianAndStrict()
    {
        var cases = new[]
        {
            new CustomerRequest("", "بدون کد"),
            new CustomerRequest("C-X", ""),
            new CustomerRequest("C-X", "نوع نامعتبر", "VIP"),
            new CustomerRequest("C-X", "تلفن نامعتبر", Phone: "abc!"),
            new CustomerRequest("C-X", "اعتبار منفی", CreditLimit: -1),
            new CustomerRequest("C-X", "مهلت نامعتبر", PaymentTermsDays: 400),
            new CustomerRequest("C-X", "لیست ناموجود", PriceListId: 999)
        };
        foreach (var input in cases)
        {
            var result = await CustomerService.CreateAsync(_db, input);
            Assert.Equal(CustomerStatus.BadRequest, result.Status);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }
        Assert.Equal(0, await _db.Customers.CountAsync());
    }

    [Fact]
    public async Task CreateCustomer_IdempotentReplayReturnsOriginal()
    {
        var input = new CustomerRequest(
            "C-9", "مشتری ضد تکرار", IdempotencyKey: "cust-key-1");
        var first = await CustomerService.CreateAsync(_db, input);
        var replay = await CustomerService.CreateAsync(_db, input);
        Assert.Equal(CustomerStatus.Created, first.Status);
        Assert.Equal(CustomerStatus.Replayed, replay.Status);
        Assert.Equal(first.Customer!.Id, replay.Customer!.Id);
        Assert.Equal(1, await _db.Customers.CountAsync());
    }

    [Fact]
    public async Task Customer_DeactivateActivateUpdateAndDeleteWithoutHistory()
    {
        var customer = await AddCustomerAsync();

        var deactivated = await CustomerService.SetActiveAsync(_db, customer.Id, false);
        Assert.Equal(CustomerStatus.Ok, deactivated.Status);
        Assert.False(deactivated.Customer!.IsActive);

        var updated = await CustomerService.UpdateAsync(_db, customer.Id,
            new CustomerRequest("C-1", "نام تازه", CustomerTypes.Wholesale,
                CreditLimit: 9000000, PaymentTermsDays: 45, IsActive: false));
        Assert.Equal(CustomerStatus.Ok, updated.Status);
        Assert.Equal("نام تازه", updated.Customer!.Name);
        Assert.Equal(9000000, updated.Customer.CreditLimit);
        Assert.Equal(45, updated.Customer.PaymentTermsDays);
        Assert.False(updated.Customer.IsActive);

        var activated = await CustomerService.SetActiveAsync(_db, customer.Id, true);
        Assert.True(activated.Customer!.IsActive);

        var deleted = await CustomerService.DeleteAsync(_db, customer.Id);
        Assert.Equal(CustomerStatus.Ok, deleted.Status);
        Assert.Equal(0, await _db.Customers.CountAsync());
        Assert.Equal(CustomerStatus.NotFound,
            (await CustomerService.DeleteAsync(_db, customer.Id)).Status);
    }

    [Fact]
    public async Task Customer_BalanceIsZeroAndAvailableCreditEqualsLimit()
    {
        var customer = await AddCustomerAsync(creditLimit: 7500000);
        var balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.NotNull(balance);
        Assert.Equal(0, balance!.OpenInvoiceTotal);
        Assert.Equal(0, balance.ReturnCreditTotal);
        Assert.Equal(0, balance.PaymentTotal);
        Assert.Equal(0, balance.Receivables);
        Assert.Equal(0, balance.Balance);
        Assert.Equal(7500000, balance.AvailableCredit);
        Assert.Null(await CustomerService.GetBalanceAsync(_db, 999));
    }

    [Fact]
    public async Task PriceList_DuplicateCodeAndSingleActiveDefault()
    {
        var first = await AddPriceListAsync("PL-1", isDefault: true);
        var duplicate = await CustomerService.CreatePriceListAsync(_db,
            new PriceListRequest("PL-1", "تکراری"));
        Assert.Equal(CustomerStatus.Conflict, duplicate.Status);

        var second = await AddPriceListAsync("PL-2", isDefault: true);
        _db.ChangeTracker.Clear();
        var defaults = await _db.PriceLists.AsNoTracking()
            .Where(l => l.IsDefault && l.IsActive).ToListAsync();
        var only = Assert.Single(defaults);
        Assert.Equal(second.Id, only.Id);
        Assert.False((await _db.PriceLists.AsNoTracking()
            .SingleAsync(l => l.Id == first.Id)).IsDefault);
    }

    [Fact]
    public async Task PriceList_DeleteBlockedWhileCustomerAssigned()
    {
        var list = await AddPriceListAsync("PL-1");
        var customer = await AddCustomerAsync(priceListId: list.Id);

        var blocked = await CustomerService.DeletePriceListAsync(_db, list.Id);
        Assert.Equal(CustomerStatus.Conflict, blocked.Status);
        Assert.Contains("غیرفعال", blocked.Error);

        var unassigned = await CustomerService.UpdateAsync(_db, customer.Id,
            new CustomerRequest(customer.Code, customer.Name, PriceListId: null));
        Assert.Equal(CustomerStatus.Ok, unassigned.Status);
        Assert.Equal(CustomerStatus.Ok,
            (await CustomerService.DeletePriceListAsync(_db, list.Id)).Status);
        Assert.Equal(0, await _db.PriceLists.CountAsync());
    }

    [Fact]
    public async Task AssignInactivePriceList_RejectedButExistingAssignmentSurvivesEdit()
    {
        var list = await AddPriceListAsync("PL-1");
        var customer = await AddCustomerAsync(priceListId: list.Id);

        var deactivated = await CustomerService.UpdatePriceListAsync(_db, list.Id,
            new PriceListRequest("PL-1", "لیست PL-1", IsActive: false));
        Assert.Equal(CustomerStatus.Ok, deactivated.Status);

        // ویرایش مشتری با همان انتساب قبلی گیر نمی‌کند.
        var edited = await CustomerService.UpdateAsync(_db, customer.Id,
            new CustomerRequest(customer.Code, "نام ویرایش‌شده", PriceListId: list.Id));
        Assert.Equal(CustomerStatus.Ok, edited.Status);

        // انتساب تازه به لیست غیرفعال رد می‌شود.
        var rejected = await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-2", "مشتری تازه", PriceListId: list.Id));
        Assert.Equal(CustomerStatus.BadRequest, rejected.Status);
    }

    [Fact]
    public async Task PriceItem_OverlapRejectedAdjacentRangesAllowed()
    {
        var product = await AddProductAsync();
        var list = await AddPriceListAsync("PL-1");

        var january = await CustomerService.CreateItemAsync(_db, list.Id,
            new PriceListItemRequest(product.Id, 900,
                new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)));
        Assert.Equal(CustomerStatus.Created, january.Status);

        var overlapping = await CustomerService.CreateItemAsync(_db, list.Id,
            new PriceListItemRequest(product.Id, 950,
                new DateOnly(2027, 1, 15), null));
        Assert.Equal(CustomerStatus.Conflict, overlapping.Status);
        Assert.Contains("هم‌پوشان", overlapping.Error);

        var adjacent = await CustomerService.CreateItemAsync(_db, list.Id,
            new PriceListItemRequest(product.Id, 980,
                new DateOnly(2027, 2, 1), null));
        Assert.Equal(CustomerStatus.Created, adjacent.Status);

        var negative = await CustomerService.CreateItemAsync(_db, list.Id,
            new PriceListItemRequest(product.Id, -5));
        Assert.Equal(CustomerStatus.BadRequest, negative.Status);

        var badRange = await CustomerService.CreateItemAsync(_db, list.Id,
            new PriceListItemRequest(product.Id, 100,
                new DateOnly(2027, 3, 2), new DateOnly(2027, 3, 1)));
        Assert.Equal(CustomerStatus.BadRequest, badRange.Status);
        Assert.Equal(2, await _db.PriceListItems.CountAsync());
    }

    [Fact]
    public async Task ResolvePrice_CustomerListThenDefaultThenBase()
    {
        var product = await AddProductAsync(price: 1000);
        var defaultList = await AddPriceListAsync("PL-DEF", isDefault: true);
        var customerList = await AddPriceListAsync("PL-CUST");
        await CustomerService.CreateItemAsync(_db, defaultList.Id,
            new PriceListItemRequest(product.Id, 900));
        await CustomerService.CreateItemAsync(_db, customerList.Id,
            new PriceListItemRequest(product.Id, 800));

        var withList = await AddCustomerAsync("C-1", customerList.Id);
        var own = await CustomerService.ResolvePriceAsync(_db, withList.Id, product.Id);
        Assert.Equal(800, own.Price!.UnitPrice);
        Assert.Equal(PriceSources.CustomerPriceList, own.Price.Source);
        Assert.Equal(1000, own.Price.BasePrice);

        var withoutList = await AddCustomerAsync("C-2");
        var fromDefault = await CustomerService.ResolvePriceAsync(
            _db, withoutList.Id, product.Id);
        Assert.Equal(900, fromDefault.Price!.UnitPrice);
        Assert.Equal(PriceSources.DefaultPriceList, fromDefault.Price.Source);

        // لیست پیش‌فرض غیرفعال شود، قیمت پایه برمی‌گردد.
        await CustomerService.UpdatePriceListAsync(_db, defaultList.Id,
            new PriceListRequest("PL-DEF", "لیست PL-DEF",
                IsActive: false, IsDefault: true));
        var fromBase = await CustomerService.ResolvePriceAsync(
            _db, withoutList.Id, product.Id);
        Assert.Equal(1000, fromBase.Price!.UnitPrice);
        Assert.Equal(PriceSources.BasePrice, fromBase.Price.Source);
        Assert.Null(fromBase.Price.PriceListId);
    }

    [Fact]
    public async Task ResolvePrice_EffectiveDatesAndInactiveCustomerListFallback()
    {
        var product = await AddProductAsync(price: 1000);
        var customerList = await AddPriceListAsync("PL-CUST");
        await CustomerService.CreateItemAsync(_db, customerList.Id,
            new PriceListItemRequest(product.Id, 700,
                Today.AddDays(-10), Today.AddDays(-1)));
        await CustomerService.CreateItemAsync(_db, customerList.Id,
            new PriceListItemRequest(product.Id, 850, Today.AddDays(5), null));
        var customer = await AddCustomerAsync(priceListId: customerList.Id);

        // امروز هیچ ردیف مؤثری نیست (گذشته تمام شده، آینده شروع نشده).
        var today = await CustomerService.ResolvePriceAsync(_db, customer.Id, product.Id);
        Assert.Equal(1000, today.Price!.UnitPrice);
        Assert.Equal(PriceSources.BasePrice, today.Price.Source);

        var past = await CustomerService.ResolvePriceAsync(
            _db, customer.Id, product.Id, Today.AddDays(-5));
        Assert.Equal(700, past.Price!.UnitPrice);
        var future = await CustomerService.ResolvePriceAsync(
            _db, customer.Id, product.Id, Today.AddDays(10));
        Assert.Equal(850, future.Price!.UnitPrice);

        // لیست مشتری غیرفعال شود، حتی ردیف مؤثرش هم قیمت نمی‌دهد.
        await CustomerService.UpdatePriceListAsync(_db, customerList.Id,
            new PriceListRequest("PL-CUST", "لیست PL-CUST", IsActive: false));
        var afterDeactivate = await CustomerService.ResolvePriceAsync(
            _db, customer.Id, product.Id, Today.AddDays(10));
        Assert.Equal(1000, afterDeactivate.Price!.UnitPrice);
        Assert.Equal(PriceSources.BasePrice, afterDeactivate.Price.Source);
    }

    [Fact]
    public async Task DeleteProduct_WithPriceItemIsConflict()
    {
        var product = await AddProductAsync();
        var list = await AddPriceListAsync("PL-1");
        await CustomerService.CreateItemAsync(_db, list.Id,
            new PriceListItemRequest(product.Id, 900));

        var status = await InventoryService.DeleteProductAsync(_db, product.Id);
        Assert.Equal(DeleteProductStatus.Conflict, status);
        Assert.Equal(1, await _db.Products.CountAsync());
    }
}
