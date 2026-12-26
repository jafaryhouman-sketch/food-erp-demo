using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

public enum MovementStatus
{
    Created,
    Replayed,
    NotFound,
    BadRequest
}

public record MovementResult(
    MovementStatus Status,
    StockMovement? Movement = null,
    Product? Product = null,
    string? Error = null,
    decimal? Available = null);

public enum DeleteProductStatus
{
    Deleted,
    NotFound,
    Conflict
}

/// <summary>
/// منطق اصلی انبار و حذف کالا، جدا از endpointها تا قابل تست باشد.
/// </summary>
public static class InventoryService
{
    // فضای نام ثابت برای قفل مشورتی PostgreSQL تا با قفل‌های دیگر تداخل نکند.
    private const int AdvisoryLockNamespace = 727001;

    public static async Task<MovementResult> CreateMovementAsync(
        HasebDbContext db,
        int productId,
        string? type,
        decimal quantity,
        string? description,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (productId <= 0 || quantity <= 0)
            return new MovementResult(MovementStatus.BadRequest,
                Error: "شناسه کالا و مقدار باید معتبر و مثبت باشند.");

        if ((description?.Trim().Length ?? 0) > 500)
            return new MovementResult(MovementStatus.BadRequest,
                Error: "شرح گردش نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");

        var normalizedType = type?.Trim().ToLowerInvariant();
        if (normalizedType is not ("in" or "out"))
            return new MovementResult(MovementStatus.BadRequest,
                Error: "نوع گردش باید in یا out باشد.");

        var normalizedKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? null
            : idempotencyKey.Trim();
        if (normalizedKey is { Length: > 100 })
            return new MovementResult(MovementStatus.BadRequest,
                Error: "کلید Idempotency نمی‌تواند بیشتر از ۱۰۰ نویسه باشد.");

        // درخواست تکراری با همان کلید، همان گردش قبلی را برمی‌گرداند
        // و موجودی را دوباره تغییر نمی‌دهد.
        if (normalizedKey is not null)
        {
            var existing = await FindByIdempotencyKeyAsync(db, normalizedKey, cancellationToken);
            if (existing is not null)
                return new MovementResult(MovementStatus.Replayed, existing, existing.Product);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // گردش‌های یک کالا پشت سر هم اجرا می‌شوند تا دو خروج هم‌زمان
            // نتوانند هر دو از موجودی یکسان کم کنند (جلوگیری از فروش بیش از موجودی).
            if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                await db.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_xact_lock({0}, {1})",
                    new object[] { AdvisoryLockNamespace, productId },
                    cancellationToken);
            }

            // پس از گرفتن قفل دوباره بررسی می‌کنیم؛ شاید درخواست هم‌زمان دیگری
            // با همان کلید زودتر ثبت شده باشد.
            if (normalizedKey is not null)
            {
                var existing = await FindByIdempotencyKeyAsync(db, normalizedKey, cancellationToken);
                if (existing is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new MovementResult(MovementStatus.Replayed, existing, existing.Product);
                }
            }

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == productId, cancellationToken);
            if (product is null)
                return new MovementResult(MovementStatus.NotFound, Error: "کالا پیدا نشد.");

            var inventory = await db.Inventories.SingleOrDefaultAsync(
                i => i.ProductId == productId, cancellationToken);
            if (inventory is null)
            {
                inventory = new Inventory { ProductId = productId, Quantity = 0 };
                db.Inventories.Add(inventory);
                await db.SaveChangesAsync(cancellationToken);
            }

            var newBalance = normalizedType == "in"
                ? inventory.Quantity + quantity
                : inventory.Quantity - quantity;

            if (newBalance < 0)
                return new MovementResult(MovementStatus.BadRequest,
                    Error: "موجودی کافی نیست.", Available: inventory.Quantity);

            inventory.Quantity = newBalance;
            inventory.UpdatedAt = DateTime.UtcNow;

            var movement = new StockMovement
            {
                ProductId = productId,
                Type = normalizedType,
                Quantity = quantity,
                BalanceAfter = newBalance,
                Description = description?.Trim(),
                IdempotencyKey = normalizedKey,
                CreatedAt = DateTime.UtcNow
            };

            db.StockMovements.Add(movement);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new MovementResult(MovementStatus.Created, movement, product);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            // اگر دو درخواست با یک کلید هم‌زمان رسیدند و ایندکس یکتا جلوی دومی را گرفت،
            // همان گردش ثبت‌شده اول را برمی‌گردانیم.
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var existing = await FindByIdempotencyKeyAsync(db, normalizedKey, cancellationToken);
            if (existing is not null)
                return new MovementResult(MovementStatus.Replayed, existing, existing.Product);
            throw;
        }
    }

    public static async Task<DeleteProductStatus> DeleteProductAsync(
        HasebDbContext db,
        int productId,
        CancellationToken cancellationToken = default)
    {
        var product = await db.Products.FindAsync(new object[] { productId }, cancellationToken);
        if (product is null)
            return DeleteProductStatus.NotFound;

        // کالای دارای سابقه گردش یا موجودی واقعی حذف نمی‌شود؛
        // کاربر باید آن را غیرفعال کند تا تاریخچه انبار حفظ شود.
        var hasMovements = await db.StockMovements
            .AnyAsync(m => m.ProductId == productId, cancellationToken);
        var inventory = await db.Inventories
            .SingleOrDefaultAsync(i => i.ProductId == productId, cancellationToken);

        if (hasMovements || (inventory is not null && inventory.Quantity != 0))
            return DeleteProductStatus.Conflict;

        // رکورد موجودی صفر بدون هیچ گردشی، سابقه محسوب نمی‌شود و همراه کالا حذف می‌شود.
        if (inventory is not null)
            db.Inventories.Remove(inventory);

        db.Products.Remove(product);
        await db.SaveChangesAsync(cancellationToken);
        return DeleteProductStatus.Deleted;
    }

    private static Task<StockMovement?> FindByIdempotencyKeyAsync(
        HasebDbContext db, string key, CancellationToken cancellationToken) =>
        db.StockMovements
            .Include(m => m.Product)
            .SingleOrDefaultAsync(m => m.IdempotencyKey == key, cancellationToken);
}
