using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// سفر توزیع، بارگیری روی خودرو، تحویل توقف و وصول راننده (فاز B
// توزیع؛ سند طراحی docs/design/distribution-fleet-fa.md بخش‌های ۴ تا
// ۷). این سرویس منطق موجودی/فاکتور/دریافت را بازنویسی نمی‌کند:
// بارگیری، تحویل، مرجوعی و دریافت همان اسناد FulfillmentService
// هستند و فقط مقصد بارگیری انبار در راهِ خودروی سفر و ارجاع سفر/توقف
// به آن‌ها اضافه می‌شود. مالکیت راننده سمت سرور بررسی می‌شود: راننده
// فقط سفر خودش را می‌بیند و روی آن اقدام می‌کند (سفر دیگران 404).
// تحویل وجه به خزانه، بستن مالی سفر و مغایرت‌گیری موجودی خودرو
// فاز C است؛ اینجا وصول «در انتظار تحویل به خزانه» ثبت می‌شود.

// تنظیم توزیع از پیکربندی (Program.cs):
//   Distribution:CapacityEnforcement = Warn (پیش‌فرض) | Block
// در حالت Warn عبور از ظرفیت/زنجیره‌ی سرد فقط هشدار برمی‌گرداند؛ در
// حالت Block بدون تأیید صریح دارنده‌ی دسترسی override رد می‌شود.
public record DistributionSettings(string CapacityEnforcement)
{
    public bool BlockCapacity => string.Equals(CapacityEnforcement,
        "Block", StringComparison.OrdinalIgnoreCase);
}

public enum TripResultStatus
{
    Created, Ok, Replayed, NotFound, BadRequest, Conflict, Forbidden
}

// اقدام‌کننده‌ی سفر: ScopeAll یعنی مدیر/انبار (همه‌ی سفرها)؛ در غیر
// این صورت راننده است و سفر فقط از اتصال Driver.UserId خوانده می‌شود.
public record TripActor(int UserId, bool ScopeAll, bool CanOverrideCapacity);

public record CreateTripRequest(
    DateOnly? TripDate, int VehicleId, int DriverId, int? RouteId = null,
    string? Notes = null, IReadOnlyList<int>? OrderIds = null,
    bool AllowOverCapacity = false, string? IdempotencyKey = null);

public record UpdateTripRequest(
    DateOnly? TripDate, int VehicleId, int DriverId, int? RouteId = null,
    string? Notes = null, bool AllowOverCapacity = false);

public record AssignOrdersRequest(
    IReadOnlyList<int>? OrderIds = null, bool AllowOverCapacity = false);

public record TripTransitionRequest(
    string? TargetStatus = null, string? Reason = null);

public record LoadStopRequest(
    IReadOnlyList<FulfillmentLineRequest>? Lines = null,
    bool AllowOverCapacity = false, string? Notes = null,
    string? IdempotencyKey = null);

public record DeliverStopRequest(
    IReadOnlyList<FulfillmentLineRequest>? Lines = null,
    string? ReceiverName = null, string? Notes = null,
    string? IdempotencyKey = null);

public record FailStopRequest(string? Reason = null);

public record ReturnStopRequest(
    IReadOnlyList<FulfillmentLineRequest>? Lines = null,
    string? Reason = null, string? Notes = null,
    string? IdempotencyKey = null);

public record CollectAtStopRequest(
    decimal Amount, string? Method = null,
    IReadOnlyList<PaymentAllocationRequest>? Allocations = null,
    ChequeDetails? Cheque = null, string? Reference = null,
    string? Notes = null, string? IdempotencyKey = null);

public record TripResult(
    TripResultStatus Status, DistributionTrip? Trip = null,
    TripStop? Stop = null, SalesLoading? Loading = null,
    SalesDelivery? Delivery = null, SalesInvoice? Invoice = null,
    SalesReturn? Return = null, DriverCollection? Collection = null,
    CustomerPayment? Payment = null,
    IReadOnlyList<string>? Warnings = null, string? Error = null,
    bool CapacityOverrideUsed = false);

// خلاصه‌ی ظرفیت محاسبه‌شده؛ وزن/حجم خالی یعنی هیچ ردیفی داده‌ی معلوم
// ندارد. ردیف نامشخص جدا شمرده می‌شود تا کاربر بداند کنترل ناقص است.
public record CapacitySummary(
    decimal? WeightKg, decimal? VolumeM3,
    decimal? CapacityWeightKg, decimal? CapacityVolumeM3,
    int UnknownWeightLines, int UnknownVolumeLines,
    bool OverWeight, bool OverVolume, bool ColdChainViolation,
    IReadOnlyList<string> Warnings);

public record AssignableOrderInfo(
    SalesOrder Order, decimal? WeightKg, decimal? VolumeM3,
    int UnknownWeightLines, int UnknownVolumeLines,
    bool RequiresRefrigeration);

public record DriverBalanceInfo(
    int DriverId, string DriverName, decimal CashPending,
    decimal CardPending, decimal ChequePending, decimal TotalPending,
    int PendingCount, DateTime? OldestCollectedAt);

public static class TripService
{
    private const int TripLockNamespace = 727020;
    private const int ReturnLockNamespace = 727021;

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Fmt(decimal value) => value.ToString("0.###");

    private static TripResult Bad(string error) =>
        new(TripResultStatus.BadRequest, Error: error);

    private static TripResult Conflict(string error,
        DistributionTrip? trip = null) =>
        new(TripResultStatus.Conflict, trip, Error: error);

    private static TripResult NotFound(string error) =>
        new(TripResultStatus.NotFound, Error: error);

    private static TripResult Forbidden(string error) =>
        new(TripResultStatus.Forbidden, Error: error);

