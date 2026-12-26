using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز B چرخه‌ی مشتری و سفارش: پیش‌نویس و عکس‌برداری قیمت، جمع‌ها با
// تخفیف و مالیات، کنترل اعتبار و سقف تخفیف با تأیید مدیر، رزرو FEFO وصل به
// سفارش، کمبود موجودی بدون رزرو نصفه، لغو و آزادسازی، انقضای رزرو و رزرو
// مجدد، Idempotency و حذف مشتری دارای سفارش.
public class CustomerOrderPhaseBTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly SalesSettings Settings = new(10m, 10m, 48);

    public CustomerOrderPhaseBTests()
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

    private async Task<Product> AddProductAsync(
        string code = "P-1", decimal price = 1000)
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
        string code = "C-1", decimal creditLimit = 1000000, bool isActive = true)
    {
        var result = await CustomerService.CreateAsync(_db, new CustomerRequest(
            code, "فروشگاه نمونه", CreditLimit: creditLimit, IsActive: isActive));
        Assert.Equal(CustomerStatus.Created, result.Status);
        return result.Customer!;
    }

    private async Task ReceiptAsync(
        int productId, decimal quantity, string batchCode, int expiryDays)
    {
        var result = await InventoryService.CreateReceiptAsync(_db, new ReceiptRequest(
            productId, null, quantity, null, batchCode, null,
            Today.AddDays(expiryDays), null, null, null, null));
        Assert.Equal(MovementStatus.Created, result.Status);
    }

    private async Task<decimal> AvailableAsync(int productId)
    {
        _db.ChangeTracker.Clear();
        var balances = await _db.InventoryBalances.AsNoTracking()
            .Where(b => b.ProductId == productId).ToListAsync();
        return balances.Sum(b => Math.Max(0, b.Quantity - b.ReservedQuantity));
    }

    private static OrderRequest Draft(
        int customerId, int productId, decimal quantity,
        decimal lineDiscount = 0, decimal orderDiscount = 0,
        decimal? unitPrice = null, string? key = null) => new(
        customerId, null,
        new[] { new OrderLineRequest(productId, quantity, null, unitPrice, lineDiscount) },
        orderDiscount, 0, null, key);

    [Fact]
    public async Task Draft_TotalsMathWithDiscountsAndTax()
    {
        var product = await AddProductAsync(price: 1000);
        var customer = await AddCustomerAsync();

        // ۱۰ × ۱۰۰۰ = ۱۰۰۰۰؛ تخفیف ردیف ۱۰٪ = ۱۰۰۰؛ تخفیف کل ۵٪ از ۹۰۰۰ = ۴۵۰؛
        // مالیات ۱۰٪ از ۸۵۵۰ = ۸۵۵؛ جمع نهایی ۹۴۰۵.
        var result = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 10, lineDiscount: 10, orderDiscount: 5),
            Settings);

        Assert.Equal(OrderResultStatus.Created, result.Status);
        var order = result.Order!;
        Assert.Equal(SalesOrderStatuses.Draft, order.Status);
        Assert.Equal($"SO-{order.Id:D6}", order.OrderNumber);
        Assert.Equal(10000, order.Subtotal);
        Assert.Equal(1000, order.LineDiscountTotal);
        Assert.Equal(450, order.OrderDiscountTotal);
        Assert.Equal(855, order.TaxTotal);
        Assert.Equal(9405, order.GrandTotal);
        Assert.Equal(1000, order.Lines[0].UnitPrice);
        Assert.Equal(PriceSources.BasePrice, order.Lines[0].PriceSource);
        // پیش‌نویس موجودی رزرو نمی‌کند و در اعتبار اثر ندارد.
        Assert.Null(order.ReservationId);
        var balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(0, balance!.ConfirmedOrderExposure);
        Assert.Equal(1000000, balance.AvailableCredit);
    }

    [Fact]
    public async Task Draft_PriceSnapshotSurvivesPriceListChange()
    {
        var product = await AddProductAsync(price: 1000);
        var list = (await CustomerService.CreatePriceListAsync(_db,
            new PriceListRequest("PL-1", "لیست نمونه"))).PriceList!;
        var item = (await CustomerService.CreateItemAsync(_db, list.Id,
            new PriceListItemRequest(product.Id, 800))).Item!;
        var customer = await AddCustomerAsync();
        await CustomerService.UpdateAsync(_db, customer.Id, new CustomerRequest(
            customer.Code, customer.Name, CreditLimit: 1000000,
            PriceListId: list.Id));
        await ReceiptAsync(product.Id, 20, "B-1", 30);

        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 5), Settings);
        Assert.Equal(800, draft.Order!.Lines[0].UnitPrice);
        Assert.Equal(PriceSources.CustomerPriceList, draft.Order.Lines[0].PriceSource);

        // تغییر لیست قیمت پس از ساخت سفارش، عکس‌برداری را عوض نمی‌کند.
        await CustomerService.UpdateItemAsync(_db, list.Id, item.Id,
            new PriceListItemRequest(product.Id, 2000));
        var confirmed = await OrderService.ConfirmAsync(
            _db, draft.Order.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Ok, confirmed.Status);
        Assert.Equal(800, confirmed.Order!.Lines[0].UnitPrice);
        Assert.Equal(4400, confirmed.Order.GrandTotal); // ۵×۸۰۰ + ۱۰٪ مالیات
    }

    [Fact]
    public async Task Confirm_CreatesFefoReservationAndCancelReleases()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 10, "LATE", 90);
        await ReceiptAsync(product.Id, 10, "EARLY", 10);

        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 15), Settings);
        var confirmed = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);

        Assert.Equal(OrderResultStatus.Ok, confirmed.Status);
        Assert.Equal(SalesOrderStatuses.Reserved, confirmed.Order!.Status);
        Assert.NotNull(confirmed.Order.ReservationId);
        Assert.Equal(5, await AvailableAsync(product.Id));
        var reservation = await ReservationService.LoadReservationAsync(
            _db, confirmed.Order.ReservationId!.Value);
        Assert.Equal("Order", reservation!.ReferenceType);
        Assert.Equal(confirmed.Order.Id, reservation.ReferenceId);
        Assert.Equal("EARLY", reservation.Allocations.OrderBy(a => a.Id).First()
            .StockBatch!.BatchCode);
        // مواجهه‌ی اعتباری و اعتبار قابل استفاده به‌روز می‌شود.
        var balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(16500, balance!.ConfirmedOrderExposure); // ۱۵×۱۰۰۰ + مالیات
        Assert.Equal(1000000 - 16500, balance.AvailableCredit);

        var cancelled = await OrderService.CancelAsync(_db, confirmed.Order.Id,
            new CancelOrderRequest("انصراف مشتری"));
        Assert.Equal(OrderResultStatus.Ok, cancelled.Status);
        Assert.Equal(SalesOrderStatuses.Cancelled, cancelled.Order!.Status);
        Assert.Equal(20, await AvailableAsync(product.Id));
        // سفارش لغوشده دوباره تأیید یا لغو نمی‌شود.
        var reconfirm = await OrderService.ConfirmAsync(
            _db, confirmed.Order.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, reconfirm.Status);
    }

    [Fact]
    public async Task Confirm_InactiveCustomerRejected()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 10, "B-1", 30);
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 2), Settings);
        await CustomerService.SetActiveAsync(_db, customer.Id, isActive: false);

        var confirmed = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, confirmed.Status);
        Assert.Contains("غیرفعال", confirmed.Error);
        // ساخت پیش‌نویس تازه برای مشتری غیرفعال هم رد می‌شود.
        var newDraft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 1), Settings);
        Assert.Equal(OrderResultStatus.Conflict, newDraft.Status);
    }

    [Fact]
    public async Task Confirm_CreditExceededNeedsApproval()
    {
        var product = await AddProductAsync(price: 1000);
        // سقف ۵۰۰۰؛ سفارش ۱۰ عددی با مالیات ۱۱۰۰۰ می‌شود.
        var customer = await AddCustomerAsync(creditLimit: 5000);
        await ReceiptAsync(product.Id, 20, "B-1", 30);
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 10), Settings);

        var rejected = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, rejected.Status);
        Assert.True(rejected.RequiresCreditApproval);
        Assert.Equal(5000, rejected.CreditLimit);
        // پرچم بدون دلیل هم کافی نیست (فاز B: دلیل تأیید اجباری است).
        var noReason = await OrderService.ConfirmAsync(_db, draft.Order.Id,
            new ConfirmOrderRequest(CreditApproved: true), Settings);
        Assert.Equal(OrderResultStatus.BadRequest, noReason.Status);

        // فاز B: تأییدکننده از هویت واردشده می‌آید؛ نام آزاد ApprovedBy
        // نادیده گرفته می‌شود.
        var manager = new ActorContext(7, "salesmgr", "مدیر فروش",
            ["sales-manager"], ["orders.confirm", "orders.credit.approve"]);
        var approved = await OrderService.ConfirmAsync(_db, draft.Order.Id,
            new ConfirmOrderRequest(CreditApproved: true,
                CreditApprovalReason: "مشتری خوش‌حساب", ApprovedBy: "نام جعلی"),
            Settings, actor: manager);
        Assert.Equal(OrderResultStatus.Ok, approved.Status);
        Assert.True(approved.Order!.CreditApproved);
        Assert.Equal("مشتری خوش‌حساب", approved.Order.CreditApprovalReason);
        Assert.Equal("مدیر فروش", approved.Order.ApprovedBy);
        Assert.Equal(7, approved.Order.CreditApprovedByUserId);
    }

    [Fact]
    public async Task Confirm_ZeroCreditLimitIsCashSale()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync(creditLimit: 0);
        await ReceiptAsync(product.Id, 5, "B-1", 30);
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 1), Settings);

        var rejected = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, rejected.Status);
        Assert.True(rejected.RequiresCreditApproval);
        Assert.Contains("نقدی", rejected.Error);
    }

    [Fact]
    public async Task Confirm_DiscountAboveCeilingNeedsApproval()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 20, "B-1", 30);
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 5, lineDiscount: 15), Settings);

        var rejected = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, rejected.Status);
        Assert.True(rejected.RequiresDiscountApproval);
        Assert.Equal(10, rejected.MaxDiscountPercent);

        var manager = new ActorContext(7, "salesmgr", "مدیر فروش",
            ["sales-manager"], ["orders.confirm", "orders.discount.approve"]);
        var approved = await OrderService.ConfirmAsync(_db, draft.Order.Id,
            new ConfirmOrderRequest(DiscountApproved: true,
                DiscountApprovalReason: "جشنواره‌ی فروش"), Settings,
            actor: manager);
        Assert.Equal(OrderResultStatus.Ok, approved.Status);
        Assert.True(approved.Order!.DiscountApproved);
    }

    [Fact]
    public async Task Confirm_InsufficientStockStaysConfirmedWithoutReservation()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 3, "B-1", 30);
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 10), Settings);

        var confirmed = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, confirmed.Status);
        Assert.Equal(SalesOrderStatuses.Confirmed, confirmed.Order!.Status);
        Assert.True(confirmed.Order.NeedsReReservation);
        Assert.Null(confirmed.Order.ReservationId);
        Assert.Single(confirmed.Shortages!);
        Assert.Equal(10, confirmed.Shortages![0].NeededQuantity);
        Assert.Equal(3, confirmed.Shortages[0].AvailableQuantity);
        // رزرو نصفه ساخته نشده و موجودی دست نخورده است.
        Assert.Equal(0, await _db.StockReservations.CountAsync());
        Assert.Equal(3, await AvailableAsync(product.Id));

        // پس از تأمین موجودی، رزرو مجدد سفارش را کامل می‌کند.
        await ReceiptAsync(product.Id, 10, "B-2", 40);
        var reReserved = await OrderService.ReReserveAsync(
            _db, draft.Order.Id, new ReReserveOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Ok, reReserved.Status);
        Assert.Equal(SalesOrderStatuses.Reserved, reReserved.Order!.Status);
        Assert.False(reReserved.Order.NeedsReReservation);
        Assert.Equal(3, await AvailableAsync(product.Id));
    }

    [Fact]
    public async Task ReservationExpiry_FlagsOrderAndReReserveWorks()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 10, "B-1", 30);
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 4), Settings);
        var confirmed = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(SalesOrderStatuses.Reserved, confirmed.Order!.Status);
        Assert.Equal(6, await AvailableAsync(product.Id));

        // انقضای رزرو: مهلتش را به گذشته می‌بریم و همگام‌سازی تنبل را صدا می‌زنیم.
        var reservation = await _db.StockReservations.SingleAsync(
            r => r.Id == confirmed.Order.ReservationId);
        reservation.ExpiresAt = DateTime.UtcNow.AddHours(-1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        await OrderService.SyncExpiredOrderReservationsAsync(_db);

        var order = await OrderService.LoadOrderAsync(_db, draft.Order.Id);
        Assert.Equal(SalesOrderStatuses.Confirmed, order!.Status);
        Assert.True(order.NeedsReReservation);
        Assert.Equal(10, await AvailableAsync(product.Id));

        var reReserved = await OrderService.ReReserveAsync(
            _db, draft.Order.Id, new ReReserveOrderRequest("rr-1"), Settings);
        Assert.Equal(OrderResultStatus.Ok, reReserved.Status);
        Assert.Equal(SalesOrderStatuses.Reserved, reReserved.Order!.Status);
        Assert.Equal(6, await AvailableAsync(product.Id));
    }

    [Fact]
    public async Task Idempotency_CreateAndConfirmReplay()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 10, "B-1", 30);

        var first = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 4, key: "order-key-1"), Settings);
        var replay = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 4, key: "order-key-1"), Settings);
        Assert.Equal(OrderResultStatus.Created, first.Status);
        Assert.Equal(OrderResultStatus.Replayed, replay.Status);
        Assert.Equal(first.Order!.Id, replay.Order!.Id);
        Assert.Equal(1, await _db.SalesOrders.CountAsync());

        var confirm = await OrderService.ConfirmAsync(_db, first.Order.Id,
            new ConfirmOrderRequest(IdempotencyKey: "confirm-1"), Settings);
        var confirmReplay = await OrderService.ConfirmAsync(_db, first.Order.Id,
            new ConfirmOrderRequest(IdempotencyKey: "confirm-1"), Settings);
        Assert.Equal(OrderResultStatus.Ok, confirm.Status);
        Assert.Equal(OrderResultStatus.Replayed, confirmReplay.Status);
        Assert.Equal(1, await _db.StockReservations.CountAsync());
        Assert.Equal(6, await AvailableAsync(product.Id));
    }

    [Fact]
    public async Task Update_OnlyDraftEditable()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 10, "B-1", 30);
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 2), Settings);

        var updated = await OrderService.UpdateDraftAsync(
            _db, draft.Order!.Id, Draft(customer.Id, product.Id, 3), Settings);
        Assert.Equal(OrderResultStatus.Ok, updated.Status);
        Assert.Equal(3300, updated.Order!.GrandTotal);

        await OrderService.ConfirmAsync(
            _db, draft.Order.Id, new ConfirmOrderRequest(), Settings);
        var editReserved = await OrderService.UpdateDraftAsync(
            _db, draft.Order.Id, Draft(customer.Id, product.Id, 1), Settings);
        Assert.Equal(OrderResultStatus.Conflict, editReserved.Status);
    }

    [Fact]
    public async Task Cancel_RequiresReasonAndCustomerWithOrderNotDeleted()
    {
        var product = await AddProductAsync();
        var customer = await AddCustomerAsync();
        var draft = await OrderService.CreateDraftAsync(
            _db, Draft(customer.Id, product.Id, 1), Settings);

        var noReason = await OrderService.CancelAsync(
            _db, draft.Order!.Id, new CancelOrderRequest());
        Assert.Equal(OrderResultStatus.BadRequest, noReason.Status);

        var delete = await CustomerService.DeleteAsync(_db, customer.Id);
        Assert.Equal(CustomerStatus.Conflict, delete.Status);
        Assert.Contains("غیرفعال", delete.Error);
    }
}
