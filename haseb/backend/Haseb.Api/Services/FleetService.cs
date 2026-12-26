using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// داده‌های پایه‌ی توزیع و ناوگان (فاز A؛ سند طراحی
// docs/design/distribution-fleet-fa.md). منطق اینجا می‌ماند تا هم
// نقطه‌های پایانی نازک بمانند و هم تست‌ها مستقیم صدا بزنند. سفر،
// بارگیری روی خودرو و وصول راننده در فازهای B و C روی همین مدل‌اند.

public enum FleetStatus { Created, Ok, Replayed, NotFound, BadRequest, Conflict }

public record VehicleRequest(
    string? PlateNumber, string? Type = null,
    decimal? CapacityWeightKg = null, decimal? CapacityVolumeM3 = null,
    bool IsRefrigerated = false, string? Status = null,
    int? WarehouseId = null, string? Notes = null,
    string? IdempotencyKey = null);

public record VehicleResult(
    FleetStatus Status, Vehicle? Vehicle = null, string? Error = null);

public record DriverRequest(
    string? FullName, string? Phone, string? LicenseNumber = null,
    string? LicenseType = null, DateOnly? LicenseExpiryDate = null,
    bool IsActive = true, int? UserId = null, string? Notes = null,
    string? IdempotencyKey = null);

public record DriverResult(
    FleetStatus Status, Driver? Driver = null, string? Error = null);

public record RouteRequest(
    string? Code, string? Name, string? City = null, string? Area = null,
    string? Description = null, bool IsActive = true,
    decimal? CenterLatitude = null, decimal? CenterLongitude = null,
    string? IdempotencyKey = null);

public record RouteResult(
    FleetStatus Status, DistributionRoute? Route = null, string? Error = null);

public record RouteAssignmentResult(
    FleetStatus Status, DistributionRoute? Route = null, string? Error = null,
    IReadOnlyList<int>? AssignedCustomerIds = null,
    IReadOnlyList<int>? RemovedCustomerIds = null,
    IReadOnlyList<int>? MovedCustomerIds = null);

public static class FleetService
{
    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // نرمال‌سازی پلاک برای یکتایی: رقم فارسی/عربی به لاتین، حذف فاصله و
    // خط تیره، حروف لاتین بزرگ و ي/ك عربی به ی/ک فارسی. پلاک نمایشی
    // دست‌نخورده می‌ماند.
    public static string NormalizePlate(string? plate)
    {
        if (string.IsNullOrWhiteSpace(plate))
            return "";
        var chars = new List<char>();
        foreach (var ch in plate.Trim())
        {
            var c = ch switch
            {
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                'ي' => 'ی',
                'ك' => 'ک',
                _ => ch
            };
            if (c is ' ' or '-' or '‌' or '\t')
                continue;
            chars.Add(char.ToUpperInvariant(c));
        }
        return new string(chars.ToArray());
    }

    public static string? ValidateCoordinates(
        decimal? latitude, decimal? longitude, string subjectFa)
    {
        if ((latitude is null) != (longitude is null))
            return $"مختصات {subjectFa} باید هر دو با هم (عرض و طول جغرافیایی) وارد شود یا هیچ‌کدام.";
        if (latitude is < -90 or > 90)
            return $"عرض جغرافیایی {subjectFa} باید بین ۹۰- تا ۹۰ باشد.";
        if (longitude is < -180 or > 180)
            return $"طول جغرافیایی {subjectFa} باید بین ۱۸۰- تا ۱۸۰ باشد.";
        return null;
    }

    private static string? ValidatePhone(string? phone, string subjectFa)
    {
        var value = Trimmed(phone);
        if (value is null)
            return $"شماره تماس {subjectFa} الزامی است.";
        if (value.Length > 30
            || value.Any(ch => !(char.IsDigit(ch)
                || ch is '+' or '-' or ' ' or '(' or ')')))
            return $"شماره تماس {subjectFa} معتبر نیست؛ فقط رقم و نویسه‌های + - ( ) و فاصله مجاز است.";
        return null;
    }

    // ---------------- خودرو ----------------

