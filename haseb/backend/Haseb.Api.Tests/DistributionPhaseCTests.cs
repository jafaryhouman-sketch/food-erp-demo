using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز C توزیع: بستن سفر و تسویه — برگشت موجودی خودرو به انبار
// اصلی/قرنطینه، کسری با دلیل و تأیید، تحویل وجه و چک راننده به خزانه
// با کسری وجه سنددار، بستن سفر با کیلومتر و سوخت، گزارش عملکرد و
// هشدارها و ضدتکرار همه‌ی اسناد. بررسی ۴۰۱/۴۰۳ واقعی endpointها در
// بررسی زمان اجرا با PostgreSQL انجام می‌شود.
public class DistributionPhaseCTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today =
        DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly SalesSettings Sales = new(10m, 10m, 48);
    private static readonly DistributionSettings Warn = new("Warn");
    private static readonly TripActor Manager = new(1, true, true);
    private static readonly ActorContext Actor = new(
        1, "manager", "مدیر توزیع",
        new[] { "distribution-manager" },
        new[]
        {
            "distribution.trips.close", "distribution.shortages.approve",
            "distribution.handovers.create", "distribution.reports.view"
        });

    public DistributionPhaseCTests()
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

    private async Task<(Vehicle Vehicle, Driver Driver, Product Product,
        DistributionTrip Trip)> CompletedTripAsync()
    {
        var product = new Product
        {
            Code = "P-1", Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = 1000, IsActive = true,
            TrackBatch = true, TrackExpiry = true
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        var receipt = await InventoryService.CreateReceiptAsync(_db,
            new ReceiptRequest(product.Id, null, 30, null, "B-1",
                null, Today.AddDays(90), null, null, null, null));
        Assert.Equal(MovementStatus.Created, receipt.Status);

        async Task<SalesOrder> ReservedOrderAsync(string code, decimal qty)
        {
            var customer = await CustomerService.CreateAsync(_db,
                new CustomerRequest(code, "فروشگاه " + code,
                    CreditLimit: 10000000, PaymentTermsDays: 30));
            Assert.Equal(CustomerStatus.Created, customer.Status);
            var draft = await OrderService.CreateDraftAsync(_db,
                new OrderRequest(customer.Customer!.Id, null,
                    new[]
                    {
                        new OrderLineRequest(product.Id, qty, null, null, 0)
                    }, 0), Sales);
            Assert.Equal(OrderResultStatus.Created, draft.Status);
            var confirmed = await OrderService.ConfirmAsync(_db,
                draft.Order!.Id, new ConfirmOrderRequest(), Sales);
            Assert.Equal(OrderResultStatus.Ok, confirmed.Status);
            return confirmed.Order!;
        }

        var order1 = await ReservedOrderAsync("C-1", 10);
        var order2 = await ReservedOrderAsync("C-2", 4);
        var user = new AppUser
        {
            Username = "driver1", UsernameNormalized = "DRIVER1",
            DisplayName = "راننده یک", PasswordHash = "x", IsActive = true
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        var vehicleResult = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("12ب345", VehicleTypes.Pickup, null, null,
                true));
        Assert.Equal(FleetStatus.Created, vehicleResult.Status);
        var driverResult = await FleetService.CreateDriverAsync(_db,
            new DriverRequest("راننده یک", "09120000000",
                UserId: user.Id));
        Assert.Equal(FleetStatus.Created, driverResult.Status);
        var vehicle = vehicleResult.Vehicle!;
        var driver = driverResult.Driver!;
        var driverActor = new TripActor(user.Id, false, false);

        var created = await TripService.CreateTripAsync(_db, Warn,
            new CreateTripRequest(Today, vehicle.Id, driver.Id,
                OrderIds: new[] { order1.Id, order2.Id }), Manager);
        Assert.Equal(TripResultStatus.Created, created.Status);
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
        // تحویل جزئی ۷ از ۱۰ (فاکتور ۷۷۰۰) و وصول نقد ۵۰۰۰ + چک ۱۱۰۰.
        var deliver = await TripService.DeliverStopAsync(_db, trip.Id,
            stop1.Id, new DeliverStopRequest(
                new[]
                {
                    new FulfillmentLineRequest(order1.Lines[0].Id, 7)
                }, ReceiverName: "گیرنده", IdempotencyKey: "c-del-1"),
            driverActor);
        Assert.Equal(TripResultStatus.Created, deliver.Status);
        Assert.Equal(7700m, deliver.Invoice!.GrandTotal);
        var collectCash = await TripService.CollectAtStopAsync(_db, trip.Id,
            stop1.Id, new CollectAtStopRequest(5000, PaymentMethods.Cash,
                IdempotencyKey: "c-col-cash"), driverActor);
        Assert.Equal(TripResultStatus.Created, collectCash.Status);
        var collectCheque = await TripService.CollectAtStopAsync(_db,
            trip.Id, stop1.Id,
            new CollectAtStopRequest(1100, PaymentMethods.Cheque,
                Cheque: new ChequeDetails("123456", "بانک نمونه",
                    Today.AddDays(30)),
                IdempotencyKey: "c-col-cheque"), driverActor);
        Assert.Equal(TripResultStatus.Created, collectCheque.Status);
        // توقف دوم ناموفق؛ ۳ + ۴ = ۷ عدد روی خودرو می‌ماند.
        var failed = await TripService.FailStopAsync(_db, trip.Id, stop2.Id,
            new FailStopRequest("مشتری در محل نبود"), driverActor);
        Assert.Equal(TripResultStatus.Ok, failed.Status);
        var completed = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Completed), driverActor);
        Assert.Equal(TripResultStatus.Ok, completed.Status);
        _db.ChangeTracker.Clear();
        return (vehicle, driver, product,
            (await TripService.LoadTripAsync(_db, trip.Id))!);
    }

    private async Task<decimal> WarehouseQtyAsync(
        int warehouseId, int productId)
    {
        _db.ChangeTracker.Clear();
        return await _db.InventoryBalances.AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId
                && b.ProductId == productId)
            .SumAsync(b => (decimal?)b.Quantity) ?? 0m;
    }

    [Fact]
    public void Seed_ClosingPermissionsAndMatrix()
    {
        Assert.Equal(146, AuthSeed.PermissionCodes.Count);
        var roleCodes = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permissionCodes = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        string[] PermissionsOf(string roleCode) => AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == roleCode)
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();

        var manager = PermissionsOf("distribution-manager");
        foreach (var code in new[]
                 {
                     "distribution.trips.close",
                     "distribution.shortages.approve",
                     "distribution.handovers.create",
                     "distribution.reports.view"
                 })
            Assert.Contains(code, manager);
        Assert.Contains("distribution.handovers.create",
            PermissionsOf("finance-manager"));
        Assert.Contains("distribution.handovers.create",
            PermissionsOf("finance-operator"));
        Assert.Contains("distribution.shortages.approve",
            PermissionsOf("warehouse-manager"));
        var driver = PermissionsOf("driver");
        Assert.DoesNotContain("distribution.trips.close", driver);
        Assert.DoesNotContain("distribution.handovers.create", driver);
        Assert.DoesNotContain("distribution.shortages.approve", driver);
    }

    [Fact]
    public async Task Closing_FullCycle_ReturnShortageHandoverClose()
    {
        var (vehicle, driver, product, trip) = await CompletedTripAsync();
        Assert.Equal(7m,
            await WarehouseQtyAsync(vehicle.WarehouseId, product.Id));

        // چک‌لیست: موجودی خودرو و وصول تحویل‌نشده مانع بستن‌اند.
        var checklist = await TripClosingService.ChecklistAsync(
            _db, trip.Id);
        Assert.Equal(TripResultStatus.Ok, checklist.Status);
        Assert.False(checklist.Checklist!.CanClose);
        Assert.Equal(5000m, checklist.Checklist.PendingCash);
        Assert.Equal(1100m, checklist.Checklist.PendingCheque);
        Assert.Equal(7m, checklist.Checklist.VehicleStock.Sum(s =>
            s.Quantity));
        var batchId = checklist.Checklist.VehicleStock.Single()
            .StockBatchId;

        // بستن با مانده مسدود است و چک‌لیست برمی‌گردد.
        var blocked = await TripClosingService.CloseAsync(_db, trip.Id,
            new CloseTripRequest(120, 300, IdempotencyKey: "c-close-1"),
            Actor);
        Assert.Equal(TripResultStatus.Conflict, blocked.Status);
        Assert.NotNull(blocked.Checklist);

        // گذار دستی به بسته‌شده ممنوع است.
        var manual = await TripService.TransitionAsync(_db, trip.Id,
            new TripTransitionRequest(TripStatuses.Closed), Manager);
        Assert.Equal(TripResultStatus.Conflict, manual.Status);

        // برگشت ۵ عدد به انبار اصلی؛ تکرار با همان کلید سند دوم نمی‌سازد.
        var returned = await TripClosingService.DisposeVehicleStockAsync(
            _db, trip.Id,
            new StockDispositionRequest(
                new[]
                {
                    new StockDispositionLineRequest(product.Id, batchId, 5,
                        TripStockDestinations.Main)
                }, "برگشت کالای تحویل‌نشده", "c-return-1"),
            shortage: false, Actor);
        Assert.Equal(TripResultStatus.Created, returned.Status);
        Assert.StartsWith("VRT-", returned.Disposition!.DocumentNumber);
        var returnReplay = await TripClosingService
            .DisposeVehicleStockAsync(_db, trip.Id,
                new StockDispositionRequest(
                    new[]
                    {
                        new StockDispositionLineRequest(product.Id,
                            batchId, 5, TripStockDestinations.Main)
                    }, "برگشت کالای تحویل‌نشده", "c-return-1"),
                shortage: false, Actor);
        Assert.Equal(TripResultStatus.Replayed, returnReplay.Status);
        Assert.Equal(2m,
            await WarehouseQtyAsync(vehicle.WarehouseId, product.Id));

        // کسری بدون دلیل رد؛ بیشتر از موجودی خودرو رد؛ با دلیل ثبت.
        var shortageNoReason = await TripClosingService
            .DisposeVehicleStockAsync(_db, trip.Id,
                new StockDispositionRequest(
                    new[]
                    {
                        new StockDispositionLineRequest(product.Id,
                            batchId, 2)
                    }, null, "c-short-0"),
                shortage: true, Actor);
        Assert.Equal(TripResultStatus.BadRequest, shortageNoReason.Status);
        var shortageTooMuch = await TripClosingService
            .DisposeVehicleStockAsync(_db, trip.Id,
                new StockDispositionRequest(
                    new[]
                    {
                        new StockDispositionLineRequest(product.Id,
                            batchId, 99)
                    }, "آسیب در مسیر", "c-short-9"),
                shortage: true, Actor);
        Assert.Equal(TripResultStatus.Conflict, shortageTooMuch.Status);
        var shortage = await TripClosingService.DisposeVehicleStockAsync(
            _db, trip.Id,
            new StockDispositionRequest(
                new[]
                {
                    new StockDispositionLineRequest(product.Id, batchId, 2)
                }, "دو بسته در مسیر آسیب دید", "c-short-1"),
            shortage: true, Actor);
        Assert.Equal(TripResultStatus.Created, shortage.Status);
        Assert.StartsWith("SHT-", shortage.Disposition!.DocumentNumber);
        Assert.Equal(Actor.UserId, shortage.Disposition.ApprovedByUserId);
        Assert.Equal(0m,
            await WarehouseQtyAsync(vehicle.WarehouseId, product.Id));

        // تحویل وجه: بیشتر از وصول رد؛ کسری بدون دلیل رد.
        var over = await TripClosingService.HandoverAsync(_db, trip.Id,
            new HandoverRequest(null, 6000, IdempotencyKey: "c-hand-0"),
            Actor);
        Assert.Equal(TripResultStatus.BadRequest, over.Status);
        var varianceNoReason = await TripClosingService.HandoverAsync(
            _db, trip.Id,
            new HandoverRequest(null, 4900, IdempotencyKey: "c-hand-9"),
            Actor);
        Assert.Equal(TripResultStatus.BadRequest, varianceNoReason.Status);

        // تحویل ۴۹۰۰ از ۵۰۰۰ نقد + چک ۱۱۰۰ به مالی؛ کسری ۱۰۰ سند هزینه.
        var handover = await TripClosingService.HandoverAsync(_db, trip.Id,
            new HandoverRequest(null, 4900,
                VarianceReason: "صد تومان نزد راننده ماند و فردا تحویل می‌شود",
                IdempotencyKey: "c-hand-1"), Actor);
        Assert.Equal(TripResultStatus.Created, handover.Status);
        Assert.StartsWith("HND-", handover.Handover!.HandoverNumber);
        Assert.Equal(5000m, handover.Handover.ExpectedCashCardAmount);
        Assert.Equal(4900m, handover.Handover.ActualAmount);
        Assert.Equal(100m, handover.Handover.VarianceAmount);
        Assert.Equal(1100m, handover.Handover.ChequeAmount);
        Assert.NotNull(handover.Handover.VarianceExpenseDocumentId);

        // تکرار تحویل با همان کلید ردیف دفتر دوم نمی‌سازد.
        var handoverReplay = await TripClosingService.HandoverAsync(
            _db, trip.Id,
            new HandoverRequest(null, 4900,
                VarianceReason: "صد تومان نزد راننده ماند و فردا تحویل می‌شود",
                IdempotencyKey: "c-hand-1"), Actor);
        Assert.Equal(TripResultStatus.Replayed, handoverReplay.Status);
        _db.ChangeTracker.Clear();
        var entries = await _db.FinancialEntries.AsNoTracking()
            .OrderBy(e => e.Id).ToListAsync();
        // دریافت نقد ۵۰۰۰ و هزینه‌ی کسری ۱۰۰؛ چک ردیف دفتر ندارد.
        Assert.Equal(2, entries.Count);
        Assert.Equal(4900m, entries.Sum(e => e.Amount));
        Assert.Equal(4900m, entries[^1].BalanceAfter);
        // مانده‌ی راننده صفر و چک هنوز در چرخه‌ی چک (دریافت‌شده) است.
        var balances = await TripService.DriverBalancesAsync(_db, driver.Id);
        Assert.Equal(0m, balances.Single().TotalPending);
        var cheque = await _db.Cheques.AsNoTracking().SingleAsync();
        Assert.Equal(ChequeStatuses.Received, cheque.Status);
        Assert.Null(cheque.FinancialEntryId);

        // بستن سفر با کیلومتر و سوخت ۳۰۰ از حساب پیش‌فرض.
        var closed = await TripClosingService.CloseAsync(_db, trip.Id,
            new CloseTripRequest(120, 300, Notes: "تسویه کامل",
                IdempotencyKey: "c-close-1"), Actor);
        Assert.Equal(TripResultStatus.Ok, closed.Status);
        Assert.Equal(TripStatuses.Closed, closed.Trip!.Status);
        Assert.Equal(120m, closed.Trip.DistanceKm);
        Assert.NotNull(closed.Trip.FuelExpenseDocumentId);
        Assert.Equal(300m, closed.Checklist!.Summary.FuelAmount);
        Assert.Equal(6100m, closed.Checklist.Summary.CollectedTotal);
        Assert.Equal(2m, closed.Checklist.Summary.ShortageQuantity);
        var closeReplay = await TripClosingService.CloseAsync(_db, trip.Id,
            new CloseTripRequest(120, 300, IdempotencyKey: "c-close-1"),
            Actor);
        Assert.Equal(TripResultStatus.Replayed, closeReplay.Status);
        _db.ChangeTracker.Clear();
        Assert.Equal(4600m, await _db.FinancialEntries.AsNoTracking()
            .SumAsync(e => (decimal?)e.Amount) ?? 0m);

        // گزارش عملکرد: ۱ سفر بسته، ۱ تحویل جزئی، ۱ ناموفق، وصول ۶۱۰۰.
        var report = await TripClosingService.PerformanceAsync(
            _db, Today.AddDays(-1), Today.AddDays(1));
        Assert.Equal(1, report.Trips);
        Assert.Equal(1, report.ClosedTrips);
        Assert.Equal(6100m, report.CollectedTotal);
        Assert.Equal(120m, report.DistanceKm);
        Assert.Equal(300m, report.FuelAmount);
        Assert.Equal(50m, report.SuccessRatePercent);
        Assert.Equal(driver.Id, report.Drivers.Single().DriverId);
        Assert.Equal(vehicle.Id, report.Vehicles.Single().VehicleId);

        // پس از بستن هشداری برای این سفر نیست.
        var alerts = await TripClosingService.AlertsAsync(
            _db, new ClosingSettings(0.01, 0.01));
        Assert.DoesNotContain(alerts, a => a.TripId == trip.Id);
    }

    [Fact]
    public async Task Alerts_UnclosedTripStockAndCash()
    {
        var (_, _, _, trip) = await CompletedTripAsync();
        _db.ChangeTracker.Clear();
        var stored = await _db.DistributionTrips
            .SingleAsync(t => t.Id == trip.Id);
        stored.CompletedAt = DateTime.UtcNow.AddDays(-2);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        // وصول‌ها هم قدیمی شوند تا هشدار وجه تحویل‌نشده بیاید.
        var collections = await _db.DriverCollections.ToListAsync();
        foreach (var collection in collections)
            collection.CollectedAt = DateTime.UtcNow.AddDays(-2);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var alerts = await TripClosingService.AlertsAsync(
            _db, new ClosingSettings());
        Assert.Contains(alerts, a => a.TripId == trip.Id
            && a.Type == "VehicleStockLeftover");
        var cash = Assert.Single(alerts, a => a.TripId == trip.Id
            && a.Type == "DriverCashNotHandedOver");
        Assert.Equal(6100m, cash.Amount);
        Assert.Equal("Critical", cash.Severity);
    }
}
