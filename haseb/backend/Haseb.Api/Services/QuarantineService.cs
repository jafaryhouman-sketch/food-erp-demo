using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

/// <summary>
/// ورود مرجوعی/کالای آسیب‌دیده به قرنطینه (فاز ۴). سند مرجع فعلاً جای‌نگهدارنده
/// سفارش/فاکتور اصلی است تا ماژول فروش ساخته شود.
/// </summary>
public record ReturnToQuarantineRequest(
    int ProductId,
    int? WarehouseId,
    decimal Quantity,
    string? Unit,
    int? StockBatchId,
    string? BatchCode,
    DateOnly? ExpiryDate,
    string? Reason,
    string? ReferenceType,
    long? ReferenceId,
    string? IdempotencyKey);

/// <summary>برگشت کالای سالم و منقضی‌نشده از قرنطینه به انبار اصلی پس از بررسی.</summary>
public record ReleaseFromQuarantineRequest(
    int ProductId,
    int? WarehouseId,
    int? ToWarehouseId,
    int StockBatchId,
    decimal Quantity,
    string? Unit,
    string? Reason,
    string? IdempotencyKey);

/// <summary>سند حذف آسیب/انقضا از قرنطینه یا انبار اصلی، همیشه با دلیل.</summary>
public record WriteOffRequest(
    int ProductId,
    int? WarehouseId,
    int? StockBatchId,
    decimal Quantity,
    string? Unit,
    string? Kind,
    string? Reason,
    string? IdempotencyKey);

