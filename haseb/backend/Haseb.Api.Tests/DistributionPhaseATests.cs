using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز A توزیع و ناوگان: خودرو با انبار در راه اختصاصی، پلاک
// نرمال‌شده‌ی یکتا، راننده با اتصال یکتا به کاربر، مسیر و انتساب مشتری
// و ماتریس دسترسی‌ها. بررسی ۴۰۱/۴۰۳ واقعی endpointها در بررسی زمان
// اجرا با PostgreSQL انجام می‌شود.
public class DistributionPhaseATests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;

    public DistributionPhaseATests()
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

    [Fact]
    public void Seed_FleetPermissionsAndRoleMatrix()
    {
        // کاتالوگ دسترسی‌ها: ۹۲ قبلی + ۱۰ فاز A ناوگان + ۸ فاز B سفر = ۱۱۰.
        Assert.Equal(146, AuthSeed.PermissionCodes.Count);
        var roleCodes = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permissionCodes = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        string[] PermissionsOf(string roleCode) => AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == roleCode)
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();

        var fleet = new[]
        {
            "fleet.vehicles.view", "fleet.vehicles.manage",
            "fleet.vehicles.delete", "fleet.drivers.view",
            "fleet.drivers.manage", "fleet.drivers.delete",
            "fleet.routes.view", "fleet.routes.manage",
            "fleet.routes.delete", "fleet.routes.assign"
        };
        foreach (var code in fleet)
        {
            Assert.Contains(code, PermissionsOf("distribution-manager"));
            Assert.Contains(code, PermissionsOf("system-admin"));
            // راننده هیچ دسترسی مدیریتی ناوگان ندارد.
            Assert.DoesNotContain(code, PermissionsOf("driver"));
        }
        Assert.Contains("fleet.routes.assign", PermissionsOf("sales-manager"));
        Assert.DoesNotContain("fleet.vehicles.manage",
            PermissionsOf("warehouse-manager"));
        Assert.Contains("fleet.vehicles.view",
            PermissionsOf("warehouse-manager"));
    }

    [Fact]
    public void NormalizePlate_PersianDigitsAndSeparators()
    {
        Assert.Equal("12ب345", FleetService.NormalizePlate("۱۲ ب ۳۴۵"));
        Assert.Equal("12ب345", FleetService.NormalizePlate("12-ب-345"));
        Assert.Equal("AB123", FleetService.NormalizePlate("ab 123"));
        Assert.Equal("", FleetService.NormalizePlate("  "));
    }

    [Fact]
    public async Task CreateVehicle_AutoCreatesTransitWarehouse()
    {
        var result = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("۱۲ ب ۳۴۵", VehicleTypes.Pickup,
                CapacityWeightKg: 1500, CapacityVolumeM3: 4.5m,
                IsRefrigerated: true, IdempotencyKey: "veh-1"));
        Assert.Equal(FleetStatus.Created, result.Status);
        var vehicle = result.Vehicle!;
        Assert.Equal("12ب345", vehicle.PlateNormalized);
        Assert.NotNull(vehicle.Warehouse);
        Assert.Equal(WarehouseTypes.Transit, vehicle.Warehouse!.Type);
        Assert.Equal($"VEH-{vehicle.Id}", vehicle.Warehouse.Code);
        Assert.Contains("۱۲ ب ۳۴۵", vehicle.Warehouse.Name);
        Assert.True(vehicle.Warehouse.IsActive);
        Assert.False(vehicle.Warehouse.AllowNegativeStock);

        // تکرار با همان کلید، همان خودرو را برمی‌گرداند.
        var replay = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("۱۲ ب ۳۴۵", IdempotencyKey: "veh-1"));
        Assert.Equal(FleetStatus.Replayed, replay.Status);
        Assert.Equal(vehicle.Id, replay.Vehicle!.Id);

        // همان پلاک با رقم لاتین و بدون فاصله هم تکراری است.
        var duplicate = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("12ب345"));
        Assert.Equal(FleetStatus.Conflict, duplicate.Status);
        Assert.Contains("پلاک", duplicate.Error);
    }

    [Fact]
    public async Task CreateVehicle_MappedWarehouseRules()
    {
        await InventoryService.EnsureDefaultWarehouseAsync(_db);
        var main = await _db.Warehouses.SingleAsync(w => w.Code == "MAIN");
        var rejected = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("22ج222", WarehouseId: main.Id));
        Assert.Equal(FleetStatus.BadRequest, rejected.Status);
        Assert.Contains("در راه", rejected.Error);

        var transit = new Warehouse
        {
            BranchId = main.BranchId, Code = "TRANSIT-2",
            Name = "در راه دوم", Type = WarehouseTypes.Transit
        };
        _db.Warehouses.Add(transit);
        await _db.SaveChangesAsync();
        var mapped = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("22ج222", WarehouseId: transit.Id));
        Assert.Equal(FleetStatus.Created, mapped.Status);
        Assert.Equal(transit.Id, mapped.Vehicle!.WarehouseId);

        var second = await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("33د333", WarehouseId: transit.Id));
        Assert.Equal(FleetStatus.Conflict, second.Status);

        // حذف خودروی نگاشت‌شده انبار موجود را حذف نمی‌کند.
        var deleted = await FleetService.DeleteVehicleAsync(
            _db, mapped.Vehicle.Id);
        Assert.Equal(FleetStatus.Ok, deleted.Status);
        Assert.True(await _db.Warehouses.AnyAsync(w => w.Id == transit.Id));
    }

    [Fact]
    public async Task VehicleStatusAndDelete_WithStockHistory()
    {
        var vehicle = (await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("44ه444"))).Vehicle!;
        var product = new Product
        {
            Code = "P-1", Name = "کالای نمونه", Unit = "عدد", Price = 1000
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        var batch = new StockBatch
        {
            ProductId = product.Id, BatchCode = "B-1",
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30))
        };
        _db.StockBatches.Add(batch);
        await _db.SaveChangesAsync();
        _db.InventoryBalances.Add(new InventoryBalance
        {
            WarehouseId = vehicle.WarehouseId, ProductId = product.Id,
            StockBatchId = batch.Id, Quantity = 5
        });
        await _db.SaveChangesAsync();

        // خودروی دارای بار در تعمیر/غیرفعال نمی‌شود و حذف هم نمی‌شود.
        var maintenance = await FleetService.SetVehicleStatusAsync(
            _db, vehicle.Id, VehicleStatuses.Maintenance);
        Assert.Equal(FleetStatus.Conflict, maintenance.Status);
        var delete = await FleetService.DeleteVehicleAsync(_db, vehicle.Id);
        Assert.Equal(FleetStatus.Conflict, delete.Status);
        Assert.Contains("غیرفعال", delete.Error);

        // پس از صفرشدن مانده، وضعیت عوض می‌شود ولی سابقه‌ی مانده حذف را
        // همچنان می‌بندد.
        var balance = await _db.InventoryBalances.SingleAsync();
        balance.Quantity = 0;
        await _db.SaveChangesAsync();
        var inactive = await FleetService.SetVehicleStatusAsync(
            _db, vehicle.Id, VehicleStatuses.Inactive);
        Assert.Equal(FleetStatus.Ok, inactive.Status);
        Assert.False(inactive.Vehicle!.Warehouse!.IsActive);
        var active = await FleetService.SetVehicleStatusAsync(
            _db, vehicle.Id, VehicleStatuses.Active);
        Assert.Equal(FleetStatus.Ok, active.Status);
        Assert.True(active.Vehicle!.Warehouse!.IsActive);
        Assert.Equal(FleetStatus.Conflict,
            (await FleetService.DeleteVehicleAsync(_db, vehicle.Id)).Status);
    }

    [Fact]
    public async Task DeleteVehicle_WithoutHistoryRemovesAutoWarehouse()
    {
        var vehicle = (await FleetService.CreateVehicleAsync(_db,
            new VehicleRequest("55و555"))).Vehicle!;
        var warehouseId = vehicle.WarehouseId;
        var deleted = await FleetService.DeleteVehicleAsync(_db, vehicle.Id);
        Assert.Equal(FleetStatus.Ok, deleted.Status);
        Assert.False(await _db.Vehicles.AnyAsync(v => v.Id == vehicle.Id));
        Assert.False(await _db.Warehouses.AnyAsync(w => w.Id == warehouseId));
    }

    [Fact]
    public async Task Driver_UserLinkUniqueAndValidation()
    {
        var user = new AppUser
        {
            Username = "driver1", UsernameNormalized = "DRIVER1",
            DisplayName = "راننده یک", PasswordHash = "hash",
            IsActive = true, CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        var driver = await FleetService.CreateDriverAsync(_db,
            new DriverRequest("علی راننده", "09120000000",
                LicenseNumber: "L-1", LicenseType: "پایه دو",
                LicenseExpiryDate: DateOnly.FromDateTime(
                    DateTime.UtcNow.AddYears(1)),
                UserId: user.Id, IdempotencyKey: "drv-1"));
        Assert.Equal(FleetStatus.Created, driver.Status);
        Assert.Equal(user.Id, driver.Driver!.UserId);
        Assert.Equal("driver1", driver.Driver.User!.Username);

        var replay = await FleetService.CreateDriverAsync(_db,
            new DriverRequest("علی راننده", "09120000000",
                IdempotencyKey: "drv-1"));
        Assert.Equal(FleetStatus.Replayed, replay.Status);

        // یک حساب کاربری به دو راننده وصل نمی‌شود.
        var duplicate = await FleetService.CreateDriverAsync(_db,
            new DriverRequest("رضا راننده", "09120000001", UserId: user.Id));
        Assert.Equal(FleetStatus.Conflict, duplicate.Status);

        var missingUser = await FleetService.CreateDriverAsync(_db,
            new DriverRequest("رضا راننده", "09120000001", UserId: 9999));
        Assert.Equal(FleetStatus.BadRequest, missingUser.Status);

        var noPhone = await FleetService.CreateDriverAsync(_db,
            new DriverRequest("رضا راننده", ""));
        Assert.Equal(FleetStatus.BadRequest, noPhone.Status);

        var deactivated = await FleetService.SetDriverActiveAsync(
            _db, driver.Driver.Id, isActive: false);
        Assert.Equal(FleetStatus.Ok, deactivated.Status);
        Assert.False(deactivated.Driver!.IsActive);

        var deleted = await FleetService.DeleteDriverAsync(
            _db, driver.Driver.Id);
        Assert.Equal(FleetStatus.Ok, deleted.Status);
    }

    [Fact]
    public async Task Route_AssignCustomersMoveAndDeleteRules()
    {
        var routeA = (await FleetService.CreateRouteAsync(_db,
            new RouteRequest("R-1", "مسیر شمال", City: "تهران",
                Area: "شمال", CenterLatitude: 35.7m,
                CenterLongitude: 51.4m, IdempotencyKey: "route-1"))).Route!;
        var replay = await FleetService.CreateRouteAsync(_db,
            new RouteRequest("R-1", "مسیر شمال", IdempotencyKey: "route-1"));
        Assert.Equal(FleetStatus.Replayed, replay.Status);
        var duplicate = await FleetService.CreateRouteAsync(_db,
            new RouteRequest("R-1", "مسیر دیگر"));
        Assert.Equal(FleetStatus.Conflict, duplicate.Status);
        var badCoordinates = await FleetService.CreateRouteAsync(_db,
            new RouteRequest("R-9", "مسیر بد", CenterLatitude: 35.7m));
        Assert.Equal(FleetStatus.BadRequest, badCoordinates.Status);

        var routeB = (await FleetService.CreateRouteAsync(_db,
            new RouteRequest("R-2", "مسیر جنوب"))).Route!;
        var customer1 = (await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-1", "فروشگاه یک",
                Latitude: 35.71m, Longitude: 51.41m))).Customer!;
        Assert.Equal(35.71m, customer1.Latitude);
        var customer2 = (await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-2", "فروشگاه دو"))).Customer!;

        var assigned = await FleetService.AssignRouteCustomersAsync(
            _db, routeA.Id, new[] { customer1.Id, customer2.Id });
        Assert.Equal(FleetStatus.Ok, assigned.Status);
        var loaded = await _db.Customers.AsNoTracking()
            .OrderBy(c => c.Code).ToListAsync();
        Assert.All(loaded, c => Assert.Equal(routeA.Id, c.RouteId));
        Assert.Equal(1, loaded[0].RouteSequence);
        Assert.Equal(2, loaded[1].RouteSequence);

        // حذف مسیر دارای مشتری 409 است.
        Assert.Equal(FleetStatus.Conflict,
            (await FleetService.DeleteRouteAsync(_db, routeA.Id)).Status);

        // انتقال مشتری به مسیر دیگر و برداشتن انتساب بقیه.
        var moved = await FleetService.AssignRouteCustomersAsync(
            _db, routeB.Id, new[] { customer1.Id });
        Assert.Equal(FleetStatus.Ok, moved.Status);
        Assert.Contains(customer1.Id, moved.MovedCustomerIds!);
        var cleared = await FleetService.AssignRouteCustomersAsync(
            _db, routeA.Id, Array.Empty<int>());
        Assert.Equal(FleetStatus.Ok, cleared.Status);
        Assert.Contains(customer2.Id, cleared.RemovedCustomerIds!);
        var after = await _db.Customers.AsNoTracking()
            .OrderBy(c => c.Code).ToListAsync();
        Assert.Equal(routeB.Id, after[0].RouteId);
        Assert.Null(after[1].RouteId);
        Assert.Null(after[1].RouteSequence);

        // انتساب به مسیر غیرفعال رد می‌شود؛ حذف مسیر خالی مجاز است.
        await FleetService.SetRouteActiveAsync(_db, routeA.Id, false);
        var inactiveAssign = await FleetService.AssignRouteCustomersAsync(
            _db, routeA.Id, new[] { customer2.Id });
        Assert.Equal(FleetStatus.BadRequest, inactiveAssign.Status);
        Assert.Equal(FleetStatus.Ok,
            (await FleetService.DeleteRouteAsync(_db, routeA.Id)).Status);
    }

    [Fact]
    public async Task CustomerCoordinates_Validated()
    {
        var bad = await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-9", "فروشگاه بد", Latitude: 100m,
                Longitude: 51m));
        Assert.Equal(CustomerStatus.BadRequest, bad.Status);
        var half = await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-9", "فروشگاه بد", Latitude: 35m));
        Assert.Equal(CustomerStatus.BadRequest, half.Status);
    }
}