    private static string? ValidateVehicle(VehicleRequest input)
    {
        var plate = Trimmed(input.PlateNumber);
        if (plate is null || plate.Length > 30
            || NormalizePlate(plate).Length < 4)
            return "پلاک خودرو الزامی است و حداکثر ۳۰ نویسه می‌تواند باشد.";
        if (!string.IsNullOrWhiteSpace(input.Type)
            && !VehicleTypes.IsValid(input.Type.Trim()))
            return "نوع خودرو معتبر نیست؛ یکی از Truck (کامیون)، Pickup (وانت)، Van (ون)، Motorcycle (موتورسیکلت) یا Other (سایر) باشد.";
        if (!string.IsNullOrWhiteSpace(input.Status)
            && !VehicleStatuses.IsValid(input.Status.Trim()))
            return "وضعیت خودرو معتبر نیست؛ یکی از Active (فعال)، Maintenance (در تعمیر) یا Inactive (غیرفعال) باشد.";
        if (input.CapacityWeightKg is < 0)
            return "ظرفیت وزن خودرو نمی‌تواند منفی باشد؛ خالی یعنی نامشخص.";
        if (input.CapacityVolumeM3 is < 0)
            return "ظرفیت حجم خودرو نمی‌تواند منفی باشد؛ خالی یعنی نامشخص.";
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return "توضیحات خودرو حداکثر ۱۰۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.IdempotencyKey)?.Length ?? 0) > 100)
            return "کلید Idempotency حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        return null;
    }

    private static async Task<Vehicle?> LoadVehicleAsync(
        HasebDbContext db, int id, CancellationToken ct) =>
        await db.Vehicles.Include(v => v.Warehouse)
            .SingleOrDefaultAsync(v => v.Id == id, ct);

