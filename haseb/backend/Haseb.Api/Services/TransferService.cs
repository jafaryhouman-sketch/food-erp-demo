using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

public enum TransferResultStatus
{
    Created,
    Replayed,
    Ok,
    NotFound,
    BadRequest,
    Conflict
}

public record TransferResult(
    TransferResultStatus Status,
    StockTransfer? Transfer = null,
    string? Error = null,
    decimal? Available = null,
    int? ProductId = null,
    IReadOnlyList<StockMovement>? Movements = null);

public record TransferItemRequest(
    int ProductId, decimal Quantity, string? Unit, int? StockBatchId = null);

public record CreateTransferRequest(
    int? FromWarehouseId,
    int ToWarehouseId,
    string? Reason,
    IReadOnlyList<TransferItemRequest> Items,
    string? IdempotencyKey);

public record ReceiveTransferLineRequest(
    int LineId, decimal Quantity, decimal ShortageQuantity = 0);

public record ReceiveTransferRequest(
    IReadOnlyList<ReceiveTransferLineRequest>? Lines,
    string? Reason,
    string? IdempotencyKey);

public record TransferActionRequest(string? IdempotencyKey, string? Reason = null);

/// <summary>
/// انتقال بین انبارها (فاز ۴ سند طراحی): دو مرحله‌ای با انبار در راه.
/// ساخت پیش‌نویس موجودی را رزرو نمی‌کند؛ تخصیص بچ (FEFO یا بچ مشخص) روی
/// خط‌ها ثبت و هنگام ارسال دوباره با موجودی قابل انتقال (فیزیکی − رزروشده)
/// سنجیده می‌شود. رسید جزئی ممکن است و باقی‌مانده در انبار در راه می‌ماند؛
/// کسری با سند تعدیل جدا ثبت می‌شود. لغو فقط پیش از هر رسید ممکن است و
/// موجودی در راه را به مبدأ برمی‌گرداند. در هر لحظه مجموع موجودی
/// مبدأ + در راه + مقصد ثابت است، مگر کسری سنددار.
/// </summary>
public static class TransferService
{
    public static async Task<TransferResult> CreateAsync(
        HasebDbContext db, CreateTransferRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Items is null || request.Items.Count == 0)
            return Bad("انتقال دست‌کم یک قلم کالا می‌خواهد.");
        if (request.Items.Any(i => i.ProductId <= 0 || i.Quantity <= 0))
            return Bad("شناسه کالا و مقدار هر قلم انتقال باید معتبر و مثبت باشند.");
        if ((request.Reason?.Trim().Length ?? 0) > 500)
            return Bad("دلیل انتقال نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");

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
            var from = await InventoryService.ResolveWarehouseAsync(
                db, request.FromWarehouseId, cancellationToken);
            if (from is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انبار مبدأ پیدا نشد.");
            var to = await db.Warehouses.SingleOrDefaultAsync(
                w => w.Id == request.ToWarehouseId, cancellationToken);
            if (to is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انبار مقصد پیدا نشد.");
            if (from.Id == to.Id)
                return Bad("انبار مبدأ و مقصد انتقال نمی‌توانند یکی باشند.");
            if (!from.IsActive || !to.IsActive)
                return Bad("انبار مبدأ یا مقصد غیرفعال است و انتقال روی آن ثبت نمی‌شود.");
            if (from.Type != WarehouseTypes.Main)
                return Bad("مبدأ انتقال باید انبار اصلی باشد؛ خروج از قرنطینه با سند برگشت به انبار اصلی یا سند حذف انجام می‌شود.");
            if (to.Type == WarehouseTypes.Transit)
                return Bad("مقصد انتقال نمی‌تواند انبار در راه باشد؛ انبار در راه را خود سامانه هنگام ارسال انتخاب می‌کند.");
            var reason = string.IsNullOrWhiteSpace(request.Reason)
                ? null : request.Reason.Trim();
            if (to.Type == WarehouseTypes.Quarantine && reason is null)
                return Bad("وقتی مقصد انتقال قرنطینه است، ذکر دلیل قرنطینه الزامی است.");

            var productIds = request.Items.Select(i => i.ProductId)
                .Distinct().OrderBy(id => id).ToList();
            foreach (var productId in productIds)
                await InventoryService.LockWarehouseProductAsync(
                    db, from.Id, productId, cancellationToken);
            await ReservationService.ExpireOverdueCoreAsync(
                db, from.Id, productIds, cancellationToken);

            if (normalizedKey is not null)
            {
                var replay = await FindByKeyAsync(db, normalizedKey, cancellationToken);
                if (replay is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            var transfer = new StockTransfer
            {
                FromWarehouseId = from.Id,
                ToWarehouseId = to.Id,
                Status = TransferStatuses.Draft,
                Reason = reason,
                CreatedAt = DateTime.UtcNow,
                IdempotencyKey = normalizedKey,
                FromWarehouse = from,
                ToWarehouse = to
            };

            // تخصیص هر قلم روی بچ‌ها؛ مقدار تخصیص‌یافته‌ی همین پیش‌نویس از
            // موجودی قابل انتقال کم می‌شود تا دو قلم یک موجودی را دوبار نگیرند.
            var allocated = new Dictionary<int, decimal>();
            foreach (var item in request.Items)
            {
                var product = await db.Products.SingleOrDefaultAsync(
                    p => p.Id == item.ProductId, cancellationToken);
                if (product is null)
                    return new TransferResult(TransferResultStatus.NotFound,
                        Error: "کالا پیدا نشد.", ProductId: item.ProductId);

                var conversion = await InventoryService.ConvertToBaseAsync(
                    db, product, item.Quantity, item.Unit, cancellationToken);
                if (conversion.Error is not null)
                    return Bad(conversion.Error);
                var needed = conversion.BaseQuantity;

                List<InventoryBalance> balances;
                if (item.StockBatchId is not null)
                {
                    var batch = await db.StockBatches.SingleOrDefaultAsync(
                        b => b.Id == item.StockBatchId && b.ProductId == product.Id,
                        cancellationToken);
                    if (batch is null)
                        return new TransferResult(TransferResultStatus.NotFound,
                            Error: "بچ انتخابی پیدا نشد.", ProductId: product.Id);
                    if (InventoryService.IsExpired(batch)
                        && to.Type != WarehouseTypes.Quarantine)
                        return Bad("بچ انتخابی منقضی شده است و انتقال آن فقط به انبار قرنطینه مجاز است.");
                    var balance = await db.InventoryBalances
                        .Include(b => b.StockBatch)
                        .SingleOrDefaultAsync(b => b.WarehouseId == from.Id
                            && b.ProductId == product.Id
                            && b.StockBatchId == batch.Id, cancellationToken);
                    balances = balance is null ? new() : new() { balance };
                }
                else
                {
                    // تخصیص خودکار FEFO است و بچ منقضی در آن شرکت نمی‌کند.
                    balances = await InventoryService.FefoBalancesAsync(
                        db, from.Id, product.Id, includeExpired: false, cancellationToken);
                }

                decimal AvailableOf(InventoryBalance b) => Math.Max(0,
                    b.Quantity - b.ReservedQuantity
                    - allocated.GetValueOrDefault(b.Id));
                var available = balances.Sum(AvailableOf);
                if (available < needed)
                    return new TransferResult(TransferResultStatus.BadRequest,
                        Error: $"موجودی قابل انتقال «{product.Name}» در انبار مبدأ کافی نیست؛ مقدار رزروشده قابل انتقال نیست.",
                        Available: available, ProductId: product.Id);

                var remaining = needed;
                foreach (var balance in balances)
                {
                    if (remaining <= 0)
                        break;
                    var take = Math.Min(remaining, AvailableOf(balance));
                    if (take <= 0)
                        continue;
                    allocated[balance.Id] = allocated.GetValueOrDefault(balance.Id) + take;
                    remaining -= take;

                    var line = transfer.Lines.SingleOrDefault(l =>
                        l.ProductId == product.Id
                        && l.StockBatchId == balance.StockBatchId);
                    if (line is null)
                    {
                        line = new StockTransferLine
                        {
                            ProductId = product.Id,
                            StockBatchId = balance.StockBatchId,
                            Product = product,
                            StockBatch = balance.StockBatch
                        };
                        transfer.Lines.Add(line);
                    }
                    line.Quantity += take;
                }
            }

            db.StockTransfers.Add(transfer);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TransferResult(TransferResultStatus.Created, transfer);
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
    /// ارسال انتقال: خروج از مبدأ و ورود به انبار در راه با همان بچ‌ها.
    /// موجودی رزروشده‌ی مبدأ قابل انتقال نیست.
    /// </summary>
    public static async Task<TransferResult> ShipAsync(
        HasebDbContext db, int transferId, TransferActionRequest request,
        CancellationToken cancellationToken = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var transfer = await LoadTransferAsync(db, transferId, cancellationToken);
            if (transfer is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انتقال پیدا نشد.");
            var transit = await InventoryService.ResolveTypedWarehouseAsync(
                db, null, WarehouseTypes.Transit, "TRANSIT", cancellationToken);
            if (transit is null)
                return Bad("انبار در راه فعال تعریف نشده است و ارسال انتقال ممکن نیست.");

            var productIds = transfer.Lines.Select(l => l.ProductId).Distinct().ToList();
            await InventoryService.LockWarehouseProductsAsync(db,
                productIds.SelectMany(p => new[]
                {
                    (transfer.FromWarehouseId, p), (transit.Id, p)
                }), cancellationToken);

            db.ChangeTracker.Clear();
            transfer = await LoadTransferAsync(db, transferId, cancellationToken);
            transit = await db.Warehouses.SingleAsync(
                w => w.Id == transit.Id, cancellationToken);
            if (transfer is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انتقال پیدا نشد.");

            var replay = await OperationReplayAsync(
                db, transfer, "Ship", normalizedKey, cancellationToken);
            if (replay is not null)
            {
                if (replay.Status == TransferResultStatus.Replayed)
                    await transaction.CommitAsync(cancellationToken);
                return replay;
            }

            if (transfer.Status != TransferStatuses.Draft)
                return Conflict(transfer,
                    $"این انتقال در وضعیت «{StatusLabel(transfer.Status)}» است و ارسال آن ممکن نیست.");
            if (!transfer.FromWarehouse!.IsActive || !transfer.ToWarehouse!.IsActive)
                return Bad("انبار مبدأ یا مقصد غیرفعال شده است و ارسال انتقال ممکن نیست.");

            await ReservationService.ExpireOverdueCoreAsync(
                db, transfer.FromWarehouseId, productIds, cancellationToken);

            // اول همه‌ی خط‌ها سنجیده می‌شوند تا ارسال نیمه‌کاره ثبت نشود.
            var sources = new Dictionary<int, InventoryBalance>();
            foreach (var line in transfer.Lines)
            {
                if (InventoryService.IsExpired(line.StockBatch!)
                    && transfer.ToWarehouse.Type != WarehouseTypes.Quarantine)
                    return Bad($"بچ «{line.StockBatch!.BatchCode}» منقضی شده است و انتقال آن فقط به انبار قرنطینه مجاز است.");
                var balance = await db.InventoryBalances.SingleOrDefaultAsync(
                    b => b.WarehouseId == transfer.FromWarehouseId
                        && b.ProductId == line.ProductId
                        && b.StockBatchId == line.StockBatchId, cancellationToken);
                var available = balance is null
                    ? 0
                    : Math.Max(0, balance.Quantity - balance.ReservedQuantity);
                if (balance is null || available < line.Quantity)
                    return new TransferResult(TransferResultStatus.BadRequest, transfer,
                        Error: $"موجودی قابل انتقال «{line.Product!.Name}» در انبار مبدأ کافی نیست؛ مقدار رزروشده قابل انتقال نیست.",
                        Available: available, ProductId: line.ProductId);
                sources[line.Id] = balance;
            }

            var movements = new List<StockMovement>();
            foreach (var line in transfer.Lines.OrderBy(l => l.Id))
            {
                var source = sources[line.Id];
                source.Quantity -= line.Quantity;
                source.UpdatedAt = DateTime.UtcNow;
                movements.Add(TransferMovement(line, transfer.FromWarehouse, "out",
                    MovementTypes.TransferOut, line.Quantity, source.Quantity, transfer,
                    InventoryService.LineKey(normalizedKey, movements.Count)));

                var transitBalance = await InventoryService.EnsureBalanceAsync(
                    db, transit.Id, line.ProductId, line.StockBatchId, cancellationToken);
                transitBalance.Quantity += line.Quantity;
                transitBalance.UpdatedAt = DateTime.UtcNow;
                movements.Add(TransferMovement(line, transit, "in",
                    MovementTypes.TransferIn, line.Quantity, transitBalance.Quantity, transfer,
                    InventoryService.LineKey(normalizedKey, movements.Count)));
            }

            transfer.Status = TransferStatuses.InTransit;
            transfer.ShippedAt = DateTime.UtcNow;
            transfer.TransitWarehouseId = transit.Id;
            transfer.TransitWarehouse = transit;
            db.StockMovements.AddRange(movements);
            AddOperation(db, transfer, "Ship",
                transfer.Lines.Sum(l => l.Quantity), normalizedKey);

            await db.SaveChangesAsync(cancellationToken);
            foreach (var productId in productIds)
                await InventoryService.SyncLegacyInventoryAsync(
                    db, productId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TransferResult(TransferResultStatus.Ok, transfer,
                Movements: movements);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            return await ReplayAfterConflictAsync(
                db, transaction, transferId, "Ship", normalizedKey, cancellationToken);
        }
    }

    /// <summary>
    /// رسید انتقال در مقصد: خروج از انبار در راه و ورود به مقصد با همان بچ.
    /// رسید جزئی ممکن است؛ کسری هر خط با دلیل و سند تعدیل جدا ثبت می‌شود.
    /// بدون خط مشخص، همه‌ی باقی‌مانده دریافت می‌شود.
    /// </summary>
    public static async Task<TransferResult> ReceiveAsync(
        HasebDbContext db, int transferId, ReceiveTransferRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Lines is not null
            && request.Lines.Any(l => l.Quantity < 0 || l.ShortageQuantity < 0))
            return Bad("مقدار دریافتی و کسری نمی‌توانند منفی باشند.");
        if ((request.Reason?.Trim().Length ?? 0) > 500)
            return Bad("دلیل کسری نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");
        if (request.Lines is not null
            && request.Lines.Any(l => l.ShortageQuantity > 0)
            && string.IsNullOrWhiteSpace(request.Reason))
            return Bad("ثبت کسری انتقال نیازمند ذکر دلیل است.");

        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var transfer = await LoadTransferAsync(db, transferId, cancellationToken);
            if (transfer is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انتقال پیدا نشد.");
            if (transfer.TransitWarehouseId is null)
                return Conflict(transfer,
                    "این انتقال هنوز ارسال نشده است و رسید آن ممکن نیست.");

            var productIds = transfer.Lines.Select(l => l.ProductId).Distinct().ToList();
            await InventoryService.LockWarehouseProductsAsync(db,
                productIds.SelectMany(p => new[]
                {
                    (transfer.TransitWarehouseId.Value, p),
                    (transfer.ToWarehouseId, p)
                }), cancellationToken);

            db.ChangeTracker.Clear();
            transfer = await LoadTransferAsync(db, transferId, cancellationToken);
            if (transfer is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انتقال پیدا نشد.");

            var replay = await OperationReplayAsync(
                db, transfer, "Receive", normalizedKey, cancellationToken);
            if (replay is not null)
            {
                if (replay.Status == TransferResultStatus.Replayed)
                    await transaction.CommitAsync(cancellationToken);
                return replay;
            }

            if (transfer.Status is not (TransferStatuses.InTransit
                    or TransferStatuses.PartiallyReceived))
                return Conflict(transfer,
                    $"این انتقال در وضعیت «{StatusLabel(transfer.Status)}» است و رسید آن ممکن نیست.");
            if (!transfer.ToWarehouse!.IsActive)
                return Bad("انبار مقصد غیرفعال شده است و رسید انتقال ممکن نیست.");

            // برنامه‌ی رسید هر خط؛ خط تکراری در درخواست جمع می‌شود.
            var plan = new Dictionary<int, (decimal Quantity, decimal Shortage)>();
            if (request.Lines is null || request.Lines.Count == 0)
            {
                foreach (var line in transfer.Lines.Where(l => Remaining(l) > 0))
                    plan[line.Id] = (Remaining(line), 0);
            }
            else
            {
                foreach (var entry in request.Lines)
                {
                    if (transfer.Lines.All(l => l.Id != entry.LineId))
                        return Bad("یکی از خط‌های رسید به این انتقال تعلق ندارد.");
                    var current = plan.GetValueOrDefault(entry.LineId);
                    plan[entry.LineId] = (current.Quantity + entry.Quantity,
                        current.Shortage + entry.ShortageQuantity);
                }
            }

            var totalReceived = 0m;
            foreach (var (lineId, (quantity, shortage)) in plan)
            {
                var line = transfer.Lines.Single(l => l.Id == lineId);
                if (quantity + shortage > Remaining(line))
                    return new TransferResult(TransferResultStatus.BadRequest, transfer,
                        Error: $"مقدار دریافتی و کسری «{line.Product!.Name}» از باقی‌مانده‌ی در راه بیشتر است.",
                        Available: Remaining(line), ProductId: line.ProductId);
                totalReceived += quantity;
            }
            if (plan.Values.Sum(v => v.Quantity + v.Shortage) <= 0)
                return Bad("مقدار دریافتی یا کسری باید بیشتر از صفر باشد.");

            var movements = new List<StockMovement>();
            foreach (var line in transfer.Lines.OrderBy(l => l.Id))
            {
                if (!plan.TryGetValue(line.Id, out var entry))
                    continue;
                var transitBalance = await db.InventoryBalances.SingleOrDefaultAsync(
                    b => b.WarehouseId == transfer.TransitWarehouseId
                        && b.ProductId == line.ProductId
                        && b.StockBatchId == line.StockBatchId, cancellationToken);
                if (transitBalance is null
                    || transitBalance.Quantity < entry.Quantity + entry.Shortage)
                    return new TransferResult(TransferResultStatus.BadRequest, transfer,
                        Error: $"موجودی در راه «{line.Product!.Name}» برای این رسید کافی نیست.",
                        Available: transitBalance?.Quantity ?? 0,
                        ProductId: line.ProductId);

                if (entry.Quantity > 0)
                {
                    transitBalance.Quantity -= entry.Quantity;
                    transitBalance.UpdatedAt = DateTime.UtcNow;
                    movements.Add(TransferMovement(line, transfer.TransitWarehouse!,
                        "out", MovementTypes.TransferOut, entry.Quantity,
                        transitBalance.Quantity, transfer,
                        InventoryService.LineKey(normalizedKey, movements.Count)));

                    var destination = await InventoryService.EnsureBalanceAsync(
                        db, transfer.ToWarehouseId, line.ProductId,
                        line.StockBatchId, cancellationToken);
                    destination.Quantity += entry.Quantity;
                    destination.UpdatedAt = DateTime.UtcNow;
                    movements.Add(TransferMovement(line, transfer.ToWarehouse,
                        "in", MovementTypes.TransferIn, entry.Quantity,
                        destination.Quantity, transfer,
                        InventoryService.LineKey(normalizedKey, movements.Count)));
                    line.ReceivedQuantity += entry.Quantity;
                }

                if (entry.Shortage > 0)
                {
                    // کسری سند جدا دارد تا مجموع مبدأ + در راه + مقصد فقط با
                    // همین سند دلیل‌دار کم شود.
                    transitBalance.Quantity -= entry.Shortage;
                    transitBalance.UpdatedAt = DateTime.UtcNow;
                    var shortageMovement = TransferMovement(line,
                        transfer.TransitWarehouse!, "out",
                        MovementTypes.AdjustmentOut, entry.Shortage,
                        transitBalance.Quantity, transfer,
                        InventoryService.LineKey(normalizedKey, movements.Count));
                    shortageMovement.Description =
                        $"کسری انتقال شماره {transfer.Id}: {request.Reason!.Trim()}";
                    movements.Add(shortageMovement);
                    line.ShortageQuantity += entry.Shortage;
                }
            }

            var complete = transfer.Lines.All(l => Remaining(l) <= 0);
            transfer.Status = complete
                ? TransferStatuses.Received
                : TransferStatuses.PartiallyReceived;
            if (complete)
                transfer.ReceivedAt = DateTime.UtcNow;
            db.StockMovements.AddRange(movements);
            AddOperation(db, transfer, "Receive", totalReceived, normalizedKey);

            await db.SaveChangesAsync(cancellationToken);
            foreach (var productId in productIds)
                await InventoryService.SyncLegacyInventoryAsync(
                    db, productId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TransferResult(TransferResultStatus.Ok, transfer,
                Movements: movements);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            return await ReplayAfterConflictAsync(
                db, transaction, transferId, "Receive", normalizedKey, cancellationToken);
        }
    }

    /// <summary>
    /// لغو انتقال: پیش‌نویس بدون گردش لغو می‌شود؛ انتقال در راه فقط وقتی
    /// هیچ رسیدی نداشته باشد لغو و موجودی‌اش به مبدأ برگردانده می‌شود.
    /// </summary>
    public static async Task<TransferResult> CancelAsync(
        HasebDbContext db, int transferId, TransferActionRequest request,
        CancellationToken cancellationToken = default)
    {
        if ((request.Reason?.Trim().Length ?? 0) > 500)
            return Bad("دلیل لغو نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");
        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var transfer = await LoadTransferAsync(db, transferId, cancellationToken);
            if (transfer is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انتقال پیدا نشد.");

            var productIds = transfer.Lines.Select(l => l.ProductId).Distinct().ToList();
            var pairs = productIds.Select(p => (transfer.FromWarehouseId, p)).ToList();
            if (transfer.TransitWarehouseId is not null)
                pairs.AddRange(productIds.Select(
                    p => (transfer.TransitWarehouseId.Value, p)));
            await InventoryService.LockWarehouseProductsAsync(
                db, pairs, cancellationToken);

            db.ChangeTracker.Clear();
            transfer = await LoadTransferAsync(db, transferId, cancellationToken);
            if (transfer is null)
                return new TransferResult(TransferResultStatus.NotFound,
                    Error: "انتقال پیدا نشد.");

            var replay = await OperationReplayAsync(
                db, transfer, "Cancel", normalizedKey, cancellationToken);
            if (replay is not null)
            {
                if (replay.Status == TransferResultStatus.Replayed)
                    await transaction.CommitAsync(cancellationToken);
                return replay;
            }

            if (transfer.Status is TransferStatuses.Received
                    or TransferStatuses.Cancelled)
                return Conflict(transfer,
                    $"این انتقال در وضعیت «{StatusLabel(transfer.Status)}» است و لغو آن ممکن نیست.");
            if (transfer.Lines.Any(l => l.ReceivedQuantity > 0 || l.ShortageQuantity > 0))
                return Conflict(transfer,
                    "پس از رسید جزئی لغو انتقال ممکن نیست؛ باقی‌مانده در انبار در راه است و با رسید یا سند کسری تعیین تکلیف می‌شود.");

            var movements = new List<StockMovement>();
            if (transfer.Status == TransferStatuses.InTransit)
            {
                foreach (var line in transfer.Lines.OrderBy(l => l.Id))
                {
                    var transitBalance = await db.InventoryBalances
                        .SingleOrDefaultAsync(b =>
                            b.WarehouseId == transfer.TransitWarehouseId
                            && b.ProductId == line.ProductId
                            && b.StockBatchId == line.StockBatchId, cancellationToken);
                    if (transitBalance is null
                        || transitBalance.Quantity < line.Quantity)
                        return new TransferResult(TransferResultStatus.BadRequest,
                            transfer,
                            Error: $"موجودی در راه «{line.Product!.Name}» برای برگشت به مبدأ کافی نیست.",
                            Available: transitBalance?.Quantity ?? 0,
                            ProductId: line.ProductId);

                    transitBalance.Quantity -= line.Quantity;
                    transitBalance.UpdatedAt = DateTime.UtcNow;
                    var outMovement = TransferMovement(line,
                        transfer.TransitWarehouse!, "out",
                        MovementTypes.TransferOut, line.Quantity,
                        transitBalance.Quantity, transfer,
                        InventoryService.LineKey(normalizedKey, movements.Count));
                    outMovement.Description = CancelDescription(transfer, request.Reason);
                    movements.Add(outMovement);

                    var source = await InventoryService.EnsureBalanceAsync(
                        db, transfer.FromWarehouseId, line.ProductId,
                        line.StockBatchId, cancellationToken);
                    source.Quantity += line.Quantity;
                    source.UpdatedAt = DateTime.UtcNow;
                    var inMovement = TransferMovement(line, transfer.FromWarehouse!,
                        "in", MovementTypes.TransferIn, line.Quantity, source.Quantity, transfer,
                        InventoryService.LineKey(normalizedKey, movements.Count));
                    inMovement.Description = CancelDescription(transfer, request.Reason);
                    movements.Add(inMovement);
                }
            }

            transfer.Status = TransferStatuses.Cancelled;
            transfer.CancelledAt = DateTime.UtcNow;
            if (movements.Count > 0)
                db.StockMovements.AddRange(movements);
            AddOperation(db, transfer, "Cancel",
                transfer.Lines.Sum(l => l.Quantity), normalizedKey);

            await db.SaveChangesAsync(cancellationToken);
            foreach (var productId in productIds)
                await InventoryService.SyncLegacyInventoryAsync(
                    db, productId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TransferResult(TransferResultStatus.Ok, transfer,
                Movements: movements);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            return await ReplayAfterConflictAsync(
                db, transaction, transferId, "Cancel", normalizedKey, cancellationToken);
        }
    }

    private static string CancelDescription(StockTransfer transfer, string? reason) =>
        string.IsNullOrWhiteSpace(reason)
            ? $"برگشت لغو انتقال شماره {transfer.Id} به انبار مبدأ"
            : $"برگشت لغو انتقال شماره {transfer.Id} به انبار مبدأ: {reason.Trim()}";

    private static decimal Remaining(StockTransferLine line) =>
        line.Quantity - line.ReceivedQuantity - line.ShortageQuantity;

    private static StockMovement TransferMovement(
        StockTransferLine line, Warehouse warehouse, string type,
        string movementType, decimal quantity, decimal balanceAfter,
        StockTransfer transfer, string? idempotencyKey)
    {
        var movement = InventoryService.NewMovement(
            line.Product!, warehouse, line.StockBatch!, type, movementType,
            quantity, balanceAfter,
            transfer.Reason ?? $"انتقال بین انبارها شماره {transfer.Id}",
            quantity, line.Product!.Unit, idempotencyKey);
        movement.ReferenceType = "StockTransfer";
        movement.ReferenceId = transfer.Id;
        return movement;
    }

    private static void AddOperation(
        HasebDbContext db, StockTransfer transfer, string operationType,
        decimal quantity, string? normalizedKey)
    {
        if (normalizedKey is null)
            return;
        db.TransferOperations.Add(new TransferOperation
        {
            StockTransferId = transfer.Id,
            OperationType = operationType,
            Quantity = quantity,
            IdempotencyKey = normalizedKey,
            CreatedAt = DateTime.UtcNow
        });
    }

    // تکرار عملیات با همان کلید، انتقال و گردش‌های قبلی را برمی‌گرداند.
    private static async Task<TransferResult?> OperationReplayAsync(
        HasebDbContext db, StockTransfer transfer, string operationType,
        string? normalizedKey, CancellationToken cancellationToken)
    {
        if (normalizedKey is null)
            return null;
        var previous = await db.TransferOperations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.IdempotencyKey == normalizedKey,
                cancellationToken);
        if (previous is null)
            return null;
        if (previous.StockTransferId != transfer.Id
            || previous.OperationType != operationType)
            return Bad("این کلید Idempotency قبلاً برای عملیات دیگری استفاده شده است.");
        var movements = await OperationMovementsAsync(
            db, normalizedKey, cancellationToken);
        return new TransferResult(TransferResultStatus.Replayed, transfer,
            Movements: movements);
    }

    private static async Task<TransferResult> ReplayAfterConflictAsync(
        HasebDbContext db,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        int transferId, string operationType, string normalizedKey,
        CancellationToken cancellationToken)
    {
        await transaction.RollbackAsync(cancellationToken);
        db.ChangeTracker.Clear();
        var transfer = await LoadTransferAsync(db, transferId, cancellationToken);
        if (transfer is not null)
        {
            var replay = await OperationReplayAsync(
                db, transfer, operationType, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
        }
        throw new InvalidOperationException(
            "ثبت عملیات انتقال با خطای دیتابیس روبه‌رو شد و سند قبلی با این کلید پیدا نشد.");
    }

    private static async Task<List<StockMovement>> OperationMovementsAsync(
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

    public static async Task<StockTransfer?> LoadTransferAsync(
        HasebDbContext db, int transferId,
        CancellationToken cancellationToken = default) =>
        await db.StockTransfers
            .Include(t => t.FromWarehouse)
            .Include(t => t.ToWarehouse)
            .Include(t => t.TransitWarehouse)
            .Include(t => t.Lines).ThenInclude(l => l.Product)
            .Include(t => t.Lines).ThenInclude(l => l.StockBatch)
            .SingleOrDefaultAsync(t => t.Id == transferId, cancellationToken);

    private static async Task<TransferResult?> FindByKeyAsync(
        HasebDbContext db, string key, CancellationToken cancellationToken)
    {
        var transfer = await db.StockTransfers
            .Include(t => t.FromWarehouse)
            .Include(t => t.ToWarehouse)
            .Include(t => t.TransitWarehouse)
            .Include(t => t.Lines).ThenInclude(l => l.Product)
            .Include(t => t.Lines).ThenInclude(l => l.StockBatch)
            .SingleOrDefaultAsync(t => t.IdempotencyKey == key, cancellationToken);
        return transfer is null
            ? null
            : new TransferResult(TransferResultStatus.Replayed, transfer);
    }

    public static string StatusLabel(string status) => status switch
    {
        TransferStatuses.Draft => "پیش‌نویس",
        TransferStatuses.InTransit => "در راه",
        TransferStatuses.PartiallyReceived => "رسید جزئی",
        TransferStatuses.Received => "دریافت‌شده",
        TransferStatuses.Cancelled => "لغوشده",
        _ => status
    };

    private static TransferResult Bad(string error) =>
        new(TransferResultStatus.BadRequest, Error: error);

    private static TransferResult Conflict(StockTransfer transfer, string error) =>
        new(TransferResultStatus.Conflict, transfer, Error: error);
}