/// <summary>
/// قرنطینه و حذف موجودی (فاز ۴ سند طراحی): مرجوعی و کالای آسیب‌دیده اول با
/// گردش ReturnToQuarantine وارد قرنطینه می‌شود و آنجا قابل فروش و رزرو نیست؛
/// پس از بررسی یا با ReturnToStock به انبار اصلی برمی‌گردد (فقط سالم و
/// منقضی‌نشده) یا با سند DamageWriteOff / ExpiryWriteOff از موجودی فیزیکی
/// خارج می‌شود. هیچ‌کدام بدون سند و دلیل انجام نمی‌شود و همه ضد تکرارند.
/// </summary>
public static class QuarantineService
{
    public static async Task<MovementResult> ReceiveReturnAsync(
        HasebDbContext db, ReturnToQuarantineRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ProductId <= 0 || request.Quantity <= 0)
            return Bad("شناسه کالا و مقدار مرجوعی باید معتبر و مثبت باشند.");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return Bad("ورود به قرنطینه نیازمند ذکر دلیل است (مرجوعی، آسیب، مشکوک).");
        if (reason.Length > 500)
            return Bad("دلیل قرنطینه نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");
        if ((request.ReferenceType?.Trim().Length ?? 0) > 50)
            return Bad("نوع سند مرجع نمی‌تواند بیشتر از ۵۰ نویسه باشد.");

        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);
        if (normalizedKey is not null)
        {
            var replay = await InventoryService.FindReplayAsync(
                db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var warehouse = await InventoryService.ResolveTypedWarehouseAsync(
                db, request.WarehouseId, WarehouseTypes.Quarantine, "QUARANTINE",
                cancellationToken);
            if (warehouse is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "انبار قرنطینه پیدا نشد.");
            if (!warehouse.IsActive)
                return Bad("انبار قرنطینه غیرفعال است و ورود مرجوعی روی آن ثبت نمی‌شود.");

            await InventoryService.LockWarehouseProductAsync(
                db, warehouse.Id, request.ProductId, cancellationToken);
            if (normalizedKey is not null)
            {
                var replay = await InventoryService.FindReplayAsync(
                    db, normalizedKey, cancellationToken);
                if (replay is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == request.ProductId, cancellationToken);
            if (product is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "کالا پیدا نشد.");

            var conversion = await InventoryService.ConvertToBaseAsync(
                db, product, request.Quantity, request.Unit, cancellationToken);
            if (conversion.Error is not null)
                return Bad(conversion.Error);

            StockBatch batch;
            if (request.StockBatchId is not null)
            {
                // مرجوعی به بچ اصلی وصل می‌شود؛ بچ منقضی هم به قرنطینه می‌آید.
                var chosen = await db.StockBatches.SingleOrDefaultAsync(
                    b => b.Id == request.StockBatchId && b.ProductId == product.Id,
                    cancellationToken);
                if (chosen is null)
                    return new MovementResult(MovementStatus.NotFound,
                        Error: "بچ انتخابی پیدا نشد.");
                batch = chosen;
            }
            else if (product.TrackBatch)
            {
                var batchCode = request.BatchCode?.Trim();
                if (string.IsNullOrWhiteSpace(batchCode))
                    return Bad("این کالا بچ‌محور است؛ بچ اصلی یا کد بچ مرجوعی را مشخص کنید.");
                if (batchCode.Length > 100)
                    return Bad("کد بچ نمی‌تواند بیشتر از ۱۰۰ نویسه باشد.");
                if (product.TrackExpiry && request.ExpiryDate is null)
                    return Bad("این کالا تاریخ‌دار است و تاریخ انقضای اعلامی مرجوعی الزامی است.");

                batch = await db.StockBatches.SingleOrDefaultAsync(
                    b => b.ProductId == product.Id && b.BatchCode == batchCode
                        && b.ExpiryDate == request.ExpiryDate, cancellationToken)
                    ?? new StockBatch
                    {
                        ProductId = product.Id,
                        BatchCode = batchCode,
                        ExpiryDate = request.ExpiryDate,
                        ReceivedAt = DateTime.UtcNow,
                        // بچ مرجوعی علامت‌گذاری می‌شود تا از بچ رسید خرید جدا باشد.
                        IsReturnBatch = true
                    };
                if (batch.Id == 0)
                {
                    db.StockBatches.Add(batch);
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(request.BatchCode)
                    || request.ExpiryDate is not null)
                    return Bad("این کالا بچ‌محور نیست؛ کد بچ و تاریخ انقضا برای آن ثبت نمی‌شود.");
                batch = await InventoryService.EnsureSystemBatchAsync(
                    db, product, cancellationToken);
            }

            var balance = await InventoryService.EnsureBalanceAsync(
                db, warehouse.Id, product.Id, batch.Id, cancellationToken);
            balance.Quantity += conversion.BaseQuantity;
            balance.UpdatedAt = DateTime.UtcNow;

            var movement = InventoryService.NewMovement(
                product, warehouse, batch, "in", MovementTypes.ReturnToQuarantine,
                conversion.BaseQuantity, balance.Quantity, reason,
                request.Quantity, request.Unit ?? product.Unit, normalizedKey);
            movement.ReferenceType = string.IsNullOrWhiteSpace(request.ReferenceType)
                ? "CustomerReturn" : request.ReferenceType.Trim();
            movement.ReferenceId = request.ReferenceId;

            db.StockMovements.Add(movement);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MovementResult(MovementStatus.Created, movement, product,
                Movements: new[] { movement });
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var replay = await InventoryService.FindReplayAsync(
                db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
            throw;
        }
    }

    public static async Task<MovementResult> ReleaseAsync(
        HasebDbContext db, ReleaseFromQuarantineRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ProductId <= 0 || request.Quantity <= 0 || request.StockBatchId <= 0)
            return Bad("شناسه کالا، بچ و مقدار برگشت باید معتبر و مثبت باشند.");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return Bad("برگشت از قرنطینه نیازمند ذکر نتیجه بررسی و دلیل است.");
        if (reason.Length > 500)
            return Bad("دلیل برگشت نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");

        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);
        if (normalizedKey is not null)
        {
            var replay = await InventoryService.FindReplayAsync(
                db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var quarantine = await InventoryService.ResolveTypedWarehouseAsync(
                db, request.WarehouseId, WarehouseTypes.Quarantine, "QUARANTINE",
                cancellationToken);
            if (quarantine is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "انبار قرنطینه پیدا نشد.");
            var destination = await InventoryService.ResolveWarehouseAsync(
                db, request.ToWarehouseId, cancellationToken);
            if (destination is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "انبار مقصد پیدا نشد.");
            if (destination.Type != WarehouseTypes.Main)
                return Bad("برگشت از قرنطینه فقط به انبار اصلی انجام می‌شود.");
            if (!quarantine.IsActive || !destination.IsActive)
                return Bad("انبار قرنطینه یا مقصد غیرفعال است و برگشت روی آن ثبت نمی‌شود.");

            await InventoryService.LockWarehouseProductsAsync(db, new[]
            {
                (quarantine.Id, request.ProductId),
                (destination.Id, request.ProductId)
            }, cancellationToken);
            if (normalizedKey is not null)
            {
                var replay = await InventoryService.FindReplayAsync(
                    db, normalizedKey, cancellationToken);
                if (replay is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == request.ProductId, cancellationToken);
            if (product is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "کالا پیدا نشد.");
            var batch = await db.StockBatches.SingleOrDefaultAsync(
                b => b.Id == request.StockBatchId && b.ProductId == product.Id,
                cancellationToken);
            if (batch is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "بچ انتخابی پیدا نشد.");
            if (InventoryService.IsExpired(batch))
                return Bad("بچ منقضی قابل برگشت به انبار اصلی نیست؛ با سند حذف انقضا تعیین تکلیف شود.");

            var conversion = await InventoryService.ConvertToBaseAsync(
                db, product, request.Quantity, request.Unit, cancellationToken);
            if (conversion.Error is not null)
                return Bad(conversion.Error);

            var source = await db.InventoryBalances.SingleOrDefaultAsync(
                b => b.WarehouseId == quarantine.Id && b.ProductId == product.Id
                    && b.StockBatchId == batch.Id, cancellationToken);
            var available = source is null
                ? 0
                : Math.Max(0, source.Quantity - source.ReservedQuantity);
            if (source is null || available < conversion.BaseQuantity)
                return new MovementResult(MovementStatus.BadRequest,
                    Error: "موجودی قرنطینه این بچ برای برگشت کافی نیست.",
                    Available: available);

            source.Quantity -= conversion.BaseQuantity;
            source.UpdatedAt = DateTime.UtcNow;
            var outMovement = InventoryService.NewMovement(
                product, quarantine, batch, "out", MovementTypes.ReturnToStock,
                conversion.BaseQuantity, source.Quantity, reason,
                request.Quantity, request.Unit ?? product.Unit,
                InventoryService.LineKey(normalizedKey, 0));
            outMovement.ReferenceType = "QuarantineRelease";

            var destinationBalance = await InventoryService.EnsureBalanceAsync(
                db, destination.Id, product.Id, batch.Id, cancellationToken);
            destinationBalance.Quantity += conversion.BaseQuantity;
            destinationBalance.UpdatedAt = DateTime.UtcNow;
            var inMovement = InventoryService.NewMovement(
                product, destination, batch, "in", MovementTypes.ReturnToStock,
                conversion.BaseQuantity, destinationBalance.Quantity, reason,
                request.Quantity, request.Unit ?? product.Unit,
                InventoryService.LineKey(normalizedKey, 1));
            inMovement.ReferenceType = "QuarantineRelease";

            var movements = new[] { outMovement, inMovement };
            db.StockMovements.AddRange(movements);
            await db.SaveChangesAsync(cancellationToken);
            await InventoryService.SyncLegacyInventoryAsync(
                db, product.Id, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MovementResult(MovementStatus.Created, outMovement, product,
                Movements: movements);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var replay = await InventoryService.FindReplayAsync(
                db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
            throw;
        }
    }

    public static async Task<MovementResult> WriteOffAsync(
        HasebDbContext db, WriteOffRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ProductId <= 0 || request.Quantity <= 0)
            return Bad("شناسه کالا و مقدار سند حذف باید معتبر و مثبت باشند.");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return Bad("سند حذف آسیب/انقضا نیازمند ذکر دلیل است.");
        if (reason.Length > 500)
            return Bad("دلیل سند حذف نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");

        var kind = request.Kind?.Trim();
        var movementType = kind switch
        {
            "Expiry" or MovementTypes.ExpiryWriteOff => MovementTypes.ExpiryWriteOff,
            "Damage" or MovementTypes.DamageWriteOff => MovementTypes.DamageWriteOff,
            _ => null
        };
        if (movementType is null)
            return Bad("نوع سند حذف باید Expiry (انقضا) یا Damage (آسیب) باشد.");
        var expiryOnly = movementType == MovementTypes.ExpiryWriteOff;

        var keyError = InventoryService.ValidateIdempotencyKey(
            request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);
        if (normalizedKey is not null)
        {
            var replay = await InventoryService.FindReplayAsync(
                db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var warehouse = await InventoryService.ResolveWarehouseAsync(
                db, request.WarehouseId, cancellationToken);
            if (warehouse is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "انبار پیدا نشد.");
            if (!warehouse.IsActive)
                return Bad("این انبار غیرفعال است و سند حذف روی آن ثبت نمی‌شود.");
            if (warehouse.Type == WarehouseTypes.Transit)
                return Bad("سند حذف روی انبار در راه ثبت نمی‌شود؛ کسری انتقال با سند کسری همان انتقال ثبت می‌شود.");

            await InventoryService.LockWarehouseProductAsync(
                db, warehouse.Id, request.ProductId, cancellationToken);
            await ReservationService.ExpireOverdueCoreAsync(
                db, warehouse.Id, new[] { request.ProductId }, cancellationToken);
            if (normalizedKey is not null)
            {
                var replay = await InventoryService.FindReplayAsync(
                    db, normalizedKey, cancellationToken);
                if (replay is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == request.ProductId, cancellationToken);
            if (product is null)
                return new MovementResult(MovementStatus.NotFound,
                    Error: "کالا پیدا نشد.");

            var conversion = await InventoryService.ConvertToBaseAsync(
                db, product, request.Quantity, request.Unit, cancellationToken);
            if (conversion.Error is not null)
                return Bad(conversion.Error);

            List<InventoryBalance> balances;
            if (request.StockBatchId is not null)
            {
                var batch = await db.StockBatches.SingleOrDefaultAsync(
                    b => b.Id == request.StockBatchId && b.ProductId == product.Id,
                    cancellationToken);
                if (batch is null)
                    return new MovementResult(MovementStatus.NotFound,
                        Error: "بچ انتخابی پیدا نشد.");
                if (expiryOnly && !InventoryService.IsExpired(batch))
                    return Bad("سند حذف انقضا فقط برای بچ منقضی ثبت می‌شود؛ برای کالای آسیب‌دیده سند حذف آسیب بزنید.");
                var balance = await db.InventoryBalances
                    .Include(b => b.StockBatch)
                    .SingleOrDefaultAsync(b => b.WarehouseId == warehouse.Id
                        && b.ProductId == product.Id
                        && b.StockBatchId == batch.Id, cancellationToken);
                balances = balance is null ? new() : new() { balance };
            }
            else
            {
                // بدون بچ مشخص، نزدیک‌ترین انقضا اول حذف می‌شود؛ سند انقضا فقط
                // از بچ‌های منقضی برمی‌دارد.
                var all = await InventoryService.FefoBalancesAsync(
                    db, warehouse.Id, product.Id, includeExpired: true,
                    cancellationToken);
                balances = expiryOnly
                    ? all.Where(b => InventoryService.IsExpired(b.StockBatch!)).ToList()
                    : all;
            }

            // مقدار رزروشده قابل حذف نیست؛ اول رزرو آزاد می‌شود.
            var available = balances.Sum(
                b => Math.Max(0, b.Quantity - b.ReservedQuantity));
            if (available < conversion.BaseQuantity)
                return new MovementResult(MovementStatus.BadRequest,
                    Error: expiryOnly
                        ? "موجودی منقضی قابل حذف کافی نیست."
                        : "موجودی قابل حذف کافی نیست؛ مقدار رزروشده قابل حذف نیست.",
                    Available: available);

            var movements = new List<StockMovement>();
            var remaining = conversion.BaseQuantity;
            foreach (var balance in balances)
            {
                if (remaining <= 0)
                    break;
                var take = Math.Min(remaining,
                    Math.Max(0, balance.Quantity - balance.ReservedQuantity));
                if (take <= 0)
                    continue;
                balance.Quantity -= take;
                balance.UpdatedAt = DateTime.UtcNow;
                remaining -= take;
                var movement = InventoryService.NewMovement(
                    product, warehouse, balance.StockBatch!, "out", movementType,
                    take, balance.Quantity, reason,
                    request.Quantity, request.Unit ?? product.Unit,
                    InventoryService.LineKey(normalizedKey, movements.Count));
                movement.ReferenceType = "WriteOff";
                movements.Add(movement);
            }

            db.StockMovements.AddRange(movements);
            await db.SaveChangesAsync(cancellationToken);
            await InventoryService.SyncLegacyInventoryAsync(
                db, product.Id, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MovementResult(MovementStatus.Created, movements[0], product,
                Movements: movements);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var replay = await InventoryService.FindReplayAsync(
                db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
            throw;
        }
    }

    private static MovementResult Bad(string error) =>
        new(MovementStatus.BadRequest, Error: error);
}
