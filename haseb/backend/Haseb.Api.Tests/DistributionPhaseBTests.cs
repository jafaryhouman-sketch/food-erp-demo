using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز B توزیع: سفر و توقف، بارگیری روی انبار خودروی سفر،
// کنترل ظرفیت هشدار/مسدود، مالکیت راننده، تحویل جزئی و فاکتور،
// تحویل ناموفق، مرجوعی روی خودرو و دریافت قرنطینه، وصول راننده و
// مانده‌ی او و ضدتکرار بارگیری/وصول. بررسی ۴۰۱/۴۰۳ واقعی
// endpointها در بررسی زمان اجرا با PostgreSQL انجام می‌شود.
public class DistributionPhaseBTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today =
        DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly SalesSettings Sales = new(10m, 10m, 48);
    private static readonly DistributionSettings Warn = new("Warn");
    private static readonly DistributionSettings Block = new("Block");
    private static readonly TripActor Manager = new(1, true, true);
    private static readonly TripActor ManagerNoOverride = new(2, true, false);

    public DistributionPhaseBTests()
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
        string code = "P-1", decimal price = 1000,
        decimal? weightKg = null, decimal? volumeM3 = null,
        bool refrigerated = false)
    {
        var product = new Product
        {
            Code = code, Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = price, IsActive = true,
            TrackBatch = true, TrackExpiry = true,
            WeightKgPerUnit = weightKg, VolumeM3PerUnit = volumeM3,
            RequiresRefrigeration = refrigerated
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task<Customer> AddCustomerAsync(string code = "C-1")
    {
        var result = await CustomerService.CreateAsync(_db,
            new CustomerRequest(code, "فروشگاه " + code,
                CreditLimit: 10000000, PaymentTermsDays: 30));
        Assert.Equal(CustomerStatus.Created, result.Status);
        return result.Customer!;
    }

    private async Task ReceiptAsync(int productId, decimal quantity)
    {
        var result = await InventoryService.CreateReceiptAsync(_db,
            new ReceiptRequest(productId, null, quantity, null, "B-1",
                null, Today.AddDays(90), null, null, null, null));
        Assert.Equal(MovementStatus.Created, result.Status);
    }

    private async Task<SalesOrder> ReservedOrderAsync(
        int customerId, int productId, decimal quantity)
    {
        var draft = await OrderService.CreateDraftAsync(_db, new OrderRequest(
            customerId, null,
            new[] { new OrderLineRequest(productId, quantity, null, null, 0) },
            0), Sales);
        Assert.Equal(OrderResultStatus.Created, draft.Status);
        var confirmed = await OrderService.ConfirmAsync(_db, draft.Order!.Id,
            new ConfirmOrderRequest(), Sales);
        Assert.Equal(OrderResultStatus.Ok, confirmed.Status);
        Assert.Equal(SalesOrderStatuses.Reserved, confirmed.Order!.Status);
        return confirmed.Order;
    }

    private async Task<AppUser> AddUserAsync(string username)
    {
        var user = new AppUser
        {
            Username = username,
            UsernameNormalized = username.ToUpperInvariant(),
            DisplayName = username,
            PasswordHash = "x",
            IsActive = true
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        return user;
    }

    private async Task<(Vehicle Vehicle, Driver Driver)> AddFleetAsync(
        string plate = "12ب345", decimal? capacityWeight = null,
        bool refrigerated = true, int? userId = null,
        string driverName = "راننده یک")
    {
        var vehicle = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest(plate, VehicleTypes.Pickup, capacityWeight,
                null, refrigerated));
        Assert.Equal(FleetStatus.Created, vehicle.Status);
        var driver = await FleetService.CreateDriverAsync(_db,
            new DriverRequest(driverName, "09120000000", UserId: userId));
        Assert.Equal(FleetStatus.Created, driver.Status);
        return (vehicle.Vehicle!, driver.Driver!);
    }

    private async Task<decimal> BalanceInWarehouseAsync(
        int warehouseId, int productId)
    {
        _db.ChangeTracker.Clear();
        return await _db.InventoryBalances.AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId
                && b.ProductId == productId)
            .SumAsync(b => (decimal?)b.Quantity) ?? 0m;
    }

    private async Task<TripResult> CreateTripAsync(
        Vehicle vehicle, Driver driver, params int[] orderIds) =>
        await TripService.CreateTripAsync(_db, Warn,
            new CreateTripRequest(Today, vehicle.Id, driver.Id,
                OrderIds: orderIds), Manager);

    [Fact]
    public void Seed_TripPermissionsAndDriverMatrix()
    {
        // کاتالوگ: ۱۰۲ قبلی + ۸ فاز B سفر + ۴ فاز C بستن سفر = ۱۱۴.
        Assert.Equal(146, AuthSeed.PermissionCodes.Count);
        var roleCodes = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permissionCodes = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        string[] PermissionsOf(string roleCode) => AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == roleCode)
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();

        var driver = PermissionsOf("driver");
        Assert.Contains("distribution.my-trips.view", driver);
        Assert.Contains("distribution.my-trips.deliver", driver);
        Assert.Contains("distribution.my-trips.collect", driver);
        // راننده دیگر دسترسی عمومی سفارش ندارد تا سفارش دیگران را
        // تحویل ندهد؛ فقط سفر خودش.
        Assert.DoesNotContain("orders.deliver", driver);
        Assert.DoesNotContain("orders.view", driver);
        Assert.DoesNotContain("distribution.trips.manage", driver);

        var manager = PermissionsOf("distribution-manager");
        foreach (var code in new[]
                 {
                     "distribution.trips.view", "distribution.trips.manage",
                     "distribution.trips.load",
                     "distribution.trips.override-capacity",
                     "distribution.collections.view"
                 })
            Assert.Contains(code, manager);
        Assert.Contains("distribution.trips.load",
            PermissionsOf("storekeeper"));
        Assert.Contains("distribution.collections.view",
            PermissionsOf("finance-manager"));
        Assert.DoesNotContain("distribution.trips.manage",
            PermissionsOf("storekeeper"));
    }

    [Fact]
    public async Task TripLifecycle_LoadDeliverCollectComplete()
    {
        var product = await AddProductAsync(weightKg: 2);
        await ReceiptAsync(product.Id, 20);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 10);
        var user = await AddUserAsync("driver1");
        var (vehicle, driver) = await AddFleetAsync(userId: user.Id);
        var driverActor = new TripActor(user.Id, false, false);

        var created = await CreateTripAsync(vehicle, driver, order.Id);
        Assert.Equal(TripResultStatus.Created, created.Status);
        var trip = created.Trip!;
        Assert.Equal(TripStatuses.Planned, trip.Status);
        Assert.StartsWith("TRIP-", trip.TripNumber);
        var stop = trip.Stops.Single();
        Assert.Equal(TripStopStatuses.Pending, stop.Status);

        // گذار نامعتبر: حرکت پیش از بارگیری.
        var invalid = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Departed), Manager);
        Assert.Equal(TripResultStatus.Conflict, invalid.Status);
        Assert.Contains("گذارهای مجاز", invalid.Error);

        // بارگیری جزئی ۶ از ۱۰ روی انبار خودرو (نه TRANSIT عمومی).
        var lineId = order.Lines[0].Id;
        var load = await TripService.LoadStopAsync(_db, Warn, trip.Id,
            stop.Id, new LoadStopRequest(
                new[] { new FulfillmentLineRequest(lineId, 6) },
                IdempotencyKey: "trip-load-1"), Manager);
        Assert.Equal(TripResultStatus.Created, load.Status);
        Assert.Equal(vehicle.WarehouseId, load.Loading!.TransitWarehouseId);
        Assert.Equal(trip.Id, load.Loading.DistributionTripId);
        Assert.Equal(TripStopStatuses.PartiallyLoaded, load.Stop!.Status);
        Assert.Equal(TripStatuses.Loading, load.Trip!.Status);
        Assert.Equal(6m,
            await BalanceInWarehouseAsync(vehicle.WarehouseId, product.Id));

        // تکرار بارگیری با همان کلید سند دوم نمی‌سازد.
        var loadReplay = await TripService.LoadStopAsync(_db, Warn, trip.Id,
            stop.Id, new LoadStopRequest(
                new[] { new FulfillmentLineRequest(lineId, 6) },
                IdempotencyKey: "trip-load-1"), Manager);
        Assert.Equal(TripResultStatus.Replayed, loadReplay.Status);
        Assert.Equal(load.Loading.Id, loadReplay.Loading!.Id);
        Assert.Equal(6m,
            await BalanceInWarehouseAsync(vehicle.WarehouseId, product.Id));

        // بارگیری باقی‌مانده و آماده‌ی حرکت.
        var loadRest = await TripService.LoadStopAsync(_db, Warn, trip.Id,
            stop.Id, new LoadStopRequest(), Manager);
        Assert.Equal(TripResultStatus.Created, loadRest.Status);
        Assert.Equal(TripStopStatuses.Loaded, loadRest.Stop!.Status);
        var loaded = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Loaded), Manager);
        Assert.Equal(TripResultStatus.Ok, loaded.Status);

        // راننده‌ی سفر حرکت را ثبت می‌کند؛ تحویل جزئی ۷ عدد با فاکتور.
        var departed = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Departed), driverActor);
        Assert.Equal(TripResultStatus.Ok, departed.Status);
        var deliver = await TripService.DeliverStopAsync(_db, trip.Id,
            stop.Id, new DeliverStopRequest(
                new[] { new FulfillmentLineRequest(lineId, 7) },
                ReceiverName: "آقای محمدی", IdempotencyKey: "trip-del-1"),
            driverActor);
        Assert.Equal(TripResultStatus.Created, deliver.Status);
        Assert.Equal(TripStopStatuses.PartiallyDelivered,
            deliver.Stop!.Status);
        Assert.Equal(TripStatuses.InProgress, deliver.Trip!.Status);
        Assert.NotNull(deliver.Invoice);
        // ۷ × ۱۰۰۰ + مالیات ۱۰٪ = ۷۷۰۰
        Assert.Equal(7700m, deliver.Invoice!.GrandTotal);
        Assert.Equal(3m,
            await BalanceInWarehouseAsync(vehicle.WarehouseId, product.Id));

        // وصول نقدی راننده: دریافت در انتظار تحویل به خزانه، بدون
        // ردیف دفتر خزانه؛ مانده‌ی راننده همان مبلغ است.
        var collect = await TripService.CollectAtStopAsync(_db, trip.Id,
            stop.Id, new CollectAtStopRequest(5000, PaymentMethods.Cash,
                IdempotencyKey: "trip-col-1"), driverActor);
        Assert.Equal(TripResultStatus.Created, collect.Status);
        Assert.Equal(DriverCollectionStatuses.PendingHandover,
            collect.Collection!.Status);
        Assert.True(collect.Payment!.IsPendingTreasuryHandover);
        Assert.Null(collect.Payment.TreasuryAccountId);
        _db.ChangeTracker.Clear();
        Assert.False(await _db.FinancialEntries.AsNoTracking().AnyAsync(e =>
            e.SourceType == FinancialEntrySourceTypes.CustomerPayment
            && e.SourceId == collect.Payment.Id));
        var balances = await TripService.DriverBalancesAsync(_db, driver.Id);
        Assert.Equal(5000m, balances.Single().CashPending);
        Assert.Equal(5000m, balances.Single().TotalPending);

        // تکرار وصول با همان کلید پول را دوباره ثبت نمی‌کند.
        var collectReplay = await TripService.CollectAtStopAsync(_db,
            trip.Id, stop.Id, new CollectAtStopRequest(5000,
                PaymentMethods.Cash, IdempotencyKey: "trip-col-1"),
            driverActor);
        Assert.Equal(TripResultStatus.Replayed, collectReplay.Status);
        Assert.Equal(collect.Collection.Id, collectReplay.Collection!.Id);
        balances = await TripService.DriverBalancesAsync(_db, driver.Id);
        Assert.Equal(5000m, balances.Single().TotalPending);

        // تکمیل سفر با هشدار مانده‌ی خودرو و وصول تحویل‌نشده.
        var completed = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Completed), driverActor);
        Assert.Equal(TripResultStatus.Ok, completed.Status);
        Assert.Equal(TripStatuses.Completed, completed.Trip!.Status);
        Assert.Contains(completed.Warnings!,
            w => w.Contains("روی خودرو هنوز کالا مانده"));
        Assert.Contains(completed.Warnings!,
            w => w.Contains("وصول تحویل‌نشده"));
    }

    [Fact]
    public async Task DriverOwnership_OtherDriverCannotSeeOrAct()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 5);
        var userA = await AddUserAsync("drivera");
        var userB = await AddUserAsync("driverb");
        var (vehicle, driverA) = await AddFleetAsync(userId: userA.Id);
        var (_, driverB) = await AddFleetAsync(
            plate: "34ج567", userId: userB.Id, driverName: "راننده دو");
        var created = await CreateTripAsync(vehicle, driverA, order.Id);
        var trip = created.Trip!;
        var stop = trip.Stops.Single();
        var actorB = new TripActor(userB.Id, false, false);

        var view = await TripService.GetTripAsync(_db, trip.Id, actorB);
        Assert.Equal(TripResultStatus.NotFound, view.Status);
        var list = await TripService.ListTripsAsync(_db, actorB);
        Assert.Empty(list);
        var deliver = await TripService.DeliverStopAsync(_db, trip.Id,
            stop.Id, new DeliverStopRequest(ReceiverName: "x"), actorB);
        Assert.Equal(TripResultStatus.NotFound, deliver.Status);
        var collect = await TripService.CollectAtStopAsync(_db, trip.Id,
            stop.Id, new CollectAtStopRequest(1000), actorB);
        Assert.Equal(TripResultStatus.NotFound, collect.Status);
        var transition = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Departed), actorB);
        Assert.Equal(TripResultStatus.NotFound, transition.Status);
        Assert.NotEqual(driverA.Id, driverB.Id);
    }

    [Fact]
    public async Task Capacity_WarnThenBlockAndOverride()
    {
        // هر واحد ۱۰ کیلو؛ سفارش ۱۰ عدد = ۱۰۰ کیلو، ظرفیت خودرو ۵۰.
        var product = await AddProductAsync(weightKg: 10);
        await ReceiptAsync(product.Id, 20);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 10);
        var (vehicle, driver) = await AddFleetAsync(capacityWeight: 50);

        // حالت Warn: سفر ساخته می‌شود و هشدار ظرفیت برمی‌گردد.
        var warned = await CreateTripAsync(vehicle, driver, order.Id);
        Assert.Equal(TripResultStatus.Created, warned.Status);
        Assert.Contains(warned.Warnings!, w => w.Contains("ظرفیت خودرو"));
        var trip = warned.Trip!;
        var stop = trip.Stops.Single();

        // حالت Block: بارگیری کامل بدون تأیید رد می‌شود.
        var blocked = await TripService.LoadStopAsync(_db, Block, trip.Id,
            stop.Id, new LoadStopRequest(), Manager);
        Assert.Equal(TripResultStatus.Conflict, blocked.Status);
        Assert.Contains("کنترل ظرفیت", blocked.Error);

        // تأیید بدون دسترسی override هم رد می‌شود.
        var noPermission = await TripService.LoadStopAsync(_db, Block,
            trip.Id, stop.Id,
            new LoadStopRequest(AllowOverCapacity: true),
            ManagerNoOverride);
        Assert.Equal(TripResultStatus.Forbidden, noPermission.Status);

        // تأیید مدیر توزیع عبور می‌کند و روی سفر ثبت می‌شود.
        var overridden = await TripService.LoadStopAsync(_db, Block,
            trip.Id, stop.Id,
            new LoadStopRequest(AllowOverCapacity: true), Manager);
        Assert.Equal(TripResultStatus.Created, overridden.Status);
        Assert.True(overridden.CapacityOverrideUsed);
        Assert.Equal(Manager.UserId,
            overridden.Trip!.CapacityOverrideByUserId);
    }

    [Fact]
    public async Task AssignRules_CancelledUnreservedAndDoubleTrip()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 30);
        var customer = await AddCustomerAsync();
        var (vehicle, driver) = await AddFleetAsync();
        var (vehicle2, driver2) = await AddFleetAsync(
            plate: "34ج567", driverName: "راننده دو");

        // سفارش لغوشده منتسب نمی‌شود.
        var cancelled = await ReservedOrderAsync(customer.Id, product.Id, 2);
        var cancel = await OrderService.CancelAsync(_db, cancelled.Id,
            new CancelOrderRequest("اشتباه"));
        Assert.Equal(OrderResultStatus.Ok, cancel.Status);
        var badAssign = await CreateTripAsync(vehicle, driver, cancelled.Id);
        Assert.Equal(TripResultStatus.Conflict, badAssign.Status);
        Assert.Contains("لغوشده", badAssign.Error);

        // سفارش روی دو سفر فعال نمی‌رود.
        var order = await ReservedOrderAsync(customer.Id, product.Id, 3);
        var first = await CreateTripAsync(vehicle, driver, order.Id);
        Assert.Equal(TripResultStatus.Created, first.Status);
        var second = await CreateTripAsync(vehicle2, driver2, order.Id);
        Assert.Equal(TripResultStatus.Conflict, second.Status);
        Assert.Contains("دو سفر", second.Error);

        // لغو سفر اول سفارش را آزاد می‌کند.
        var cancelTrip = await TripService.TransitionAsync(_db,
            first.Trip!.Id,
            new TripTransitionRequest(TripStatuses.Cancelled, "تغییر برنامه"),
            Manager);
        Assert.Equal(TripResultStatus.Ok, cancelTrip.Status);
        var third = await CreateTripAsync(vehicle2, driver2, order.Id);
        Assert.Equal(TripResultStatus.Created, third.Status);
    }

    [Fact]
    public async Task UnreservedOrder_CannotLoad()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 5);
        var customer = await AddCustomerAsync();
        // سفارش تأییدشده بدون رزرو: موجودی کافی نیست تا رزرو شود.
        var big = await OrderService.CreateDraftAsync(_db, new OrderRequest(
            customer.Id, null,
            new[] { new OrderLineRequest(product.Id, 50, null, null, 0) },
            0), Sales);
        var confirmed = await OrderService.ConfirmAsync(_db, big.Order!.Id,
            new ConfirmOrderRequest(), Sales);
        // تأیید با کمبود موجودی یا رد می‌شود یا بدون رزرو می‌ماند؛ در
        // هر دو حالت بارگیری سفر نباید ممکن باشد.
        if (confirmed.Status == OrderResultStatus.Ok)
        {
            Assert.Equal(SalesOrderStatuses.Confirmed,
                confirmed.Order!.Status);
            var (vehicle, driver) = await AddFleetAsync();
            var created = await CreateTripAsync(
                vehicle, driver, confirmed.Order.Id);
            Assert.Equal(TripResultStatus.Created, created.Status);
            var stop = created.Trip!.Stops.Single();
            var load = await TripService.LoadStopAsync(_db, Warn,
                created.Trip.Id, stop.Id, new LoadStopRequest(), Manager);
            Assert.Equal(TripResultStatus.Conflict, load.Status);
            Assert.Contains("رزرو نشده", load.Error);
        }
    }

    [Fact]
    public async Task FailedStop_AndReturnOnVehicleToQuarantine()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 20);
        var customer = await AddCustomerAsync();
        var order1 = await ReservedOrderAsync(customer.Id, product.Id, 4);
        var customer2 = await AddCustomerAsync("C-2");
        var order2 = await ReservedOrderAsync(customer2.Id, product.Id, 6);
        var user = await AddUserAsync("driver1");
        var (vehicle, driver) = await AddFleetAsync(userId: user.Id);
        var driverActor = new TripActor(user.Id, false, false);
        var created = await CreateTripAsync(
            vehicle, driver, order1.Id, order2.Id);
        var trip = created.Trip!;
        foreach (var stop in trip.Stops)
        {
            var load = await TripService.LoadStopAsync(_db, Warn, trip.Id,
                stop.Id, new LoadStopRequest(), Manager);
            Assert.Equal(TripResultStatus.Created, load.Status);
        }
        await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Loaded), Manager);
        await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Departed), driverActor);
        var stop1 = trip.Stops.Single(s => s.SalesOrderId == order1.Id);
        var stop2 = trip.Stops.Single(s => s.SalesOrderId == order2.Id);

        // تحویل ناموفق بدون دلیل رد، با دلیل ثبت و کالا روی خودرو می‌ماند.
        var noReason = await TripService.FailStopAsync(_db, trip.Id,
            stop1.Id, new FailStopRequest(), driverActor);
        Assert.Equal(TripResultStatus.BadRequest, noReason.Status);
        var failed = await TripService.FailStopAsync(_db, trip.Id, stop1.Id,
            new FailStopRequest("مشتری در محل نبود"), driverActor);
        Assert.Equal(TripResultStatus.Ok, failed.Status);
        Assert.Equal(TripStopStatuses.Failed, failed.Stop!.Status);
        Assert.Equal(10m,
            await BalanceInWarehouseAsync(vehicle.WarehouseId, product.Id));

        // تحویل کامل توقف دوم، بعد مرجوعی ۲ عدد روی مسیر: کالا روی
        // خودرو می‌نشیند و هنوز بستانکاری صادر نشده است.
        var deliver = await TripService.DeliverStopAsync(_db, trip.Id,
            stop2.Id, new DeliverStopRequest(ReceiverName: "گیرنده"),
            driverActor);
        Assert.Equal(TripResultStatus.Created, deliver.Status);
        var line2 = order2.Lines[0].Id;
        var returned = await TripService.ReturnAtStopAsync(_db, trip.Id,
            stop2.Id, new ReturnStopRequest(
                new[] { new FulfillmentLineRequest(line2, 2) },
                Reason: "بسته‌بندی آسیب‌دیده",
                IdempotencyKey: "trip-ret-1"), driverActor);
        Assert.Equal(TripResultStatus.Created, returned.Status);
        Assert.Equal(SalesReturnStatuses.OnVehicle,
            returned.Return!.Status);
        Assert.Equal(vehicle.WarehouseId,
            returned.Return.VehicleWarehouseId);
        // ۴ عدد توقف ناموفق + ۲ عدد مرجوعی روی خودروست.
        Assert.Equal(6m,
            await BalanceInWarehouseAsync(vehicle.WarehouseId, product.Id));

        // دریافت انبار: انتقال به قرنطینه و آماده‌ی بررسی.
        var receive = await TripService.ReceiveVehicleReturnAsync(
            _db, returned.Return.Id, Manager);
        Assert.Equal(TripResultStatus.Ok, receive.Status);
        Assert.Equal(SalesReturnStatuses.Received, receive.Return!.Status);
        Assert.Equal(4m,
            await BalanceInWarehouseAsync(vehicle.WarehouseId, product.Id));
        _db.ChangeTracker.Clear();
        var quarantineQty = await _db.InventoryBalances.AsNoTracking()
            .Where(b => b.ProductId == product.Id
                && b.Warehouse!.Type == WarehouseTypes.Quarantine)
            .SumAsync(b => (decimal?)b.Quantity) ?? 0m;
        Assert.Equal(2m, quarantineQty);

        // سفر با هر دو توقف تعیین‌تکلیف‌شده تکمیل می‌شود.
        var completed = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Completed), driverActor);
        Assert.Equal(TripResultStatus.Ok, completed.Status);
    }

    [Fact]
    public async Task ChequeCollection_AndReversedPaymentLeavesBalance()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 5);
        var user = await AddUserAsync("driver1");
        var (vehicle, driver) = await AddFleetAsync(userId: user.Id);
        var driverActor = new TripActor(user.Id, false, false);
        var created = await CreateTripAsync(vehicle, driver, order.Id);
        var trip = created.Trip!;
        var stop = trip.Stops.Single();
        await TripService.LoadStopAsync(_db, Warn, trip.Id, stop.Id,
            new LoadStopRequest(), Manager);
        await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Loaded), Manager);
        await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Departed), driverActor);
        await TripService.DeliverStopAsync(_db, trip.Id, stop.Id,
            new DeliverStopRequest(ReceiverName: "گیرنده"), driverActor);

        var collect = await TripService.CollectAtStopAsync(_db, trip.Id,
            stop.Id, new CollectAtStopRequest(3000, PaymentMethods.Cheque,
                Cheque: new ChequeDetails("123456", "بانک نمونه",
                    Today.AddDays(30)),
                IdempotencyKey: "trip-col-cheque"), driverActor);
        Assert.Equal(TripResultStatus.Created, collect.Status);
        var balances = await TripService.DriverBalancesAsync(_db, driver.Id);
        Assert.Equal(3000m, balances.Single().ChequePending);

        // سند دریافتِ چکِ باز مستقیم برگشت نمی‌خورد؛ برگشت چک همان سند
        // را برگشت می‌زند و وصول را از مانده‌ی راننده کنار می‌گذارد.
        var directReverse = await FulfillmentService.ReversePaymentAsync(_db,
            collect.Payment!.Id,
            new ReversePaymentRequest("چک اشتباه ثبت شد"));
        Assert.Equal(FulfillmentStatus.Conflict, directReverse.Status);
        var cheque = await _db.Cheques.AsNoTracking()
            .SingleAsync(c => c.CustomerPaymentId == collect.Payment.Id);
        var bounced = await ChequeService.BounceAsync(_db, cheque.Id,
            new ChequeTransitionRequest(Reason: "چک اشتباه ثبت شد",
                IdempotencyKey: "trip-col-cheque-bounce"));
        Assert.Equal(FinanceStatus.Ok, bounced.Status);
        balances = await TripService.DriverBalancesAsync(_db, driver.Id);
        Assert.Equal(0m, balances.Single().TotalPending);
    }
}
