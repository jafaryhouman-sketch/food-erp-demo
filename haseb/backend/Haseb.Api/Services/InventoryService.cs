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
            var warehouse = await EnsureDefaultWarehouseAsync(db, cancellationToken);

            // قفل به‌ازای انبار + کالا است (سند طراحی بخش ۴) تا تخصیص و خروج
            // هم‌زمان روی بچ‌های یک کالا در یک انبار با هم تداخل نکنند.
            if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var lockKey = unchecked(warehouse.Id * 1000003 ^ productId);
                await db.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_xact_lock({0}, {1})",
                    new object[] { AdvisoryLockNamespace, lockKey },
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

            // فاز ۱: گردش دستی روی انبار اصلی و بچ قدیمی/سیستمی کالا ثبت می‌شود
            // تا داده با مدل جدید سازگار بماند؛ رسید بچ‌محور فاز ۲ است.
            var batch = await EnsureSystemBatchAsync(db, product, cancellationToken);
            var balance = await db.InventoryBalances.SingleOrDefaultAsync(
                b => b.WarehouseId == warehouse.Id && b.ProductId == productId
                    && b.StockBatchId == batch.Id, cancellationToken);
            if (balance is null)
            {
                balance = new InventoryBalance
                {
                    WarehouseId = warehouse.Id,
                    ProductId = productId,
                    StockBatchId = batch.Id,
                    Quantity = inventory.Quantity
                };
                db.InventoryBalances.Add(balance);
                await db.SaveChangesAsync(cancellationToken);
            }

            var newBalance = normalizedType == "in"
                ? balance.Quantity + quantity
                : balance.Quantity - quantity;

            if (newBalance < 0)
                return new MovementResult(MovementStatus.BadRequest,
                    Error: "موجودی کافی نیست.", Available: balance.Quantity);

            balance.Quantity = newBalance;
            balance.UpdatedAt = DateTime.UtcNow;
            // جدول موجودی قدیمی در دوره گذار با مجموع مانده‌ها همگام می‌ماند.
            inventory.Quantity = newBalance;
            inventory.UpdatedAt = DateTime.UtcNow;

            var movement = new StockMovement
            {
                ProductId = productId,
                Type = normalizedType,
                MovementType = normalizedType == "in"
                    ? MovementTypes.AdjustmentIn
                    : MovementTypes.AdjustmentOut,
                WarehouseId = warehouse.Id,
                StockBatchId = batch.Id,
                Quantity = quantity,
                BalanceAfter = newBalance,
                Description = description?.Trim(),
                OriginalQuantity = quantity,
                OriginalUnit = product.Unit,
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

        var hasBalance = await db.InventoryBalances
            .AnyAsync(b => b.ProductId == productId && b.Quantity != 0, cancellationToken);
        if (hasMovements || hasBalance || (inventory is not null && inventory.Quantity != 0))
            return DeleteProductStatus.Conflict;

        // رکوردهای صفر و بدون سابقه، سابقه محسوب نمی‌شوند و همراه کالا حذف می‌شوند.
        db.InventoryBalances.RemoveRange(
            await db.InventoryBalances.Where(b => b.ProductId == productId).ToListAsync(cancellationToken));
        db.WarehouseProductSettings.RemoveRange(
            await db.WarehouseProductSettings.Where(x => x.ProductId == productId).ToListAsync(cancellationToken));
        db.ProductUnitConversions.RemoveRange(
            await db.ProductUnitConversions.Where(x => x.ProductId == productId).ToListAsync(cancellationToken));
        db.StockBatches.RemoveRange(
            await db.StockBatches.Where(b => b.ProductId == productId).ToListAsync(cancellationToken));
        if (inventory is not null)
            db.Inventories.Remove(inventory);

        db.Products.Remove(product);
        await db.SaveChangesAsync(cancellationToken);
        return DeleteProductStatus.Deleted;
    }

    // انبار اصلی پیش‌فرض؛ در PostgreSQL با Migration ساخته می‌شود و اینجا برای
    // دیتابیس تازه و تست‌ها تضمین می‌شود.
    public static async Task<Warehouse> EnsureDefaultWarehouseAsync(
        HasebDbContext db, CancellationToken cancellationToken = default)
    {
        var warehouse = await db.Warehouses
            .Where(w => w.Code == "MAIN")
            .OrderBy(w => w.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (warehouse is not null)
            return warehouse;

        var company = await db.Companies.OrderBy(c => c.Id).FirstOrDefaultAsync(cancellationToken);
        if (company is null)
        {
            company = new Company { Name = "شرکت پیش‌فرض" };
            db.Companies.Add(company);
            await db.SaveChangesAsync(cancellationToken);
        }

        var branch = await db.Branches
            .Where(b => b.CompanyId == company.Id)
            .OrderBy(b => b.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (branch is null)
        {
            branch = new Branch { CompanyId = company.Id, Name = "شعبه اصلی" };
            db.Branches.Add(branch);
            await db.SaveChangesAsync(cancellationToken);
        }

        warehouse = new Warehouse
        {
            BranchId = branch.Id,
            Code = "MAIN",
            Name = "انبار اصلی",
            Type = WarehouseTypes.Main
        };
        db.Warehouses.AddRange(
            warehouse,
            new Warehouse { BranchId = branch.Id, Code = "QUARANTINE", Name = "انبار قرنطینه", Type = WarehouseTypes.Quarantine },
            new Warehouse { BranchId = branch.Id, Code = "TRANSIT", Name = "انبار در راه", Type = WarehouseTypes.Transit });
        await db.SaveChangesAsync(cancellationToken);
        return warehouse;
    }

    // بچ قدیمی/سیستمی کالا برای دوره گذار فاز ۱.
    private static async Task<StockBatch> EnsureSystemBatchAsync(
        HasebDbContext db, Product product, CancellationToken cancellationToken)
    {
        var batch = await db.StockBatches
            .Where(b => b.ProductId == product.Id && (b.IsLegacy || b.BatchCode == "SYSTEM"))
            .OrderBy(b => b.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (batch is not null)
            return batch;

        batch = new StockBatch
        {
            ProductId = product.Id,
            BatchCode = product.TrackBatch ? "LEGACY" : "SYSTEM",
            IsLegacy = product.TrackBatch,
            ReceivedAt = DateTime.UtcNow
        };
        db.StockBatches.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        return batch;
    }

    private static Task<StockMovement?> FindByIdempotencyKeyAsync(
        HasebDbContext db, string key, CancellationToken cancellationToken) =>
        db.StockMovements
            .Include(m => m.Product)
            .SingleOrDefaultAsync(m => m.IdempotencyKey == key, cancellationToken);
}