    private static async Task LockAsync(
        HasebDbContext db, int ns, int key, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { ns, key }, ct);
    }

    // راننده‌ی متصل به حساب کاربری؛ «سفرهای من» فقط از همین اتصال است.
    public static async Task<Driver?> DriverOfUserAsync(
        HasebDbContext db, int userId, CancellationToken ct = default) =>
        await db.Drivers.AsNoTracking()
            .SingleOrDefaultAsync(d => d.UserId == userId, ct);

    public static async Task<DistributionTrip?> LoadTripAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.DistributionTrips
            .Include(t => t.Vehicle).ThenInclude(v => v!.Warehouse)
            .Include(t => t.Driver)
            .Include(t => t.Route)
            .Include(t => t.Stops.OrderBy(s => s.Sequence).ThenBy(s => s.Id))
                .ThenInclude(s => s.Customer)
            .Include(t => t.Stops)
                .ThenInclude(s => s.SalesOrder!)
                    .ThenInclude(o => o.Lines.OrderBy(l => l.SortOrder)
                        .ThenBy(l => l.Id))
                        .ThenInclude(l => l.Product)
            .SingleOrDefaultAsync(t => t.Id == id, ct);

    // بررسی مالکیت: راننده سفر دیگران را نمی‌بیند (404، بدون افشای
    // وجود سفر). خروجی دوم راننده‌ی اقدام‌کننده در حالت راننده است.
    private static async Task<(DistributionTrip? Trip, Driver? ActorDriver,
        TripResult? Error)> LoadScopedTripAsync(
        HasebDbContext db, int tripId, TripActor actor, CancellationToken ct)
    {
        Driver? actorDriver = null;
        if (!actor.ScopeAll)
        {
            actorDriver = await DriverOfUserAsync(db, actor.UserId, ct);
            if (actorDriver is null)
                return (null, null, Forbidden(
                    "حساب کاربری شما به هیچ راننده‌ای وصل نیست؛ برای مشاهده‌ی سفرها با مدیر توزیع هماهنگ کنید."));
            if (!actorDriver.IsActive)
                return (null, null, Forbidden(
                    "راننده‌ی متصل به حساب شما غیرفعال است و نمی‌تواند روی سفر اقدام کند."));
        }
        var trip = await LoadTripAsync(db, tripId, ct);
        if (trip is null
            || (actorDriver is not null && trip.DriverId != actorDriver.Id))
            return (null, actorDriver, NotFound("سفر پیدا نشد."));
        return (trip, actorDriver, null);
    }

    private static string InvalidTransition(
        DistributionTrip trip, string action)
    {
        var allowed = TripStatuses.AllowedTransitions(trip.Status);
        var allowedText = allowed.Length == 0
            ? "هیچ گذاری از این وضعیت مجاز نیست"
            : "گذارهای مجاز: " + string.Join("، ",
                allowed.Select(TripStatuses.Label));
        return $"سفر {trip.TripNumber} در وضعیت «{TripStatuses.Label(trip.Status)}» است و {action} روی آن ممکن نیست؛ {allowedText}.";
    }

    // ---- ظرفیت و زنجیره‌ی سرد ----

    private static CapacitySummary SummarizeCapacity(
        Vehicle vehicle,
        IEnumerable<(Product Product, decimal Quantity)> items)
    {
        decimal weight = 0, volume = 0;
        var knownWeight = false;
        var knownVolume = false;
        var unknownWeight = 0;
        var unknownVolume = 0;
        var coldChain = false;
        foreach (var (product, quantity) in items)
        {
            if (quantity <= 0)
                continue;
            if (product.WeightKgPerUnit is not null)
            {
                weight += product.WeightKgPerUnit.Value * quantity;
                knownWeight = true;
            }
            else
                unknownWeight++;
            if (product.VolumeM3PerUnit is not null)
            {
                volume += product.VolumeM3PerUnit.Value * quantity;
                knownVolume = true;
            }
            else
                unknownVolume++;
            if (product.RequiresRefrigeration && !vehicle.IsRefrigerated)
                coldChain = true;
        }
        var overWeight = vehicle.CapacityWeightKg is not null
            && knownWeight && weight > vehicle.CapacityWeightKg.Value;
        var overVolume = vehicle.CapacityVolumeM3 is not null
            && knownVolume && volume > vehicle.CapacityVolumeM3.Value;
        var warnings = new List<string>();
        if (overWeight)
            warnings.Add(
                $"وزن بار ({Fmt(weight)} کیلوگرم) از ظرفیت خودرو ({Fmt(vehicle.CapacityWeightKg!.Value)} کیلوگرم) بیشتر است.");
        if (overVolume)
            warnings.Add(
                $"حجم بار ({Fmt(volume)} مترمکعب) از ظرفیت خودرو ({Fmt(vehicle.CapacityVolumeM3!.Value)} مترمکعب) بیشتر است.");
        if (coldChain)
            warnings.Add(
                "در بار کالای نیازمند زنجیره‌ی سرد هست ولی خودرو یخچال‌دار نیست.");
        if (unknownWeight > 0 && vehicle.CapacityWeightKg is not null)
            warnings.Add(
                $"وزن {unknownWeight} ردیف کالا مشخص نیست؛ کنترل ظرفیت وزن ناقص است.");
        if (unknownVolume > 0 && vehicle.CapacityVolumeM3 is not null)
            warnings.Add(
                $"حجم {unknownVolume} ردیف کالا مشخص نیست؛ کنترل ظرفیت حجم ناقص است.");
        return new CapacitySummary(
            knownWeight ? weight : null, knownVolume ? volume : null,
            vehicle.CapacityWeightKg, vehicle.CapacityVolumeM3,
            unknownWeight, unknownVolume, overWeight, overVolume,
            coldChain, warnings);
    }

    // بار برنامه‌ریزی‌شده‌ی سفر: باقی‌مانده‌ی بارگیری‌نشده‌ی سفارش‌های
    // توقف‌ها + کالای بارگیری‌شده‌ی تحویل‌نشده‌ی همان سفارش‌ها.
    private static IEnumerable<(Product, decimal)> PlannedItems(
        IEnumerable<SalesOrder> orders)
    {
        foreach (var order in orders)
            foreach (var line in order.Lines)
            {
                var quantity = line.BaseQuantity
                    - line.RemainingCancelledQuantity - line.DeliveredQuantity;
                if (quantity > 0 && line.Product is not null)
                    yield return (line.Product, quantity);
            }
    }

    public static CapacitySummary TripCapacity(DistributionTrip trip) =>
        SummarizeCapacity(trip.Vehicle!,
            PlannedItems(trip.Stops
                .Where(s => s.Status != TripStopStatuses.Cancelled)
                .Select(s => s.SalesOrder!)));

    // موجودی فعلی انبار خودرو (شامل مانده‌ی سفرهای قبلی و مرجوعی روی
    // خودرو)؛ مبنای کنترل ظرفیت هنگام بارگیری همین است.
    private static async Task<List<(Product, decimal)>> VehicleStockItemsAsync(
        HasebDbContext db, int warehouseId, CancellationToken ct)
    {
        var balances = await db.InventoryBalances.AsNoTracking()
            .Include(b => b.Product)
            .Where(b => b.WarehouseId == warehouseId && b.Quantity > 0)
            .ToListAsync(ct);
        return balances
            .GroupBy(b => b.ProductId)
            .Select(g => (g.First().Product!, g.Sum(b => b.Quantity)))
            .ToList();
    }

    // اعمال سیاست ظرفیت: هشدارها همیشه برمی‌گردند؛ در حالت Block
    // عبور بدون تأیید مجاز رد می‌شود. خروجی خطا یا null است.
    private static TripResult? EnforceCapacity(
        DistributionSettings settings, CapacitySummary capacity,
        bool allowOverCapacity, TripActor actor,
        DistributionTrip? trip, out bool overrideUsed)
    {
        overrideUsed = false;
        var violation = capacity.OverWeight || capacity.OverVolume
            || capacity.ColdChainViolation;
        if (!violation || !settings.BlockCapacity)
            return null;
        if (!allowOverCapacity)
            return Conflict(
                "کنترل ظرفیت سفر رد شد: " + string.Join(" ", capacity.Warnings)
                + " برای عبور، تأیید مدیر توزیع لازم است.", trip);
        if (!actor.CanOverrideCapacity)
            return Forbidden(
                "برای عبور از ظرفیت خودرو یا زنجیره‌ی سرد دسترسی تأیید ندارید؛ مدیر توزیع باید تأیید کند.");
        overrideUsed = true;
        return null;
    }

    // ---- اعتبارسنجی سفارش قابل انتساب ----

    private static async Task<TripResult?> ValidateAssignableOrdersAsync(
        HasebDbContext db, IReadOnlyList<int> orderIds, int? exceptTripId,
        CancellationToken ct)
    {
        if (orderIds.Count == 0)
            return Bad("دست‌کم یک سفارش برای انتساب به سفر انتخاب کنید.");
        if (orderIds.Any(id => id <= 0)
            || orderIds.GroupBy(id => id).Any(g => g.Count() > 1))
            return Bad("فهرست سفارش‌های سفر معتبر نیست یا تکراری است.");
        var orders = await db.SalesOrders.AsNoTracking()
            .Where(o => orderIds.Contains(o.Id)).ToListAsync(ct);
        if (orders.Count != orderIds.Count)
            return NotFound("یکی از سفارش‌های انتخاب‌شده پیدا نشد.");
        foreach (var order in orders)
        {
            if (order.Status == SalesOrderStatuses.Cancelled)
                return Conflict(
                    $"سفارش {order.OrderNumber} لغوشده است و به سفر منتسب و بارگیری نمی‌شود.");
            if (order.Status is not (SalesOrderStatuses.Confirmed
                    or SalesOrderStatuses.Reserved))
                return Conflict(
                    $"سفارش {order.OrderNumber} در وضعیت «{SalesOrderStatuses.Label(order.Status)}» است؛ فقط سفارش تأییدشده یا رزروشده به سفر منتسب می‌شود.");
        }
        var activeStops = await db.TripStops.AsNoTracking()
            .Include(s => s.DistributionTrip)
            .Where(s => orderIds.Contains(s.SalesOrderId)
                && (s.Status == TripStopStatuses.Pending
                    || s.Status == TripStopStatuses.PartiallyLoaded
                    || s.Status == TripStopStatuses.Loaded)
                && (exceptTripId == null
                    || s.DistributionTripId != exceptTripId))
            .ToListAsync(ct);
        if (activeStops.Count > 0)
        {
            var stop = activeStops[0];
            var order = orders.Single(o => o.Id == stop.SalesOrderId);
            return Conflict(
                $"سفارش {order.OrderNumber} هم‌اکنون روی سفر فعال {stop.DistributionTrip!.TripNumber} است و نمی‌تواند هم‌زمان روی دو سفر باشد.");
        }
        return null;
    }

    private static async Task<List<SalesOrder>> LoadOrdersWithLinesAsync(
        HasebDbContext db, IReadOnlyList<int> orderIds, CancellationToken ct) =>
        await db.SalesOrders
            .Include(o => o.Customer)
            .Include(o => o.Lines).ThenInclude(l => l.Product)
            .Where(o => orderIds.Contains(o.Id)).ToListAsync(ct);

    private static async Task<(Vehicle? Vehicle, Driver? Driver,
        DistributionRoute? Route, List<string> Warnings,
        TripResult? Error)> ValidateTripPartiesAsync(
        HasebDbContext db, int vehicleId, int driverId, int? routeId,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        var vehicle = await db.Vehicles.Include(v => v.Warehouse)
            .SingleOrDefaultAsync(v => v.Id == vehicleId, ct);
        if (vehicle is null)
            return (null, null, null, warnings, NotFound("خودرو پیدا نشد."));
        if (vehicle.Status != VehicleStatuses.Active)
            return (null, null, null, warnings, Conflict(
                $"خودرو {vehicle.PlateNumber} در وضعیت «{VehicleStatuses.Label(vehicle.Status)}» است و برای سفر تازه قابل استفاده نیست."));
        var driver = await db.Drivers
            .SingleOrDefaultAsync(d => d.Id == driverId, ct);
        if (driver is null)
            return (null, null, null, warnings, NotFound("راننده پیدا نشد."));
        if (!driver.IsActive)
            return (null, null, null, warnings, Conflict(
                $"راننده {driver.FullName} غیرفعال است و به سفر منتسب نمی‌شود."));
        if (driver.LicenseExpiryDate is not null
            && driver.LicenseExpiryDate
                < DateOnly.FromDateTime(DateTime.UtcNow))
            warnings.Add(
                $"گواهینامه‌ی راننده {driver.FullName} منقضی شده است.");
        if (driver.UserId is null)
            warnings.Add(
                $"راننده {driver.FullName} به حساب کاربری وصل نیست و سفر را در «سفرهای من» نمی‌بیند.");
        DistributionRoute? route = null;
        if (routeId is not null)
        {
            route = await db.DistributionRoutes
                .SingleOrDefaultAsync(r => r.Id == routeId, ct);
            if (route is null)
                return (null, null, null, warnings,
                    NotFound("مسیر توزیع پیدا نشد."));
            if (!route.IsActive)
                return (null, null, null, warnings, Conflict(
                    $"مسیر {route.Name} غیرفعال است و سفر تازه روی آن ساخته نمی‌شود."));
        }
        return (vehicle, driver, route, warnings, null);
    }

    // ---- ساخت و برنامه‌ریزی سفر ----

    public static async Task<TripResult> CreateTripAsync(
        HasebDbContext db, DistributionSettings settings,
        CreateTripRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (input.TripDate is null)
            return Bad("تاریخ سفر الزامی است.");
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("یادداشت سفر حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        if (key is not null)
        {
            var replay = await db.DistributionTrips.AsNoTracking()
                .SingleOrDefaultAsync(t => t.IdempotencyKey == key, ct);
            if (replay is not null)
                return new TripResult(TripResultStatus.Replayed,
                    await LoadTripAsync(db, replay.Id, ct));
        }

        var (vehicle, driver, route, warnings, partyError) =
            await ValidateTripPartiesAsync(db, input.VehicleId,
                input.DriverId, input.RouteId, ct);
        if (partyError is not null)
            return partyError;

        var orderIds = input.OrderIds ?? Array.Empty<int>();
        List<SalesOrder> orders = new();
        if (orderIds.Count > 0)
        {
            var orderError = await ValidateAssignableOrdersAsync(
                db, orderIds, null, ct);
            if (orderError is not null)
                return orderError;
            orders = await LoadOrdersWithLinesAsync(db, orderIds, ct);
        }

        var capacity = SummarizeCapacity(vehicle!, PlannedItems(orders)
            .Concat(await VehicleStockItemsAsync(db, vehicle!.WarehouseId, ct)));
        warnings.AddRange(capacity.Warnings);
        var capacityError = EnforceCapacity(settings, capacity,
            input.AllowOverCapacity, actor, null, out var overrideUsed);
        if (capacityError is not null)
            return capacityError;

        var trip = new DistributionTrip
        {
            BranchId = vehicle!.BranchId,
            TripDate = input.TripDate.Value,
            VehicleId = vehicle.Id,
            DriverId = driver!.Id,
            RouteId = route?.Id,
            Status = TripStatuses.Planned,
            Notes = Trimmed(input.Notes),
            CapacityOverrideByUserId = overrideUsed ? actor.UserId : null,
            CreatedByUserId = actor.UserId,
            IdempotencyKey = key
        };
        var sequence = 0;
        foreach (var order in orders
                     .OrderBy(o => o.Customer?.RouteSequence ?? int.MaxValue)
                     .ThenBy(o => o.Id))
            trip.Stops.Add(new TripStop
            {
                SalesOrderId = order.Id,
                CustomerId = order.CustomerId,
                Sequence = ++sequence,
                Status = TripStopStatuses.Pending
            });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            db.DistributionTrips.Add(trip);
            await db.SaveChangesAsync(ct);
            trip.TripNumber = $"TRIP-{trip.Id:D6}";
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (key is not null)
            {
                var replay = await db.DistributionTrips.AsNoTracking()
                    .SingleOrDefaultAsync(t => t.IdempotencyKey == key, ct);
                if (replay is not null)
                    return new TripResult(TripResultStatus.Replayed,
                        await LoadTripAsync(db, replay.Id, ct));
            }
            return Conflict(
                "یکی از سفارش‌های انتخاب‌شده هم‌زمان روی سفر فعال دیگری رفت؛ فهرست سفرها را تازه کنید و دوباره تلاش کنید.");
        }
        db.ChangeTracker.Clear();
        return new TripResult(TripResultStatus.Created,
            await LoadTripAsync(db, trip.Id, ct),
            Warnings: warnings, CapacityOverrideUsed: overrideUsed);
    }

    public static async Task<TripResult> UpdateTripAsync(
        HasebDbContext db, DistributionSettings settings, int tripId,
        UpdateTripRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        if (input.TripDate is null)
            return Bad("تاریخ سفر الزامی است.");
        if ((Trimmed(input.Notes)?.Length ?? 0) > 1000)
            return Bad("یادداشت سفر حداکثر ۱۰۰۰ نویسه می‌تواند باشد.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, TripLockNamespace, tripId, ct);
        db.ChangeTracker.Clear();
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        if (scopeError is not null)
            return scopeError;
        if (trip!.Status != TripStatuses.Planned)
            return Conflict(
                "مشخصات سفر فقط در وضعیت «برنامه‌ریزی‌شده» ویرایش می‌شود؛ "
                + InvalidTransition(trip, "ویرایش مشخصات"), trip);

        var (vehicle, driver, route, warnings, partyError) =
            await ValidateTripPartiesAsync(db, input.VehicleId,
                input.DriverId, input.RouteId, ct);
        if (partyError is not null)
            return partyError;
        var capacity = SummarizeCapacity(vehicle!,
            PlannedItems(trip.Stops
                .Where(s => s.Status != TripStopStatuses.Cancelled)
                .Select(s => s.SalesOrder!))
            .Concat(await VehicleStockItemsAsync(
                db, vehicle!.WarehouseId, ct)));
        warnings.AddRange(capacity.Warnings);
        var capacityError = EnforceCapacity(settings, capacity,
            input.AllowOverCapacity, actor, trip, out var overrideUsed);
        if (capacityError is not null)
            return capacityError;

        trip.TripDate = input.TripDate.Value;
        trip.VehicleId = vehicle.Id;
        trip.DriverId = driver!.Id;
        trip.RouteId = route?.Id;
        trip.Notes = Trimmed(input.Notes);
        if (overrideUsed)
            trip.CapacityOverrideByUserId = actor.UserId;
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new TripResult(TripResultStatus.Ok,
            await LoadTripAsync(db, tripId, ct),
            Warnings: warnings, CapacityOverrideUsed: overrideUsed);
    }

    public static async Task<TripResult> AssignOrdersAsync(
        HasebDbContext db, DistributionSettings settings, int tripId,
        AssignOrdersRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        var orderIds = input.OrderIds ?? Array.Empty<int>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, TripLockNamespace, tripId, ct);
        db.ChangeTracker.Clear();
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        if (scopeError is not null)
            return scopeError;
        if (trip!.Status is not (TripStatuses.Planned
                or TripStatuses.Loading))
            return Conflict(InvalidTransition(trip, "انتساب سفارش"), trip);
        if (trip.Stops.Any(s => orderIds.Contains(s.SalesOrderId)
                && s.Status != TripStopStatuses.Cancelled))
            return Conflict(
                "یکی از سفارش‌های انتخاب‌شده هم‌اکنون روی همین سفر است.",
                trip);
        var orderError = await ValidateAssignableOrdersAsync(
            db, orderIds, tripId, ct);
        if (orderError is not null)
            return orderError;
        var orders = await LoadOrdersWithLinesAsync(db, orderIds, ct);
        var capacity = SummarizeCapacity(trip.Vehicle!,
            PlannedItems(trip.Stops
                    .Where(s => s.Status != TripStopStatuses.Cancelled)
                    .Select(s => s.SalesOrder!).Concat(orders))
                .Concat(await VehicleStockItemsAsync(
                    db, trip.Vehicle!.WarehouseId, ct)));
        var capacityError = EnforceCapacity(settings, capacity,
            input.AllowOverCapacity, actor, trip, out var overrideUsed);
        if (capacityError is not null)
            return capacityError;

        var sequence = trip.Stops
            .Where(s => s.Status != TripStopStatuses.Cancelled)
            .Select(s => s.Sequence).DefaultIfEmpty(0).Max();
        foreach (var order in orders
                     .OrderBy(o => o.Customer?.RouteSequence ?? int.MaxValue)
                     .ThenBy(o => o.Id))
            db.TripStops.Add(new TripStop
            {
                DistributionTripId = trip.Id,
                SalesOrderId = order.Id,
                CustomerId = order.CustomerId,
                Sequence = ++sequence,
                Status = TripStopStatuses.Pending
            });
        if (overrideUsed)
            trip.CapacityOverrideByUserId = actor.UserId;
        trip.UpdatedAt = DateTime.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return Conflict(
                "یکی از سفارش‌های انتخاب‌شده هم‌زمان روی سفر فعال دیگری رفت؛ فهرست را تازه کنید و دوباره تلاش کنید.");
        }
        db.ChangeTracker.Clear();
        return new TripResult(TripResultStatus.Ok,
            await LoadTripAsync(db, tripId, ct),
            Warnings: capacity.Warnings,
            CapacityOverrideUsed: overrideUsed);
    }

    public static async Task<TripResult> RemoveStopAsync(
        HasebDbContext db, int tripId, int stopId, TripActor actor,
        CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, TripLockNamespace, tripId, ct);
        db.ChangeTracker.Clear();
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        if (scopeError is not null)
            return scopeError;
        var stop = trip!.Stops.SingleOrDefault(s => s.Id == stopId);
        if (stop is null)
            return NotFound("توقف پیدا نشد.");
        if (trip.Status is not (TripStatuses.Planned
                or TripStatuses.Loading)
            || stop.Status != TripStopStatuses.Pending)
            return Conflict(
                "فقط توقف بارگیری‌نشده‌ی سفر برنامه‌ریزی‌شده یا در حال بارگیری حذف می‌شود؛ توقف بارگیری‌شده با سند تعیین‌تکلیف می‌شود.",
                trip);
        db.TripStops.Remove(stop);
        var sequence = 0;
        foreach (var remaining in trip.Stops
                     .Where(s => s.Id != stopId
                         && s.Status != TripStopStatuses.Cancelled)
                     .OrderBy(s => s.Sequence).ThenBy(s => s.Id))
            remaining.Sequence = ++sequence;
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new TripResult(TripResultStatus.Ok,
            await LoadTripAsync(db, tripId, ct));
    }

    public static async Task<TripResult> ReorderStopsAsync(
        HasebDbContext db, int tripId, IReadOnlyList<int> stopIds,
        TripActor actor, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, TripLockNamespace, tripId, ct);
        db.ChangeTracker.Clear();
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        if (scopeError is not null)
            return scopeError;
        if (trip!.Status is not (TripStatuses.Planned
                or TripStatuses.Loading or TripStatuses.Loaded))
            return Conflict(InvalidTransition(trip, "تغییر ترتیب توقف‌ها"),
                trip);
        var active = trip.Stops
            .Where(s => s.Status != TripStopStatuses.Cancelled).ToList();
        if (stopIds.Count != active.Count
            || stopIds.GroupBy(id => id).Any(g => g.Count() > 1)
            || active.Any(s => !stopIds.Contains(s.Id)))
            return Bad(
                "ترتیب تازه باید دقیقاً همه‌ی توقف‌های سفر را یک بار داشته باشد.");
        for (var i = 0; i < stopIds.Count; i++)
        {
            var stop = active.Single(s => s.Id == stopIds[i]);
            stop.Sequence = i + 1;
            stop.UpdatedAt = DateTime.UtcNow;
        }
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new TripResult(TripResultStatus.Ok,
            await LoadTripAsync(db, tripId, ct));
    }

    // گذار وضعیت سفر با قواعد صریح؛ راننده فقط حرکت، شروع تحویل و
    // تکمیل سفر خودش را می‌زند و بقیه با مدیر توزیع است.
    public static async Task<TripResult> TransitionAsync(
        HasebDbContext db, int tripId, TripTransitionRequest input,
        TripActor actor, CancellationToken ct = default)
    {
        var target = Trimmed(input.TargetStatus);
        if (!TripStatuses.IsValid(target))
            return Bad("وضعیت مقصد سفر معتبر نیست.");
        if (target == TripStatuses.Cancelled
            && Trimmed(input.Reason) is null)
            return Bad("برای لغو سفر دلیل الزامی است.");
        if (target == TripStatuses.Closed)
            return Conflict(
                "بستن سفر گذار دستی نیست؛ از چک‌لیست بستن و تسویه‌ی سفر انجام می‌شود تا موجودی خودرو و وصول راننده با سند تعیین‌تکلیف شود.");
        if (!actor.ScopeAll && target is not (TripStatuses.Departed
                or TripStatuses.InProgress or TripStatuses.Completed))
            return Forbidden(
                "این تغییر وضعیت سفر با مدیر توزیع است؛ راننده فقط حرکت، شروع تحویل و تکمیل سفر خودش را ثبت می‌کند.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, TripLockNamespace, tripId, ct);
        db.ChangeTracker.Clear();
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        if (scopeError is not null)
            return scopeError;
        var warnings = new List<string>();
        if (!TripStatuses.AllowedTransitions(trip!.Status)
                .Contains(target))
            return Conflict(
                InvalidTransition(trip,
                    $"گذار به «{TripStatuses.Label(target!)}»"), trip);

        switch (target)
        {
            case TripStatuses.Loaded:
            {
                var active = trip.Stops.Where(s =>
                    s.Status != TripStopStatuses.Cancelled).ToList();
                if (active.Count == 0)
                    return Conflict(
                        "سفر بدون توقف بارگیری‌شده نمی‌شود؛ اول سفارش منتسب و بارگیری کنید.",
                        trip);
                var pending = active.Where(s =>
                    s.Status == TripStopStatuses.Pending).ToList();
                if (pending.Count > 0)
                    return Conflict(
                        "توقف‌های بارگیری‌نشده هنوز هست: "
                        + string.Join("، ", pending.Select(s =>
                            $"{s.SalesOrder!.OrderNumber} ({s.Customer?.Name})"))
                        + "؛ آن‌ها را بارگیری یا از سفر حذف کنید.", trip);
                break;
            }
            case TripStatuses.Departed:
                trip.DepartedAt = DateTime.UtcNow;
                break;
            case TripStatuses.Completed:
            {
                var open = trip.Stops.Where(s =>
                    !TripStopStatuses.IsTerminal(s.Status)).ToList();
                if (open.Count > 0)
                    return Conflict(
                        "سفر با توقف تعیین‌تکلیف‌نشده تکمیل نمی‌شود: "
                        + string.Join("، ", open.Select(s =>
                            $"{s.SalesOrder!.OrderNumber} ({TripStopStatuses.Label(s.Status)})"))
                        + "؛ اول تحویل یا تحویل ناموفق هر توقف را ثبت کنید.",
                        trip);
                trip.CompletedAt = DateTime.UtcNow;
                // مانده‌ی خودرو و وصول تحویل‌نشده سفر را باز نگه
                // نمی‌دارد ولی برای بستن فاز C هشدار داده می‌شود.
                var leftover = await VehicleStockItemsAsync(
                    db, trip.Vehicle!.WarehouseId, ct);
                if (leftover.Count > 0)
                    warnings.Add(
                        "روی خودرو هنوز کالا مانده است ("
                        + string.Join("، ", leftover.Select(i =>
                            $"{i.Item1.Name}: {Fmt(i.Item2)} {i.Item1.Unit}"))
                        + ")؛ برگشت به انبار و مغایرت‌گیری در بستن سفر انجام می‌شود.");
                var pendingCollections = await db.DriverCollections
                    .AsNoTracking()
                    .Where(c => c.DistributionTripId == trip.Id
                        && c.Status
                            == DriverCollectionStatuses.PendingHandover)
                    .SumAsync(c => (decimal?)c.Amount, ct) ?? 0;
                if (pendingCollections > 0)
                    warnings.Add(
                        $"وصول تحویل‌نشده‌ی این سفر {Fmt(pendingCollections)} تومان نزد راننده است و باید به خزانه تحویل شود.");
                break;
            }
            case TripStatuses.Cancelled:
            {
                var hasLoading = await db.SalesLoadings.AsNoTracking()
                    .AnyAsync(l => l.DistributionTripId == trip.Id, ct);
                var hasCollection = await db.DriverCollections.AsNoTracking()
                    .AnyAsync(c => c.DistributionTripId == trip.Id, ct);
                if (hasLoading || hasCollection)
                    return Conflict(
                        "سفری که بارگیری یا وصول دارد لغو نمی‌شود؛ کالا و وجه روی خودرو باید با سند تعیین‌تکلیف شود.",
                        trip);
                foreach (var stop in trip.Stops.Where(s =>
                             s.Status != TripStopStatuses.Cancelled))
                {
                    stop.Status = TripStopStatuses.Cancelled;
                    stop.UpdatedAt = DateTime.UtcNow;
                }
                trip.CancelledAt = DateTime.UtcNow;
                trip.CancelReason = Trimmed(input.Reason);
                break;
            }
        }
        trip.Status = target!;
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return new TripResult(TripResultStatus.Ok,
            await LoadTripAsync(db, tripId, ct), Warnings: warnings);
    }

    // ---- بارگیری توقف روی خودروی سفر ----

    private static TripResult MapFulfillment(
        FulfillmentResult result, DistributionTrip? trip)
    {
        var status = result.Status switch
        {
            FulfillmentStatus.Created => TripResultStatus.Created,
            FulfillmentStatus.Replayed => TripResultStatus.Replayed,
            FulfillmentStatus.NotFound => TripResultStatus.NotFound,
            FulfillmentStatus.Forbidden => TripResultStatus.Forbidden,
            FulfillmentStatus.Conflict => TripResultStatus.Conflict,
            _ => TripResultStatus.BadRequest
        };
        return new TripResult(status, trip, Loading: result.Loading,
            Delivery: result.Delivery, Invoice: result.Invoice,
            Return: result.Return, Payment: result.Payment,
            Error: result.Error);
    }

    // همگام‌سازی وضعیت توقف با ردیف‌های سفارش پس از بارگیری/تحویل؛
    // مرجع مقدارها خود سفارش و اسناد بارگیری/تحویل‌اند.
    private static async Task<TripStop?> SyncStopAfterLoadAsync(
        HasebDbContext db, int tripId, int stopId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var trip = await LoadTripAsync(db, tripId, ct);
        var stop = trip?.Stops.SingleOrDefault(s => s.Id == stopId);
        if (trip is null || stop is null)
            return stop;
        var order = stop.SalesOrder!;
        var fullyLoaded = order.Lines.All(l =>
            l.LoadedQuantity + l.RemainingCancelledQuantity
                >= l.BaseQuantity);
        if (stop.Status is TripStopStatuses.Pending
            or TripStopStatuses.PartiallyLoaded
            or TripStopStatuses.Loaded)
            stop.Status = fullyLoaded
                ? TripStopStatuses.Loaded
                : TripStopStatuses.PartiallyLoaded;
        stop.FirstLoadedAt ??= DateTime.UtcNow;
        stop.UpdatedAt = DateTime.UtcNow;
        if (trip.Status == TripStatuses.Planned)
            trip.Status = TripStatuses.Loading;
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return stop;
    }

    public static async Task<TripResult> LoadStopAsync(
        HasebDbContext db, DistributionSettings settings, int tripId,
        int stopId, LoadStopRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        if (scopeError is not null)
            return scopeError;
        var stop = trip!.Stops.SingleOrDefault(s => s.Id == stopId);
        if (stop is null)
            return NotFound("توقف پیدا نشد.");
        if (trip.Status is not (TripStatuses.Planned
                or TripStatuses.Loading))
            return Conflict(InvalidTransition(trip, "بارگیری توقف"), trip);
        var order = stop.SalesOrder!;
        if (order.Status == SalesOrderStatuses.Cancelled)
            return Conflict(
                $"سفارش {order.OrderNumber} لغوشده است و بارگیری نمی‌شود.",
                trip);
        if (order.Status == SalesOrderStatuses.Confirmed)
            return Conflict(
                $"سفارش {order.OrderNumber} تأییدشده ولی رزرو نشده است؛ اول رزرو کنید و بعد بارگیری کنید.",
                trip);
        if (stop.Status == TripStopStatuses.Loaded)
            return Conflict(
                $"توقف سفارش {order.OrderNumber} قبلاً کامل بارگیری شده است.",
                trip);
        if (TripStopStatuses.IsTerminal(stop.Status))
            return Conflict(
                $"توقف سفارش {order.OrderNumber} در وضعیت «{TripStopStatuses.Label(stop.Status)}» است و بارگیری نمی‌شود.",
                trip);

        // کنترل ظرفیت: موجودی فعلی خودرو + مقدار درخواستی این بارگیری.
        var requestedItems = new List<(Product, decimal)>();
        foreach (var line in order.Lines)
        {
            var remaining = line.BaseQuantity - line.LoadedQuantity
                - line.RemainingCancelledQuantity;
            var quantity = input.Lines?
                .SingleOrDefault(l => l.OrderLineId == line.Id)?.Quantity
                ?? (input.Lines is null ? remaining : 0m);
            if (quantity > 0 && line.Product is not null)
                requestedItems.Add((line.Product, quantity));
        }
        var capacity = SummarizeCapacity(trip.Vehicle!,
            (await VehicleStockItemsAsync(db, trip.Vehicle!.WarehouseId, ct))
                .Concat(requestedItems));
        var capacityError = EnforceCapacity(settings, capacity,
            input.AllowOverCapacity, actor, trip, out var overrideUsed);
        if (capacityError is not null)
            return capacityError;

        var result = await FulfillmentService.LoadOrderAsync(db, order.Id,
            new LoadOrderRequest(input.Lines, input.Notes,
                input.IdempotencyKey, trip.Vehicle.WarehouseId,
                trip.Id, stop.Id), ct);
        if (result.Status is not (FulfillmentStatus.Created
                or FulfillmentStatus.Replayed))
            return MapFulfillment(result, await LoadTripAsync(db, tripId, ct));

        var syncedStop = await SyncStopAfterLoadAsync(db, tripId, stopId, ct);
        if (overrideUsed)
        {
            var freshTrip = await db.DistributionTrips
                .SingleAsync(t => t.Id == tripId, ct);
            freshTrip.CapacityOverrideByUserId = actor.UserId;
            await db.SaveChangesAsync(ct);
        }
        db.ChangeTracker.Clear();
        return new TripResult(
            result.Status == FulfillmentStatus.Created
                ? TripResultStatus.Created : TripResultStatus.Replayed,
            await LoadTripAsync(db, tripId, ct), syncedStop,
            Loading: result.Loading, Warnings: capacity.Warnings,
            CapacityOverrideUsed: overrideUsed);
    }

    // ---- تحویل، ناموفق و مرجوعی توقف ----

    private static async Task<(DistributionTrip? Trip, TripStop? Stop,
        TripResult? Error)> LoadStopForDeliveryAsync(
        HasebDbContext db, int tripId, int stopId, TripActor actor,
        string action, CancellationToken ct)
    {
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        if (scopeError is not null)
            return (null, null, scopeError);
        var stop = trip!.Stops.SingleOrDefault(s => s.Id == stopId);
        if (stop is null)
            return (null, null, NotFound("توقف پیدا نشد."));
        if (trip.Status is not (TripStatuses.Departed
                or TripStatuses.InProgress))
            return (null, null, Conflict(
                InvalidTransition(trip, action)
                + (trip.Status is TripStatuses.Planned
                        or TripStatuses.Loading or TripStatuses.Loaded
                    ? " اول بارگیری کامل و حرکت سفر ثبت شود." : ""), trip));
        return (trip, stop, null);
    }

    private static async Task<TripStop?> SyncStopAfterDeliveryAsync(
        HasebDbContext db, int tripId, int stopId, string? receiverName,
        string? notes, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var trip = await LoadTripAsync(db, tripId, ct);
        var stop = trip?.Stops.SingleOrDefault(s => s.Id == stopId);
        if (trip is null || stop is null)
            return stop;
        var order = stop.SalesOrder!;
        var fullyDelivered = order.Lines.All(l =>
            l.DeliveredQuantity + l.RemainingCancelledQuantity
                >= l.BaseQuantity);
        stop.Status = fullyDelivered
            ? TripStopStatuses.Delivered
            : TripStopStatuses.PartiallyDelivered;
        stop.ReceiverName = Trimmed(receiverName) ?? stop.ReceiverName;
        if (Trimmed(notes) is not null)
            stop.DeliveryNotes = Trimmed(notes);
        stop.DeliveredAt = DateTime.UtcNow;
        stop.UpdatedAt = DateTime.UtcNow;
        if (trip.Status == TripStatuses.Departed)
            trip.Status = TripStatuses.InProgress;
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return stop;
    }

    public static async Task<TripResult> DeliverStopAsync(
        HasebDbContext db, int tripId, int stopId,
        DeliverStopRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        if (Trimmed(input.ReceiverName) is null)
            return Bad(
                "نام گیرنده‌ی کالا در توقف الزامی است تا رسید تحویل مشتری مشخص باشد.");
        var (trip, stop, error) = await LoadStopForDeliveryAsync(
            db, tripId, stopId, actor, "تحویل توقف", ct);
        if (error is not null)
            return error;
        if (stop!.Status is TripStopStatuses.Delivered
            or TripStopStatuses.Failed or TripStopStatuses.Cancelled)
            return Conflict(
                $"توقف سفارش {stop.SalesOrder!.OrderNumber} در وضعیت «{TripStopStatuses.Label(stop.Status)}» است و تحویل دوباره روی آن ممکن نیست.",
                trip);
        var result = await FulfillmentService.DeliverOrderAsync(db,
            stop.SalesOrderId,
            new DeliverOrderRequest(input.Lines, input.ReceiverName,
                input.Notes, input.IdempotencyKey, trip!.Id, stop.Id), ct);
        if (result.Status is not (FulfillmentStatus.Created
                or FulfillmentStatus.Replayed))
            return MapFulfillment(result, await LoadTripAsync(db, tripId, ct));
        var syncedStop = await SyncStopAfterDeliveryAsync(
            db, tripId, stopId, input.ReceiverName, input.Notes, ct);
        db.ChangeTracker.Clear();
        return new TripResult(
            result.Status == FulfillmentStatus.Created
                ? TripResultStatus.Created : TripResultStatus.Replayed,
            await LoadTripAsync(db, tripId, ct), syncedStop,
            Delivery: result.Delivery, Invoice: result.Invoice);
    }

    public static async Task<TripResult> FailStopAsync(
        HasebDbContext db, int tripId, int stopId,
        FailStopRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        var reason = Trimmed(input.Reason);
        if (reason is null)
            return Bad("دلیل تحویل ناموفق الزامی است.");
        if (reason.Length > 500)
            return Bad("دلیل تحویل ناموفق حداکثر ۵۰۰ نویسه می‌تواند باشد.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, TripLockNamespace, tripId, ct);
        db.ChangeTracker.Clear();
        var (trip, stop, error) = await LoadStopForDeliveryAsync(
            db, tripId, stopId, actor, "ثبت تحویل ناموفق", ct);
        if (error is not null)
            return error;
        if (TripStopStatuses.IsTerminal(stop!.Status))
            return Conflict(
                $"توقف سفارش {stop.SalesOrder!.OrderNumber} در وضعیت «{TripStopStatuses.Label(stop.Status)}» است و ناموفق نمی‌شود.",
                trip);
        // کالا روی خودرو می‌ماند؛ برگشت به انبار و تعیین‌تکلیف سفارش
        // با سند جدا انجام می‌شود، نه با حذف یا ویرایش مانده.
        stop.Status = TripStopStatuses.Failed;
        stop.FailureReason = reason;
        stop.FailedAt = DateTime.UtcNow;
        stop.UpdatedAt = DateTime.UtcNow;
        if (trip!.Status == TripStatuses.Departed)
            trip.Status = TripStatuses.InProgress;
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        var fresh = await LoadTripAsync(db, tripId, ct);
        return new TripResult(TripResultStatus.Ok, fresh,
            fresh?.Stops.SingleOrDefault(s => s.Id == stopId));
    }

    // مرجوعی مشتری در توقف: کالا روی خودرو می‌نشیند (OnVehicle) و با
    // برگشت خودرو سند دریافت قرنطینه می‌شود؛ بستانکاری فقط پس از آن
    // و تأیید بررسی صادر می‌شود (جریان موجود مرجوعی).
    public static async Task<TripResult> ReturnAtStopAsync(
        HasebDbContext db, int tripId, int stopId,
        ReturnStopRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        var (trip, stop, error) = await LoadStopForDeliveryAsync(
            db, tripId, stopId, actor, "ثبت مرجوعی توقف", ct);
        if (error is not null)
            return error;
        var result = await FulfillmentService.CreateReturnAsync(db,
            stop!.SalesOrderId,
            new CreateReturnRequest(input.Lines, null, input.Reason,
                input.Notes, input.IdempotencyKey, trip!.Id, stop.Id,
                trip.Vehicle!.WarehouseId), ct, null);
        if (result.Status is not (FulfillmentStatus.Created
                or FulfillmentStatus.Replayed))
            return MapFulfillment(result, await LoadTripAsync(db, tripId, ct));
        db.ChangeTracker.Clear();
        var fresh = await LoadTripAsync(db, tripId, ct);
        return new TripResult(
            result.Status == FulfillmentStatus.Created
                ? TripResultStatus.Created : TripResultStatus.Replayed,
            fresh, fresh?.Stops.SingleOrDefault(s => s.Id == stopId),
            Return: result.Return);
    }

    // دریافت مرجوعی روی خودرو در انبار: انتقال سنددار از انبار خودرو
    // به قرنطینه و تبدیل وضعیت به Received تا بررسی ممکن شود.
    public static async Task<TripResult> ReceiveVehicleReturnAsync(
        HasebDbContext db, int returnId, TripActor actor,
        CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ReturnLockNamespace, returnId, ct);
        db.ChangeTracker.Clear();
        var salesReturn = await db.SalesReturns
            .Include(r => r.Lines).ThenInclude(l => l.Product)
            .Include(r => r.QuarantineWarehouse)
            .Include(r => r.VehicleWarehouse)
            .SingleOrDefaultAsync(r => r.Id == returnId, ct);
        if (salesReturn is null)
            return NotFound("مرجوعی پیدا نشد.");
        if (salesReturn.Status != SalesReturnStatuses.OnVehicle
            || salesReturn.VehicleWarehouseId is null)
            return Conflict(
                $"مرجوعی {salesReturn.ReturnNumber} در وضعیت «{SalesReturnStatuses.Label(salesReturn.Status)}» است و دریافت از خودرو روی آن ممکن نیست.");
        var vehicleWarehouse = salesReturn.VehicleWarehouse!;
        var quarantine = salesReturn.QuarantineWarehouse!;
        if (!quarantine.IsActive)
            return Bad("انبار قرنطینه‌ی مقصد فعال نیست.");
        await InventoryService.LockWarehouseProductsAsync(db,
            salesReturn.Lines.Select(l => l.ProductId).Distinct()
                .SelectMany(pid => new[]
                {
                    (vehicleWarehouse.Id, pid), (quarantine.Id, pid)
                }), ct);
        db.ChangeTracker.Clear();
        salesReturn = await db.SalesReturns
            .Include(r => r.Lines).ThenInclude(l => l.Product)
            .Include(r => r.Lines).ThenInclude(l => l.StockBatch)
            .SingleAsync(r => r.Id == returnId, ct);
        vehicleWarehouse = await db.Warehouses
            .SingleAsync(w => w.Id == vehicleWarehouse.Id, ct);
        quarantine = await db.Warehouses
            .SingleAsync(w => w.Id == quarantine.Id, ct);
        var movements = new List<StockMovement>();
        foreach (var line in salesReturn.Lines)
        {
            var vehicleBalance = await db.InventoryBalances
                .SingleOrDefaultAsync(b =>
                    b.WarehouseId == vehicleWarehouse.Id
                    && b.ProductId == line.ProductId
                    && b.StockBatchId == line.StockBatchId, ct);
            if (vehicleBalance is null
                || vehicleBalance.Quantity < line.Quantity)
                return Conflict(
                    $"موجودی مرجوعی «{line.Product?.Name}» روی خودرو کافی نیست؛ اختلاف موجودی خودرو باید با سند مغایرت تعیین‌تکلیف شود.");
            vehicleBalance.Quantity -= line.Quantity;
            vehicleBalance.UpdatedAt = DateTime.UtcNow;
            var outMovement = InventoryService.NewMovement(line.Product!,
                vehicleWarehouse, line.StockBatch!, "out",
                MovementTypes.TransferOut, line.Quantity,
                vehicleBalance.Quantity,
                $"برگشت مرجوعی {salesReturn.ReturnNumber} از خودرو به انبار",
                line.Quantity, line.Product!.Unit, null);
            outMovement.ReferenceType = "SalesReturn";
            outMovement.ReferenceId = salesReturn.Id;
            movements.Add(outMovement);

            var quarantineBalance = await InventoryService.EnsureBalanceAsync(
                db, quarantine.Id, line.ProductId, line.StockBatchId, ct);
            quarantineBalance.Quantity += line.Quantity;
            quarantineBalance.UpdatedAt = DateTime.UtcNow;
            var inMovement = InventoryService.NewMovement(line.Product!,
                quarantine, line.StockBatch!, "in",
                MovementTypes.ReturnToQuarantine, line.Quantity,
                quarantineBalance.Quantity,
                $"دریافت مرجوعی {salesReturn.ReturnNumber} در قرنطینه پس از برگشت خودرو",
                line.Quantity, line.Product.Unit, null);
            inMovement.ReferenceType = "SalesReturn";
            inMovement.ReferenceId = salesReturn.Id;
            movements.Add(inMovement);
        }
        salesReturn.Status = SalesReturnStatuses.Received;
        db.StockMovements.AddRange(movements);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        var loaded = await FulfillmentService.LoadReturnAsync(db, returnId, ct);
        return new TripResult(TripResultStatus.Ok,
            loaded?.DistributionTripId is null
                ? null
                : await LoadTripAsync(db, loaded.DistributionTripId.Value, ct),
            Return: loaded);
    }

    // ---- وصول راننده و مانده‌ی او ----

    public static async Task<TripResult> CollectAtStopAsync(
        HasebDbContext db, int tripId, int stopId,
        CollectAtStopRequest input, TripActor actor,
        CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (input.Amount <= 0)
            return Bad("مبلغ وصول باید مثبت باشد.");
        var method = Trimmed(input.Method) ?? PaymentMethods.Cash;
        if (method is not (PaymentMethods.Cash or PaymentMethods.Card
                or PaymentMethods.Cheque))
            return Bad(
                "وصول راننده فقط نقد، کارت یا چک است؛ حواله مستقیم به حساب شرکت دریافت مالی است.");
        if (key is not null)
        {
            var replay = await LoadCollectionByKeyAsync(db, key, ct);
            if (replay is not null)
            {
                if (replay.DistributionTripId != tripId
                    || replay.TripStopId != stopId)
                    return Bad(
                        "این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                db.ChangeTracker.Clear();
                var replayTrip = await LoadTripAsync(db, tripId, ct);
                return new TripResult(TripResultStatus.Replayed, replayTrip,
                    replayTrip?.Stops.SingleOrDefault(s => s.Id == stopId),
                    Collection: replay,
                    Payment: await FulfillmentService.LoadPaymentAsync(
                        db, replay.CustomerPaymentId, ct));
            }
        }

        var (trip, stop, error) = await LoadStopForDeliveryAsync(
            db, tripId, stopId, actor, "ثبت وصول توقف", ct);
        if (error is not null)
            return error;

        // تخصیص پیش‌فرض: فاکتورهای پرداخت‌نشده‌ی همین سفارش از
        // قدیمی‌ترین، تا مبلغ وصول؛ باقی‌مانده پیش‌دریافت مشتری است.
        var allocations = input.Allocations;
        if (allocations is null || allocations.Count == 0)
        {
            var invoices = await db.SalesInvoices.AsNoTracking()
                .Where(i => i.SalesOrderId == stop!.SalesOrderId)
                .OrderBy(i => i.IssuedAt).ThenBy(i => i.Id)
                .ToListAsync(ct);
            var paid = await FulfillmentService.InvoicePaidAmountsAsync(
                db, invoices.Select(i => i.Id).ToList(), ct);
            var left = input.Amount;
            var auto = new List<PaymentAllocationRequest>();
            foreach (var invoice in invoices)
            {
                if (left <= 0)
                    break;
                var remaining = invoice.GrandTotal - paid[invoice.Id];
                if (remaining <= 0)
                    continue;
                var take = Math.Min(left, remaining);
                auto.Add(new PaymentAllocationRequest(invoice.Id, take));
                left -= take;
            }
            allocations = auto;
        }

        var paymentResult = await FulfillmentService.CreatePaymentAsync(db,
            new CreatePaymentRequest(stop!.CustomerId, input.Amount, method,
                null, input.Reference,
                Trimmed(input.Notes)
                    ?? $"وصول راننده در سفر {trip!.TripNumber}",
                allocations,
                key is null ? null : $"collect-{key}",
                null, input.Cheque,
                PendingTreasuryHandover: true,
                DistributionTripId: trip!.Id, DriverId: trip.DriverId),
            ct, null);
        if (paymentResult.Status is not (FulfillmentStatus.Created
                or FulfillmentStatus.Replayed)
            || paymentResult.Payment is null)
            return MapFulfillment(paymentResult,
                await LoadTripAsync(db, tripId, ct));

        // سند وصول پس از سند دریافت ساخته می‌شود؛ اگر اجرای قبلی بین
        // این دو قطع شده باشد، تکرار با همان کلید سند وصول را از روی
        // دریافت موجود کامل می‌کند و پول دوباره ثبت نمی‌شود.
        var payment = paymentResult.Payment;
        DriverCollection? collection = null;
        if (key is not null)
            collection = await LoadCollectionByKeyAsync(db, key, ct);
        collection ??= await db.DriverCollections
            .Include(c => c.Driver).Include(c => c.Customer)
            .Include(c => c.DistributionTrip)
            .SingleOrDefaultAsync(c => c.CustomerPaymentId == payment.Id, ct);
        var created = false;
        if (collection is null)
        {
            collection = new DriverCollection
            {
                DistributionTripId = trip.Id,
                TripStopId = stop.Id,
                DriverId = trip.DriverId,
                CustomerId = stop.CustomerId,
                CustomerPaymentId = payment.Id,
                Amount = payment.Amount,
                Method = payment.Method,
                Status = DriverCollectionStatuses.PendingHandover,
                CollectedAt = payment.PaymentDate,
                Notes = Trimmed(input.Notes),
                CreatedByUserId = actor.UserId,
                IdempotencyKey = key
            };
            db.DriverCollections.Add(collection);
            try
            {
                await db.SaveChangesAsync(ct);
                collection.CollectionNumber = $"COL-{collection.Id:D6}";
                await db.SaveChangesAsync(ct);
                created = true;
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                collection = key is not null
                    ? await LoadCollectionByKeyAsync(db, key, ct)
                    : await db.DriverCollections
                        .Include(c => c.Driver).Include(c => c.Customer)
                        .Include(c => c.DistributionTrip)
                        .SingleOrDefaultAsync(
                            c => c.CustomerPaymentId == payment.Id, ct);
                if (collection is null)
                    throw;
            }
        }
        db.ChangeTracker.Clear();
        var fresh = await LoadTripAsync(db, tripId, ct);
        return new TripResult(
            created && paymentResult.Status == FulfillmentStatus.Created
                ? TripResultStatus.Created : TripResultStatus.Replayed,
            fresh, fresh?.Stops.SingleOrDefault(s => s.Id == stopId),
            Collection: await LoadCollectionAsync(db, collection.Id, ct),
            Payment: await FulfillmentService.LoadPaymentAsync(
                db, payment.Id, ct));
    }

    public static async Task<DriverCollection?> LoadCollectionAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.DriverCollections.AsNoTracking()
            .Include(c => c.Driver).Include(c => c.Customer)
            .Include(c => c.DistributionTrip)
            .Include(c => c.CustomerPayment)
            .SingleOrDefaultAsync(c => c.Id == id, ct);

    private static async Task<DriverCollection?> LoadCollectionByKeyAsync(
        HasebDbContext db, string key, CancellationToken ct) =>
        await db.DriverCollections.AsNoTracking()
            .Include(c => c.Driver).Include(c => c.Customer)
            .Include(c => c.DistributionTrip)
            .Include(c => c.CustomerPayment)
            .SingleOrDefaultAsync(c => c.IdempotencyKey == key, ct);

    // مانده‌ی وصول راننده: وصول‌های در انتظار تحویل به خزانه که سند
    // دریافتشان برگشت نخورده است، به تفکیک روش پرداخت.
    public static async Task<List<DriverBalanceInfo>> DriverBalancesAsync(
        HasebDbContext db, int? driverId = null,
        CancellationToken ct = default)
    {
        var query = db.DriverCollections.AsNoTracking()
            .Include(c => c.Driver).Include(c => c.CustomerPayment)
            .Where(c => c.Status
                    == DriverCollectionStatuses.PendingHandover
                && !c.CustomerPayment!.IsReversed);
        if (driverId is not null)
            query = query.Where(c => c.DriverId == driverId);
        var pending = await query.ToListAsync(ct);
        var drivers = driverId is not null
            ? await db.Drivers.AsNoTracking()
                .Where(d => d.Id == driverId).ToListAsync(ct)
            : pending.Select(c => c.Driver!).DistinctBy(d => d.Id).ToList();
        return drivers.Select(driver =>
        {
            var own = pending.Where(c => c.DriverId == driver.Id).ToList();
            decimal Sum(string method) => own
                .Where(c => c.Method == method).Sum(c => c.Amount);
            return new DriverBalanceInfo(driver.Id, driver.FullName,
                Sum(PaymentMethods.Cash), Sum(PaymentMethods.Card),
                Sum(PaymentMethods.Cheque), own.Sum(c => c.Amount),
                own.Count,
                own.Count == 0 ? null : own.Min(c => c.CollectedAt));
        }).OrderByDescending(b => b.TotalPending).ToList();
    }

    public static async Task<List<DriverCollection>> DriverCollectionsAsync(
        HasebDbContext db, int driverId, CancellationToken ct = default) =>
        await db.DriverCollections.AsNoTracking()
            .Include(c => c.Driver).Include(c => c.Customer)
            .Include(c => c.DistributionTrip)
            .Include(c => c.CustomerPayment)
            .Where(c => c.DriverId == driverId)
            .OrderByDescending(c => c.CollectedAt).ThenByDescending(c => c.Id)
            .Take(200).ToListAsync(ct);

    // ---- فهرست‌ها ----

    public static async Task<List<DistributionTrip>> ListTripsAsync(
        HasebDbContext db, TripActor actor, string? status = null,
        DateOnly? date = null, int? driverId = null, int? vehicleId = null,
        CancellationToken ct = default)
    {
        var query = db.DistributionTrips.AsNoTracking()
            .Include(t => t.Vehicle).Include(t => t.Driver)
            .Include(t => t.Route)
            .Include(t => t.Stops).ThenInclude(s => s.Customer)
            .Include(t => t.Stops).ThenInclude(s => s.SalesOrder!)
                .ThenInclude(o => o.Lines).ThenInclude(l => l.Product)
            .AsQueryable();
        if (!actor.ScopeAll)
        {
            var driver = await DriverOfUserAsync(db, actor.UserId, ct);
            if (driver is null)
                return new List<DistributionTrip>();
            query = query.Where(t => t.DriverId == driver.Id);
        }
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(t => t.Status == status.Trim());
        if (date is not null)
            query = query.Where(t => t.TripDate == date);
        if (driverId is not null)
            query = query.Where(t => t.DriverId == driverId);
        if (vehicleId is not null)
            query = query.Where(t => t.VehicleId == vehicleId);
        return await query
            .OrderByDescending(t => t.TripDate).ThenByDescending(t => t.Id)
            .Take(200).ToListAsync(ct);
    }

    public static async Task<TripResult> GetTripAsync(
        HasebDbContext db, int tripId, TripActor actor,
        CancellationToken ct = default)
    {
        var (trip, _, scopeError) = await LoadScopedTripAsync(
            db, tripId, actor, ct);
        return scopeError ?? new TripResult(TripResultStatus.Ok, trip);
    }

    // سفارش‌های آماده‌ی انتساب: تأییدشده/رزروشده و بدون توقف فعال.
    public static async Task<List<AssignableOrderInfo>>
        AssignableOrdersAsync(
            HasebDbContext db, int? routeId = null,
            CancellationToken ct = default)
    {
        var activeOrderIds = db.TripStops
            .Where(s => s.Status == TripStopStatuses.Pending
                || s.Status == TripStopStatuses.PartiallyLoaded
                || s.Status == TripStopStatuses.Loaded)
            .Select(s => s.SalesOrderId);
        var query = db.SalesOrders.AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.Lines).ThenInclude(l => l.Product)
            .Where(o => (o.Status == SalesOrderStatuses.Confirmed
                    || o.Status == SalesOrderStatuses.Reserved)
                && !activeOrderIds.Contains(o.Id));
        if (routeId is not null)
            query = query.Where(o => o.Customer!.RouteId == routeId);
        var orders = await query
            .OrderBy(o => o.Customer!.RouteSequence ?? int.MaxValue)
            .ThenBy(o => o.Id).Take(500).ToListAsync(ct);
        return orders.Select(order =>
        {
            decimal weight = 0, volume = 0;
            var knownWeight = false;
            var knownVolume = false;
            var unknownWeight = 0;
            var unknownVolume = 0;
            var cold = false;
            foreach (var (product, quantity) in PlannedItems(new[] { order }))
            {
                if (product.WeightKgPerUnit is not null)
                {
                    weight += product.WeightKgPerUnit.Value * quantity;
                    knownWeight = true;
                }
                else
                    unknownWeight++;
                if (product.VolumeM3PerUnit is not null)
                {
                    volume += product.VolumeM3PerUnit.Value * quantity;
                    knownVolume = true;
                }
                else
                    unknownVolume++;
                if (product.RequiresRefrigeration)
                    cold = true;
            }
            return new AssignableOrderInfo(order,
                knownWeight ? weight : null, knownVolume ? volume : null,
                unknownWeight, unknownVolume, cold);
        }).ToList();
    }

    // مرجوعی‌های روی خودرو در انتظار دریافت انبار.
    public static async Task<List<SalesReturn>> VehicleReturnsAsync(
        HasebDbContext db, CancellationToken ct = default) =>
        await db.SalesReturns.AsNoTracking()
            .Include(r => r.Customer).Include(r => r.SalesOrder)
            .Include(r => r.DistributionTrip)
            .Include(r => r.VehicleWarehouse)
            .Include(r => r.Lines).ThenInclude(l => l.Product)
            .Where(r => r.Status == SalesReturnStatuses.OnVehicle)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Take(200).ToListAsync(ct);

    // موجودی مانده‌ی انبار خودرو برای نمایش در جزئیات سفر (فاز C
    // مغایرت‌گیری را روی همین می‌سازد).
    public static async Task<List<(Product Product, decimal Quantity)>>
        VehicleStockAsync(
            HasebDbContext db, int warehouseId,
            CancellationToken ct = default) =>
        await VehicleStockItemsAsync(db, warehouseId, ct);

    // وصول‌های یک سفر برای نمایش جزئیات.
    public static async Task<List<DriverCollection>> TripCollectionsAsync(
        HasebDbContext db, int tripId, CancellationToken ct = default) =>
        await db.DriverCollections.AsNoTracking()
            .Include(c => c.Driver).Include(c => c.Customer)
            .Include(c => c.DistributionTrip)
            .Include(c => c.CustomerPayment)
            .Where(c => c.DistributionTripId == tripId)
            .OrderBy(c => c.CollectedAt).ThenBy(c => c.Id)
            .ToListAsync(ct);
}
