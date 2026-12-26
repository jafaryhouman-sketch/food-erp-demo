using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

public enum ReservationStatus
{
    Created,
    Replayed,
    Ok,
    NotFound,
    BadRequest,
    Conflict
}

public record ReservationResult(
    ReservationStatus Status,
    StockReservation? Reservation = null,
    string? Error = null,
    decimal? Available = null,
    int? ProductId = null,
    IReadOnlyList<StockMovement>? Movements = null);

public record ReservationItemRequest(int ProductId, decimal Quantity, string? Unit);

public record CreateReservationRequest(
    int? WarehouseId,
    string? ReferenceType,
    long? ReferenceId,
    IReadOnlyList<ReservationItemRequest> Items,
    string? IdempotencyKey,
    double LifetimeHours = 48);

public record ReservationActionRequest(
    int? ProductId,
    decimal? Quantity,
    string? Unit,
    string? IdempotencyKey);

/// <summary>
/// رزرو موجودی (فاز ۳ سند طراحی): تخصیص FEFO، آزادسازی کامل و جزئی، مصرف
/// هنگام خروج فروش و آزادسازی خودکار رزرو منقضی. رزرو گردش موجودی نیست و
/// اثرش فقط روی ReservedQuantity مانده است؛ مصرف، گردش SalesIssue می‌سازد.
/// موجودی قابل فروش = فیزیکی − رزروشده، روی بچ‌های منقضی‌نشده‌ی انبار اصلی.
/// </summary>
public static class ReservationService
{
    public static async Task<ReservationResult> CreateAsync(
        HasebDbContext db, CreateReservationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Items is null || request.Items.Count == 0)
            return Bad("رزرو دست‌کم یک قلم کالا می‌خواهد.");
        if (request.Items.Any(i => i.ProductId <= 0 || i.Quantity <= 0))
            return Bad("شناسه کالا و مقدار هر قلم رزرو باید معتبر و مثبت باشند.");
        if ((request.ReferenceType?.Trim().Length ?? 0) > 50)
            return Bad("نوع سند مرجع نمی‌تواند بیشتر از ۵۰ نویسه باشد.");
        if (request.LifetimeHours <= 0)
            return Bad("مهلت رزرو باید مثبت باشد.");

        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);

        if (normalizedKey is not null)
        {
            var replay = await FindByKeyAsync(db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var warehouse = await InventoryService.ResolveWarehouseAsync(
                db, request.WarehouseId, cancellationToken);
            if (warehouse is null)
                return new ReservationResult(ReservationStatus.NotFound, Error: "انبار پیدا نشد.");
            if (!warehouse.IsActive)
                return Bad("این انبار غیرفعال است و رزرو روی آن ثبت نمی‌شود.");
            if (warehouse.Type != WarehouseTypes.Main)
                return Bad("موجودی انبار قرنطینه و در راه قابل فروش و رزرو نیست؛ رزرو فقط روی انبار اصلی ثبت می‌شود.");

            // قفل‌ها به ترتیب ثابت شناسه کالا گرفته می‌شوند تا بن‌بست پیش نیاید.
            var productIds = request.Items.Select(i => i.ProductId)
                .Distinct().OrderBy(id => id).ToList();
            foreach (var productId in productIds)
                await InventoryService.LockWarehouseProductAsync(
                    db, warehouse.Id, productId, cancellationToken);

            // رزروهای منقضی همین انبار و کالاها اول آزاد می‌شوند تا موجودی
            // قابل فروش درست محاسبه شود.
            await ExpireOverdueCoreAsync(db, warehouse.Id, productIds, cancellationToken);

            if (normalizedKey is not null)
            {
                var replay = await FindByKeyAsync(db, normalizedKey, cancellationToken);
                if (replay is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            // مقدار هر کالا در واحد پایه؛ قلم‌های تکراری یک کالا جمع می‌شوند.
            var needed = new Dictionary<int, decimal>();
            var products = new Dictionary<int, Product>();
            foreach (var item in request.Items)
            {
                if (!products.TryGetValue(item.ProductId, out var product))
                {
                    product = await db.Products.SingleOrDefaultAsync(
                        p => p.Id == item.ProductId, cancellationToken);
                    if (product is null)
                        return new ReservationResult(ReservationStatus.NotFound,
                            Error: "کالا پیدا نشد.", ProductId: item.ProductId);
                    if (!product.IsActive)
                        return Bad($"کالای «{product.Name}» غیرفعال است و قابل رزرو نیست.");
                    products[item.ProductId] = product;
                }

                var conversion = await InventoryService.ConvertToBaseAsync(
                    db, product, item.Quantity, item.Unit, cancellationToken);
                if (conversion.Error is not null)
                    return Bad(conversion.Error);
                needed[item.ProductId] = needed.GetValueOrDefault(item.ProductId)
                    + conversion.BaseQuantity;
            }

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var reservation = new StockReservation
            {
                WarehouseId = warehouse.Id,
                ReferenceType = string.IsNullOrWhiteSpace(request.ReferenceType)
                    ? null : request.ReferenceType.Trim(),
                ReferenceId = request.ReferenceId,
                Status = ReservationStatuses.Active,
                ExpiresAt = DateTime.UtcNow.AddHours(request.LifetimeHours),
                CreatedAt = DateTime.UtcNow,
                IdempotencyKey = normalizedKey,
                Warehouse = warehouse
            };

            foreach (var productId in productIds)
            {
                var balances = await FefoBalancesAsync(
                    db, warehouse.Id, productId, today, cancellationToken);
                var available = balances.Sum(
                    b => Math.Max(0, b.Quantity - b.ReservedQuantity));
                if (available < needed[productId])
                {
                    // کمبود: رزرو کامل رد می‌شود تا سفارش ناقص بی‌صدا ساخته نشود.
                    return new ReservationResult(ReservationStatus.BadRequest,
                        Error: $"موجودی قابل فروش «{products[productId].Name}» کافی نیست.",
                        Available: available, ProductId: productId);
                }

                var remaining = needed[productId];
                foreach (var balance in balances)
                {
                    if (remaining <= 0)
                        break;
                    var take = Math.Min(remaining,
                        Math.Max(0, balance.Quantity - balance.ReservedQuantity));
                    if (take <= 0)
                        continue;
                    balance.ReservedQuantity += take;
                    balance.UpdatedAt = DateTime.UtcNow;
                    remaining -= take;
                    reservation.Allocations.Add(new ReservationAllocation
                    {
                        ProductId = productId,
                        StockBatchId = balance.StockBatchId,
                        Quantity = take,
                        Product = products[productId],
                        StockBatch = balance.StockBatch
                    });
                }
            }

            db.StockReservations.Add(reservation);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new ReservationResult(ReservationStatus.Created, reservation);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var replay = await FindByKeyAsync(db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
            throw;
        }
    }

    /// <summary>
    /// آزادسازی کامل یا جزئی رزرو؛ مقدار جزئی از خط‌هایی با دیرترین انقضا
    /// آزاد می‌شود تا تخصیص FEFO باقی‌مانده حفظ شود.
    /// </summary>
    public static async Task<ReservationResult> ReleaseAsync(
        HasebDbContext db, int reservationId, ReservationActionRequest request,
        CancellationToken cancellationToken = default) =>
        await ActAsync(db, reservationId, request, consume: false, cancellationToken);

    /// <summary>
    /// مصرف رزرو هنگام بارگیری/خروج فروش: برای هر خط تخصیص گردش SalesIssue
    /// از همان بچ ثبت می‌شود. مصرف جزئی باقی‌مانده را فعال نگه می‌دارد.
    /// </summary>
    public static async Task<ReservationResult> ConsumeAsync(
        HasebDbContext db, int reservationId, ReservationActionRequest request,
        CancellationToken cancellationToken = default) =>
        await ActAsync(db, reservationId, request, consume: true, cancellationToken);

    private static async Task<ReservationResult> ActAsync(
        HasebDbContext db, int reservationId, ReservationActionRequest request,
        bool consume, CancellationToken cancellationToken)
    {
        var operationType = consume ? "Consume" : "Release";
        if (request.Quantity is <= 0)
            return Bad("مقدار عملیات باید مثبت باشد.");

        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var reservation = await LoadReservationAsync(db, reservationId, cancellationToken);
            if (reservation is null)
                return new ReservationResult(ReservationStatus.NotFound,
                    Error: "رزرو پیدا نشد.");

            var productIds = reservation.Allocations.Select(a => a.ProductId)
                .Distinct().OrderBy(id => id).ToList();
            foreach (var productId in productIds)
                await InventoryService.LockWarehouseProductAsync(
                    db, reservation.WarehouseId, productId, cancellationToken);

            // پس از قفل، وضعیت تازه خوانده می‌شود تا عملیات هم‌زمان نتیجه را خراب نکند.
            db.ChangeTracker.Clear();
            reservation = await LoadReservationAsync(db, reservationId, cancellationToken);
            if (reservation is null)
                return new ReservationResult(ReservationStatus.NotFound,
                    Error: "رزرو پیدا نشد.");

            if (normalizedKey is not null)
            {
                var previous = await db.ReservationOperations.AsNoTracking()
                    .SingleOrDefaultAsync(o => o.IdempotencyKey == normalizedKey,
                        cancellationToken);
                if (previous is not null)
                {
                    if (previous.StockReservationId != reservationId
                        || previous.OperationType != operationType)
                        return Bad("این کلید Idempotency قبلاً برای عملیات دیگری استفاده شده است.");
                    var replayMovements = consume
                        ? await ConsumeMovementsAsync(db, normalizedKey, cancellationToken)
                        : null;
                    await transaction.CommitAsync(cancellationToken);
                    return new ReservationResult(ReservationStatus.Replayed,
                        reservation, Movements: replayMovements);
                }
            }

            if (IsOverdue(reservation))
            {
                await ExpireReservationAsync(db, reservation, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new ReservationResult(ReservationStatus.Conflict, reservation,
                    Error: "مهلت این رزرو تمام شده و موجودی آن آزاد شد؛ رزرو تازه ثبت کنید.");
            }

            if (reservation.Status is not (ReservationStatuses.Active
                    or ReservationStatuses.PartiallyConsumed))
                return new ReservationResult(ReservationStatus.Conflict, reservation,
                    Error: $"این رزرو در وضعیت «{StatusLabel(reservation.Status)}» است و عملیات روی آن ممکن نیست.");

            // قلم‌های هدف: همه‌ی کالاها، یا فقط کالای مشخص‌شده در درخواست جزئی.
            var targetProductIds = request.ProductId is null
                ? productIds
                : new List<int> { request.ProductId.Value };
            if (request.Quantity is not null && request.ProductId is null
                && productIds.Count > 1)
                return Bad("برای عملیات جزئی روی رزرو چندکالایی، شناسه کالا را هم مشخص کنید.");

            var movements = new List<StockMovement>();
            var totalActed = 0m;

            foreach (var productId in targetProductIds)
            {
                var lines = reservation.Allocations
                    .Where(a => a.ProductId == productId && Remaining(a) > 0)
                    .ToList();
                if (lines.Count == 0)
                {
                    if (request.ProductId is not null)
                        return Bad("برای این کالا مقدار فعالی در رزرو باقی نمانده است.");
                    continue;
                }

                var product = lines[0].Product
                    ?? await db.Products.SingleAsync(p => p.Id == productId, cancellationToken);

                decimal wanted;
                if (request.Quantity is null)
                {
                    wanted = lines.Sum(Remaining);
                }
                else
                {
                    var conversion = await InventoryService.ConvertToBaseAsync(
                        db, product, request.Quantity.Value, request.Unit, cancellationToken);
                    if (conversion.Error is not null)
                        return Bad(conversion.Error);
                    wanted = conversion.BaseQuantity;
                }

                var remainingTotal = lines.Sum(Remaining);
                if (wanted > remainingTotal)
                    return new ReservationResult(ReservationStatus.BadRequest, reservation,
                        Error: consume
                            ? "مقدار مصرف از مقدار باقی‌مانده‌ی رزرو بیشتر است."
                            : "مقدار آزادسازی از مقدار باقی‌مانده‌ی رزرو بیشتر است.",
                        Available: remainingTotal, ProductId: productId);

                // مصرف از نزدیک‌ترین انقضا (ترتیب تخصیص) و آزادسازی از دیرترین انقضا.
                var ordered = consume
                    ? lines.OrderBy(a => a.StockBatch!.ExpiryDate is null)
                        .ThenBy(a => a.StockBatch!.ExpiryDate)
                        .ThenBy(a => a.Id).ToList()
                    : lines.OrderBy(a => a.StockBatch!.ExpiryDate is null)
                        .ThenByDescending(a => a.StockBatch!.ExpiryDate)
                        .ThenByDescending(a => a.Id).ToList();

                var left = wanted;
                foreach (var line in ordered)
                {
                    if (left <= 0)
                        break;
                    var take = Math.Min(left, Remaining(line));
                    left -= take;
                    totalActed += take;

                    var balance = await db.InventoryBalances.SingleAsync(
                        b => b.WarehouseId == reservation.WarehouseId
                            && b.ProductId == productId
                            && b.StockBatchId == line.StockBatchId, cancellationToken);
                    balance.ReservedQuantity -= take;
                    if (balance.ReservedQuantity < 0)
                        balance.ReservedQuantity = 0;
                    balance.UpdatedAt = DateTime.UtcNow;

                    if (consume)
                    {
                        balance.Quantity -= take;
                        line.ConsumedQuantity += take;
                        var lineKey = normalizedKey is null
                            ? null
                            : movements.Count == 0
                                ? normalizedKey
                                : $"{normalizedKey}#{movements.Count + 1}";
                        var movement = InventoryService.NewMovement(
                            product, reservation.Warehouse!, line.StockBatch!, "out",
                            MovementTypes.SalesIssue, take, balance.Quantity,
                            "خروج فروش از رزرو", take, product.Unit, lineKey);
                        movement.ReferenceType = reservation.ReferenceType ?? "StockReservation";
                        movement.ReferenceId = reservation.ReferenceId ?? reservation.Id;
                        movement.ReservationAllocationId = line.Id;
                        movements.Add(movement);
                    }
                    else
                    {
                        line.ReleasedQuantity += take;
                    }
                }
            }

            if (totalActed <= 0)
                return Bad("مقدار فعالی برای این عملیات در رزرو باقی نمانده است.");

            UpdateStatus(reservation);

            if (movements.Count > 0)
                db.StockMovements.AddRange(movements);
            if (normalizedKey is not null)
            {
                db.ReservationOperations.Add(new ReservationOperation
                {
                    StockReservationId = reservation.Id,
                    OperationType = operationType,
                    ProductId = request.ProductId,
                    Quantity = totalActed,
                    IdempotencyKey = normalizedKey,
                    CreatedAt = DateTime.UtcNow
                });
            }

            await db.SaveChangesAsync(cancellationToken);
            if (consume)
            {
                foreach (var productId in targetProductIds)
                    await InventoryService.SyncLegacyInventoryAsync(
                        db, productId, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);

            return new ReservationResult(ReservationStatus.Ok, reservation,
                Movements: movements.Count > 0 ? movements : null);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var reservation = await LoadReservationAsync(db, reservationId, cancellationToken);
            var previous = await db.ReservationOperations.AsNoTracking()
                .SingleOrDefaultAsync(o => o.IdempotencyKey == normalizedKey,
                    cancellationToken);
            if (reservation is not null && previous is not null
                && previous.StockReservationId == reservationId
                && previous.OperationType == operationType)
            {
                var movements = consume
                    ? await ConsumeMovementsAsync(db, normalizedKey, cancellationToken)
                    : null;
                return new ReservationResult(ReservationStatus.Replayed,
                    reservation, Movements: movements);
            }
            throw;
        }
    }

    /// <summary>
    /// آزادسازی رزروهای منقضی در یک تراکنش مستقل؛ برای کار پس‌زمینه و
    /// خواندن‌های تنبل (lazy) استفاده می‌شود. تعداد رزرو آزادشده را برمی‌گرداند.
    /// </summary>
    public static async Task<int> ExpireOverdueAsync(
        HasebDbContext db, int? warehouseId = null,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var count = await ExpireOverdueCoreAsync(db, warehouseId, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return count;
    }

    // هسته‌ی آزادسازی رزرو منقضی؛ داخل تراکنش جاری صدا زده می‌شود.
    internal static async Task<int> ExpireOverdueCoreAsync(
        HasebDbContext db, int? warehouseId, IReadOnlyCollection<int>? productIds,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var query = db.StockReservations
            .Include(r => r.Allocations)
            .Where(r => (r.Status == ReservationStatuses.Active
                    || r.Status == ReservationStatuses.PartiallyConsumed)
                && r.ExpiresAt <= now);
        if (warehouseId is not null)
            query = query.Where(r => r.WarehouseId == warehouseId);
        if (productIds is { Count: > 0 })
            query = query.Where(r => r.Allocations.Any(a => productIds.Contains(a.ProductId)));

        var overdue = await query.ToListAsync(cancellationToken);
        foreach (var reservation in overdue)
            await ExpireReservationAsync(db, reservation, cancellationToken);
        if (overdue.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
        return overdue.Count;
    }

    private static async Task ExpireReservationAsync(
        HasebDbContext db, StockReservation reservation, CancellationToken cancellationToken)
    {
        foreach (var line in reservation.Allocations.Where(a => Remaining(a) > 0))
        {
            var balance = await db.InventoryBalances.SingleOrDefaultAsync(
                b => b.WarehouseId == reservation.WarehouseId
                    && b.ProductId == line.ProductId
                    && b.StockBatchId == line.StockBatchId, cancellationToken);
            if (balance is not null)
            {
                balance.ReservedQuantity = Math.Max(
                    0, balance.ReservedQuantity - Remaining(line));
                balance.UpdatedAt = DateTime.UtcNow;
            }
            line.ReleasedQuantity += Remaining(line);
        }
        // مصرف جزئی قبلی سر جایش می‌ماند؛ باقی‌مانده با انقضا آزاد شده است.
        reservation.Status = reservation.Allocations.Any(a => a.ConsumedQuantity > 0)
            ? ReservationStatuses.Consumed
            : ReservationStatuses.Expired;
    }

    private static void UpdateStatus(StockReservation reservation)
    {
        var remaining = reservation.Allocations.Sum(Remaining);
        var consumed = reservation.Allocations.Sum(a => a.ConsumedQuantity);
        reservation.Status = remaining > 0
            ? consumed > 0
                ? ReservationStatuses.PartiallyConsumed
                : ReservationStatuses.Active
            : consumed > 0
                ? ReservationStatuses.Consumed
                : ReservationStatuses.Released;
    }

    private static decimal Remaining(ReservationAllocation line) =>
        line.Quantity - line.ConsumedQuantity - line.ReleasedQuantity;

    private static bool IsOverdue(StockReservation reservation) =>
        reservation.Status is ReservationStatuses.Active
            or ReservationStatuses.PartiallyConsumed
        && reservation.ExpiresAt <= DateTime.UtcNow;

    private static async Task<List<InventoryBalance>> FefoBalancesAsync(
        HasebDbContext db, int warehouseId, int productId, DateOnly today,
        CancellationToken cancellationToken)
    {
        var balances = await db.InventoryBalances
            .Include(b => b.StockBatch)
            .Where(b => b.WarehouseId == warehouseId && b.ProductId == productId)
            .ToListAsync(cancellationToken);
        return balances
            .Where(b => b.StockBatch!.IsActive
                && !InventoryService.IsExpired(b.StockBatch, today))
            .OrderBy(b => b.StockBatch!.ExpiryDate is null)
            .ThenBy(b => b.StockBatch!.ExpiryDate)
            .ThenBy(b => b.StockBatch!.ReceivedAt)
            .ThenBy(b => b.StockBatchId)
            .ToList();
    }

    public static async Task<StockReservation?> LoadReservationAsync(
        HasebDbContext db, int reservationId, CancellationToken cancellationToken = default) =>
        await db.StockReservations
            .Include(r => r.Warehouse)
            .Include(r => r.Allocations).ThenInclude(a => a.Product)
            .Include(r => r.Allocations).ThenInclude(a => a.StockBatch)
            .SingleOrDefaultAsync(r => r.Id == reservationId, cancellationToken);

    private static async Task<ReservationResult?> FindByKeyAsync(
        HasebDbContext db, string key, CancellationToken cancellationToken)
    {
        var reservation = await db.StockReservations
            .Include(r => r.Warehouse)
            .Include(r => r.Allocations).ThenInclude(a => a.Product)
            .Include(r => r.Allocations).ThenInclude(a => a.StockBatch)
            .SingleOrDefaultAsync(r => r.IdempotencyKey == key, cancellationToken);
        return reservation is null
            ? null
            : new ReservationResult(ReservationStatus.Replayed, reservation);
    }

    private static async Task<List<StockMovement>> ConsumeMovementsAsync(
        HasebDbContext db, string key, CancellationToken cancellationToken)
    {
        var prefix = key + "#";
        return await db.StockMovements.AsNoTracking()
            .Include(m => m.Warehouse)
            .Include(m => m.StockBatch)
            .Where(m => m.IdempotencyKey == key
                || (m.IdempotencyKey != null && m.IdempotencyKey.StartsWith(prefix)))
            .OrderBy(m => m.Id)
            .ToListAsync(cancellationToken);
    }

    public static string StatusLabel(string status) => status switch
    {
        ReservationStatuses.Active => "فعال",
        ReservationStatuses.PartiallyConsumed => "مصرف جزئی",
        ReservationStatuses.Consumed => "مصرف‌شده",
        ReservationStatuses.Released => "آزادشده",
        ReservationStatuses.Expired => "منقضی",
        _ => status
    };

    private static ReservationResult Bad(string error) =>
        new(ReservationStatus.BadRequest, Error: error);
}