    public static async Task<decimal> VehicleStockQuantityAsync(
        HasebDbContext db, int warehouseId, CancellationToken ct = default) =>
        await db.InventoryBalances.AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId)
            .SumAsync(b => (decimal?)b.Quantity, ct) ?? 0m;

    // سابقه‌ی انبار خودرو: هر گردش، مانده، بارگیری، انتقال، رزرو یا
    // سفارشی که به آن ارجاع دهد. چنین خودرویی حذف نمی‌شود.
    public static async Task<bool> WarehouseHasHistoryAsync(
        HasebDbContext db, int warehouseId, CancellationToken ct = default) =>
        await db.StockMovements.AnyAsync(m => m.WarehouseId == warehouseId, ct)
        || await db.InventoryBalances.AnyAsync(b => b.WarehouseId == warehouseId, ct)
        || await db.SalesLoadings.AnyAsync(l => l.TransitWarehouseId == warehouseId
            || l.FromWarehouseId == warehouseId, ct)
        || await db.StockTransfers.AnyAsync(t => t.FromWarehouseId == warehouseId
            || t.ToWarehouseId == warehouseId
            || t.TransitWarehouseId == warehouseId, ct)
        || await db.StockReservations.AnyAsync(r => r.WarehouseId == warehouseId, ct)
        || await db.SalesOrders.AnyAsync(o => o.WarehouseId == warehouseId, ct)
        || await db.WarehouseProductSettings.AnyAsync(
            s => s.WarehouseId == warehouseId, ct);

    public static async Task<VehicleResult> CreateVehicleAsync(
        HasebDbContext db, VehicleRequest input, CancellationToken ct = default)
    {
        var error = ValidateVehicle(input);
        if (error is not null)
            return new VehicleResult(FleetStatus.BadRequest, Error: error);

        var idempotencyKey = Trimmed(input.IdempotencyKey);
        if (idempotencyKey is not null)
        {
            var existing = await db.Vehicles.Include(v => v.Warehouse)
                .SingleOrDefaultAsync(v => v.IdempotencyKey == idempotencyKey, ct);
            if (existing is not null)
                return new VehicleResult(FleetStatus.Replayed, existing);
        }

        var main = await InventoryService.EnsureDefaultWarehouseAsync(db, ct);
        var plate = input.PlateNumber!.Trim();
        var normalized = NormalizePlate(plate);
        if (await db.Vehicles.AnyAsync(v => v.PlateNormalized == normalized, ct))
            return new VehicleResult(FleetStatus.Conflict,
                Error: "خودرویی با این پلاک قبلاً ثبت شده است.");

        // انبار در راه اختصاصی: یا نگاشت انبار موجود بی‌خودرو، یا ساخت
        // خودکار در همان تراکنش (سند طراحی بخش ۳).
        Warehouse? warehouse = null;
        var autoCreated = input.WarehouseId is null;
        if (input.WarehouseId is not null)
        {
            warehouse = await db.Warehouses.SingleOrDefaultAsync(
                w => w.Id == input.WarehouseId, ct);
            if (warehouse is null)
                return new VehicleResult(FleetStatus.BadRequest,
                    Error: "انبار انتخاب‌شده پیدا نشد.");
            if (warehouse.Type != WarehouseTypes.Transit)
                return new VehicleResult(FleetStatus.BadRequest,
                    Error: "انبار خودرو باید از نوع در راه باشد؛ انبار اصلی و قرنطینه به خودرو وصل نمی‌شوند.");
            if (await db.Vehicles.AnyAsync(v => v.WarehouseId == warehouse.Id, ct))
                return new VehicleResult(FleetStatus.Conflict,
                    Error: "این انبار در راه قبلاً به خودروی دیگری وصل شده است.");
        }

        var status = Trimmed(input.Status) ?? VehicleStatuses.Active;
        var now = DateTime.UtcNow;
        await using var tx = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        try
        {
            if (autoCreated)
            {
                warehouse = new Warehouse
                {
                    BranchId = main.BranchId,
                    // کد موقت یکتا؛ بعد از ساخت خودرو به VEH-{id} می‌رسد.
                    Code = $"VEH-{Guid.NewGuid():N}"[..20],
                    Name = $"خودرو {plate}",
                    Type = WarehouseTypes.Transit,
                    IsActive = status == VehicleStatuses.Active,
                    AllowNegativeStock = false
                };
                db.Warehouses.Add(warehouse);
                await db.SaveChangesAsync(ct);
            }
            else if (status == VehicleStatuses.Active && !warehouse!.IsActive)
            {
                warehouse.IsActive = true;
            }

            var vehicle = new Vehicle
            {
                BranchId = main.BranchId,
                PlateNumber = plate,
                PlateNormalized = normalized,
                Type = Trimmed(input.Type) ?? VehicleTypes.Pickup,
                CapacityWeightKg = input.CapacityWeightKg,
                CapacityVolumeM3 = input.CapacityVolumeM3,
                IsRefrigerated = input.IsRefrigerated,
                Status = status,
                WarehouseId = warehouse!.Id,
                Notes = Trimmed(input.Notes),
                CreatedAt = now,
                UpdatedAt = now,
                IdempotencyKey = idempotencyKey
            };
            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync(ct);

            if (autoCreated)
            {
                warehouse.Code = $"VEH-{vehicle.Id}";
                await db.SaveChangesAsync(ct);
            }
            if (tx is not null)
                await tx.CommitAsync(ct);
            return new VehicleResult(FleetStatus.Created,
                await LoadVehicleAsync(db, vehicle.Id, ct));
        }
        catch (DbUpdateException)
        {
            if (tx is not null)
                await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (idempotencyKey is not null)
            {
                var replay = await db.Vehicles.Include(v => v.Warehouse)
                    .SingleOrDefaultAsync(v => v.IdempotencyKey == idempotencyKey, ct);
                if (replay is not null)
                    return new VehicleResult(FleetStatus.Replayed, replay);
            }
            return new VehicleResult(FleetStatus.Conflict,
                Error: "خودرویی با این پلاک یا این انبار در راه قبلاً ثبت شده است.");
        }
    }

    public static async Task<VehicleResult> UpdateVehicleAsync(
        HasebDbContext db, int id, VehicleRequest input,
        CancellationToken ct = default)
    {
        var vehicle = await db.Vehicles.Include(v => v.Warehouse)
            .SingleOrDefaultAsync(v => v.Id == id, ct);
        if (vehicle is null)
            return new VehicleResult(FleetStatus.NotFound,
                Error: "خودرو پیدا نشد.");
        var error = ValidateVehicle(input);
        if (error is not null)
            return new VehicleResult(FleetStatus.BadRequest, Error: error);

        var plate = input.PlateNumber!.Trim();
        var normalized = NormalizePlate(plate);
        if (await db.Vehicles.AnyAsync(
                v => v.PlateNormalized == normalized && v.Id != id, ct))
            return new VehicleResult(FleetStatus.Conflict,
                Error: "خودرویی با این پلاک قبلاً ثبت شده است.");

        var status = Trimmed(input.Status) ?? vehicle.Status;
        var statusError = await ValidateStatusChangeAsync(db, vehicle, status, ct);
        if (statusError is not null)
            return new VehicleResult(FleetStatus.Conflict, Error: statusError);

        vehicle.PlateNumber = plate;
        vehicle.PlateNormalized = normalized;
        vehicle.Type = Trimmed(input.Type) ?? vehicle.Type;
        vehicle.CapacityWeightKg = input.CapacityWeightKg;
        vehicle.CapacityVolumeM3 = input.CapacityVolumeM3;
        vehicle.IsRefrigerated = input.IsRefrigerated;
        vehicle.Notes = Trimmed(input.Notes);
        ApplyStatus(vehicle, status);
        // نام انبار خودساخته با پلاک هم‌گام می‌ماند.
        if (vehicle.Warehouse is not null
            && vehicle.Warehouse.Code == $"VEH-{vehicle.Id}")
            vehicle.Warehouse.Name = $"خودرو {plate}";
        vehicle.UpdatedAt = DateTime.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new VehicleResult(FleetStatus.Conflict,
                Error: "خودرویی با این پلاک قبلاً ثبت شده است.");
        }
        return new VehicleResult(FleetStatus.Ok,
            await LoadVehicleAsync(db, id, ct));
    }

    private static async Task<string?> ValidateStatusChangeAsync(
        HasebDbContext db, Vehicle vehicle, string status, CancellationToken ct)
    {
        if (status == VehicleStatuses.Active || status == vehicle.Status)
            return null;
        var stock = await VehicleStockQuantityAsync(db, vehicle.WarehouseId, ct);
        if (stock > 0)
            return "این خودرو هنوز موجودی بارگیری‌شده دارد و تا تعیین تکلیف بار (تحویل یا برگشت به انبار) نمی‌تواند در تعمیر یا غیرفعال شود.";
        return null;
    }

    private static void ApplyStatus(Vehicle vehicle, string status)
    {
        vehicle.Status = status;
        if (vehicle.Warehouse is not null)
            vehicle.Warehouse.IsActive = status == VehicleStatuses.Active;
    }

    public static async Task<VehicleResult> SetVehicleStatusAsync(
        HasebDbContext db, int id, string? status, CancellationToken ct = default)
    {
        var vehicle = await db.Vehicles.Include(v => v.Warehouse)
            .SingleOrDefaultAsync(v => v.Id == id, ct);
        if (vehicle is null)
            return new VehicleResult(FleetStatus.NotFound,
                Error: "خودرو پیدا نشد.");
        var value = Trimmed(status);
        if (!VehicleStatuses.IsValid(value))
            return new VehicleResult(FleetStatus.BadRequest,
                Error: "وضعیت خودرو معتبر نیست؛ یکی از Active (فعال)، Maintenance (در تعمیر) یا Inactive (غیرفعال) باشد.");
        var statusError = await ValidateStatusChangeAsync(db, vehicle, value!, ct);
        if (statusError is not null)
            return new VehicleResult(FleetStatus.Conflict, Error: statusError);
        ApplyStatus(vehicle, value!);
        vehicle.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return new VehicleResult(FleetStatus.Ok,
            await LoadVehicleAsync(db, id, ct));
    }

    public static async Task<VehicleResult> DeleteVehicleAsync(
        HasebDbContext db, int id, CancellationToken ct = default)
    {
        var vehicle = await db.Vehicles.Include(v => v.Warehouse)
            .SingleOrDefaultAsync(v => v.Id == id, ct);
        if (vehicle is null)
            return new VehicleResult(FleetStatus.NotFound,
                Error: "خودرو پیدا نشد.");
        if (await WarehouseHasHistoryAsync(db, vehicle.WarehouseId, ct))
            return new VehicleResult(FleetStatus.Conflict,
                Error: "این خودرو سابقه‌ی بارگیری/گردش انبار دارد و قابل حذف نیست؛ به‌جای حذف، خودرو را غیرفعال کنید.");

        var warehouse = vehicle.Warehouse;
        var autoCreated = warehouse is not null
            && warehouse.Code == $"VEH-{vehicle.Id}";
        await using var tx = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        db.Vehicles.Remove(vehicle);
        await db.SaveChangesAsync(ct);
        // انبار خودساخته‌ی بی‌سابقه همراه خودرو می‌رود؛ انبار نگاشت‌شده
        // موجود می‌ماند و فقط اتصالش برداشته شده است.
        if (autoCreated && warehouse is not null)
        {
            db.Warehouses.Remove(warehouse);
            await db.SaveChangesAsync(ct);
        }
        if (tx is not null)
            await tx.CommitAsync(ct);
        return new VehicleResult(FleetStatus.Ok);
    }

    // ---------------- راننده ----------------

    private static string? ValidateDriver(DriverRequest input)
    {
        var name = Trimmed(input.FullName);
        if (name is null || name.Length > 200)
            return "نام راننده الزامی است و حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        var phoneError = ValidatePhone(input.Phone, "راننده");
        if (phoneError is not null)
            return phoneError;
        if ((Trimmed(input.LicenseNumber)?.Length ?? 0) > 50)
            return "شماره گواهینامه حداکثر ۵۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.LicenseType)?.Length ?? 0) > 50)
            return "نوع گواهینامه حداکثر ۵۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return "توضیحات راننده حداکثر ۱۰۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.IdempotencyKey)?.Length ?? 0) > 100)
            return "کلید Idempotency حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        return null;
    }

    private static async Task<Driver?> LoadDriverAsync(
        HasebDbContext db, int id, CancellationToken ct) =>
        await db.Drivers.Include(d => d.User)
            .SingleOrDefaultAsync(d => d.Id == id, ct);

    private static async Task<string?> ValidateDriverUserAsync(
        HasebDbContext db, int? userId, int exceptDriverId, CancellationToken ct)
    {
        if (userId is null)
            return null;
        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return "حساب کاربری انتخاب‌شده برای راننده پیدا نشد.";
        if (!user.IsActive)
            return "حساب کاربری انتخاب‌شده غیرفعال است و به راننده وصل نمی‌شود.";
        if (await db.Drivers.AnyAsync(
                d => d.UserId == userId && d.Id != exceptDriverId, ct))
            return "این حساب کاربری قبلاً به راننده‌ی دیگری وصل شده است.";
        return null;
    }

    public static async Task<DriverResult> CreateDriverAsync(
        HasebDbContext db, DriverRequest input, CancellationToken ct = default)
    {
        var error = ValidateDriver(input);
        if (error is not null)
            return new DriverResult(FleetStatus.BadRequest, Error: error);

        var idempotencyKey = Trimmed(input.IdempotencyKey);
        if (idempotencyKey is not null)
        {
            var existing = await db.Drivers.Include(d => d.User)
                .SingleOrDefaultAsync(d => d.IdempotencyKey == idempotencyKey, ct);
            if (existing is not null)
                return new DriverResult(FleetStatus.Replayed, existing);
        }

        var userError = await ValidateDriverUserAsync(db, input.UserId, 0, ct);
        if (userError is not null)
            return new DriverResult(
                userError.Contains("قبلاً") ? FleetStatus.Conflict
                    : FleetStatus.BadRequest,
                Error: userError);

        var main = await InventoryService.EnsureDefaultWarehouseAsync(db, ct);
        var now = DateTime.UtcNow;
        var driver = new Driver
        {
            BranchId = main.BranchId,
            FullName = input.FullName!.Trim(),
            Phone = input.Phone!.Trim(),
            LicenseNumber = Trimmed(input.LicenseNumber),
            LicenseType = Trimmed(input.LicenseType),
            LicenseExpiryDate = input.LicenseExpiryDate,
            IsActive = input.IsActive,
            UserId = input.UserId,
            Notes = Trimmed(input.Notes),
            CreatedAt = now,
            UpdatedAt = now,
            IdempotencyKey = idempotencyKey
        };
        db.Drivers.Add(driver);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (idempotencyKey is not null)
            {
                var replay = await db.Drivers.Include(d => d.User)
                    .SingleOrDefaultAsync(d => d.IdempotencyKey == idempotencyKey, ct);
                if (replay is not null)
                    return new DriverResult(FleetStatus.Replayed, replay);
            }
            return new DriverResult(FleetStatus.Conflict,
                Error: "این حساب کاربری قبلاً به راننده‌ی دیگری وصل شده است.");
        }
        return new DriverResult(FleetStatus.Created,
            await LoadDriverAsync(db, driver.Id, ct));
    }

    public static async Task<DriverResult> UpdateDriverAsync(
        HasebDbContext db, int id, DriverRequest input,
        CancellationToken ct = default)
    {
        var driver = await db.Drivers.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (driver is null)
            return new DriverResult(FleetStatus.NotFound,
                Error: "راننده پیدا نشد.");
        var error = ValidateDriver(input);
        if (error is not null)
            return new DriverResult(FleetStatus.BadRequest, Error: error);
        var userError = await ValidateDriverUserAsync(db, input.UserId, id, ct);
        if (userError is not null)
            return new DriverResult(
                userError.Contains("قبلاً") ? FleetStatus.Conflict
                    : FleetStatus.BadRequest,
                Error: userError);

        driver.FullName = input.FullName!.Trim();
        driver.Phone = input.Phone!.Trim();
        driver.LicenseNumber = Trimmed(input.LicenseNumber);
        driver.LicenseType = Trimmed(input.LicenseType);
        driver.LicenseExpiryDate = input.LicenseExpiryDate;
        driver.IsActive = input.IsActive;
        driver.UserId = input.UserId;
        driver.Notes = Trimmed(input.Notes);
        driver.UpdatedAt = DateTime.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new DriverResult(FleetStatus.Conflict,
                Error: "این حساب کاربری قبلاً به راننده‌ی دیگری وصل شده است.");
        }
        return new DriverResult(FleetStatus.Ok, await LoadDriverAsync(db, id, ct));
    }

    public static async Task<DriverResult> SetDriverActiveAsync(
        HasebDbContext db, int id, bool isActive, CancellationToken ct = default)
    {
        var driver = await db.Drivers.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (driver is null)
            return new DriverResult(FleetStatus.NotFound,
                Error: "راننده پیدا نشد.");
        driver.IsActive = isActive;
        driver.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return new DriverResult(FleetStatus.Ok, await LoadDriverAsync(db, id, ct));
    }

    // در فاز A راننده هنوز سابقه‌ی سفر ندارد؛ از فاز B سفر/تحویل/وصول
    // راننده این حذف را 409 می‌کند و غیرفعال‌سازی راه درست می‌شود.
    public static async Task<DriverResult> DeleteDriverAsync(
        HasebDbContext db, int id, CancellationToken ct = default)
    {
        var driver = await db.Drivers.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (driver is null)
            return new DriverResult(FleetStatus.NotFound,
                Error: "راننده پیدا نشد.");
        db.Drivers.Remove(driver);
        await db.SaveChangesAsync(ct);
        return new DriverResult(FleetStatus.Ok);
    }

    // ---------------- مسیر توزیع ----------------

    private static string? ValidateRoute(RouteRequest input)
    {
        var code = Trimmed(input.Code);
        var name = Trimmed(input.Name);
        if (code is null || code.Length > 50)
            return "کد مسیر الزامی است و حداکثر ۵۰ نویسه می‌تواند باشد.";
        if (name is null || name.Length > 200)
            return "نام مسیر الزامی است و حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.City)?.Length ?? 0) > 100)
            return "نام شهر حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.Area)?.Length ?? 0) > 200)
            return "نام ناحیه حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.Description)?.Length ?? 0) > 500)
            return "شرح مسیر حداکثر ۵۰۰ نویسه می‌تواند باشد.";
        var coordinateError = ValidateCoordinates(
            input.CenterLatitude, input.CenterLongitude, "مرکز مسیر");
        if (coordinateError is not null)
            return coordinateError;
        if ((Trimmed(input.IdempotencyKey)?.Length ?? 0) > 100)
            return "کلید Idempotency حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        return null;
    }

    public static async Task<RouteResult> CreateRouteAsync(
        HasebDbContext db, RouteRequest input, CancellationToken ct = default)
    {
        var error = ValidateRoute(input);
        if (error is not null)
            return new RouteResult(FleetStatus.BadRequest, Error: error);

        var idempotencyKey = Trimmed(input.IdempotencyKey);
        if (idempotencyKey is not null)
        {
            var existing = await db.DistributionRoutes.AsNoTracking()
                .SingleOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, ct);
            if (existing is not null)
                return new RouteResult(FleetStatus.Replayed, existing);
        }

        var main = await InventoryService.EnsureDefaultWarehouseAsync(db, ct);
        var code = input.Code!.Trim();
        if (await db.DistributionRoutes.AnyAsync(
                r => r.BranchId == main.BranchId && r.Code == code, ct))
            return new RouteResult(FleetStatus.Conflict,
                Error: "کد مسیر در این شعبه تکراری است.");

        var now = DateTime.UtcNow;
        var route = new DistributionRoute
        {
            BranchId = main.BranchId,
            Code = code,
            Name = input.Name!.Trim(),
            City = Trimmed(input.City),
            Area = Trimmed(input.Area),
            Description = Trimmed(input.Description),
            IsActive = input.IsActive,
            CenterLatitude = input.CenterLatitude,
            CenterLongitude = input.CenterLongitude,
            CreatedAt = now,
            UpdatedAt = now,
            IdempotencyKey = idempotencyKey
        };
        db.DistributionRoutes.Add(route);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (idempotencyKey is not null)
            {
                var replay = await db.DistributionRoutes.AsNoTracking()
                    .SingleOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, ct);
                if (replay is not null)
                    return new RouteResult(FleetStatus.Replayed, replay);
            }
            return new RouteResult(FleetStatus.Conflict,
                Error: "کد مسیر در این شعبه تکراری است.");
        }
        return new RouteResult(FleetStatus.Created, route);
    }

    public static async Task<RouteResult> UpdateRouteAsync(
        HasebDbContext db, int id, RouteRequest input,
        CancellationToken ct = default)
    {
        var route = await db.DistributionRoutes
            .SingleOrDefaultAsync(r => r.Id == id, ct);
        if (route is null)
            return new RouteResult(FleetStatus.NotFound,
                Error: "مسیر توزیع پیدا نشد.");
        var error = ValidateRoute(input);
        if (error is not null)
            return new RouteResult(FleetStatus.BadRequest, Error: error);

        var code = input.Code!.Trim();
        if (await db.DistributionRoutes.AnyAsync(
                r => r.BranchId == route.BranchId && r.Code == code
                    && r.Id != id, ct))
            return new RouteResult(FleetStatus.Conflict,
                Error: "کد مسیر در این شعبه تکراری است.");

        route.Code = code;
        route.Name = input.Name!.Trim();
        route.City = Trimmed(input.City);
        route.Area = Trimmed(input.Area);
        route.Description = Trimmed(input.Description);
        route.IsActive = input.IsActive;
        route.CenterLatitude = input.CenterLatitude;
        route.CenterLongitude = input.CenterLongitude;
        route.UpdatedAt = DateTime.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new RouteResult(FleetStatus.Conflict,
                Error: "کد مسیر در این شعبه تکراری است.");
        }
        return new RouteResult(FleetStatus.Ok, route);
    }

    public static async Task<RouteResult> SetRouteActiveAsync(
        HasebDbContext db, int id, bool isActive, CancellationToken ct = default)
    {
        var route = await db.DistributionRoutes
            .SingleOrDefaultAsync(r => r.Id == id, ct);
        if (route is null)
            return new RouteResult(FleetStatus.NotFound,
                Error: "مسیر توزیع پیدا نشد.");
        route.IsActive = isActive;
        route.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return new RouteResult(FleetStatus.Ok, route);
    }

    public static async Task<RouteResult> DeleteRouteAsync(
        HasebDbContext db, int id, CancellationToken ct = default)
    {
        var route = await db.DistributionRoutes
            .SingleOrDefaultAsync(r => r.Id == id, ct);
        if (route is null)
            return new RouteResult(FleetStatus.NotFound,
                Error: "مسیر توزیع پیدا نشد.");
        if (await db.Customers.AnyAsync(c => c.RouteId == id, ct))
            return new RouteResult(FleetStatus.Conflict,
                Error: "این مسیر مشتری منتسب دارد و قابل حذف نیست؛ اول انتساب مشتری‌ها را بردارید یا مسیر را غیرفعال کنید.");
        db.DistributionRoutes.Remove(route);
        await db.SaveChangesAsync(ct);
        return new RouteResult(FleetStatus.Ok);
    }

    // جایگزینی کامل انتساب مشتری‌های مسیر؛ مشتری روی مسیر دیگر به این
    // مسیر منتقل می‌شود و مشتری حذف‌شده از فهرست بی‌مسیر می‌شود. ترتیب
    // ویزیت از ترتیب فهرست ورودی ساخته می‌شود.
    public static async Task<RouteAssignmentResult> AssignRouteCustomersAsync(
        HasebDbContext db, int routeId, IReadOnlyList<int>? customerIds,
        CancellationToken ct = default)
    {
        var route = await db.DistributionRoutes
            .SingleOrDefaultAsync(r => r.Id == routeId, ct);
        if (route is null)
            return new RouteAssignmentResult(FleetStatus.NotFound,
                Error: "مسیر توزیع پیدا نشد.");
        if (!route.IsActive)
            return new RouteAssignmentResult(FleetStatus.BadRequest,
                Error: "مسیر غیرفعال است و مشتری به آن منتسب نمی‌شود؛ اول مسیر را فعال کنید.");

        var requested = (customerIds ?? Array.Empty<int>())
            .Distinct().ToList();
        var customers = await db.Customers
            .Where(c => requested.Contains(c.Id)).ToListAsync(ct);
        if (customers.Count != requested.Count)
            return new RouteAssignmentResult(FleetStatus.BadRequest,
                Error: "یکی از مشتری‌های انتخاب‌شده پیدا نشد.");
        if (customers.Any(c => c.BranchId != route.BranchId))
            return new RouteAssignmentResult(FleetStatus.BadRequest,
                Error: "مشتری شعبه‌ی دیگر به مسیر این شعبه منتسب نمی‌شود.");

        var current = await db.Customers
            .Where(c => c.RouteId == routeId).ToListAsync(ct);
        var moved = customers
            .Where(c => c.RouteId is not null && c.RouteId != routeId)
            .Select(c => c.Id).ToList();
        var removed = current
            .Where(c => !requested.Contains(c.Id))
            .Select(c => c.Id).ToList();
        var now = DateTime.UtcNow;
        foreach (var customer in current.Where(c => !requested.Contains(c.Id)))
        {
            customer.RouteId = null;
            customer.RouteSequence = null;
            customer.UpdatedAt = now;
        }
        for (var i = 0; i < requested.Count; i++)
        {
            var customer = customers.Single(c => c.Id == requested[i]);
            customer.RouteId = routeId;
            customer.RouteSequence = i + 1;
            customer.UpdatedAt = now;
        }
        route.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        return new RouteAssignmentResult(FleetStatus.Ok, route,
            AssignedCustomerIds: requested,
            RemovedCustomerIds: removed,
            MovedCustomerIds: moved);
    }
}
