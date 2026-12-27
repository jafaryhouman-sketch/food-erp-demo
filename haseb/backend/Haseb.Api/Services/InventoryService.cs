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
    decimal? Available = null,
    IReadOnlyList<StockMovement>? Movements = null);

public enum DeleteProductStatus
{
    Deleted,
    NotFound,
    Conflict
}

/// <summary>
/// درخواست رسید بچ‌محور (فاز ۲): ورود کالا به یک انبار با کد بچ، تاریخ انقضا،
/// هزینه واحد و تبدیل واحد به واحد پایه.
/// </summary>
public record ReceiptRequest(
    int ProductId,
    int? WarehouseId,
    decimal Quantity,
    string? Unit,
    string? BatchCode,
    DateOnly? ProductionDate,
    DateOnly? ExpiryDate,
    decimal? UnitCost,
    int? SupplierId,
    string? Description,
    string? IdempotencyKey);

/// <summary>
/// منطق اصلی انبار و حذف کالا، جدا از endpointها تا قابل تست باشد.
/// </summary>
public static class InventoryService
{
    // فضای نام ثابت برای قفل مشورتی PostgreSQL تا با قفل‌های دیگر تداخل نکند.
    private const int AdvisoryLockNamespace = 727001;

    /// <summary>
    /// گردش دستی ورود/خروج. خروج بدون بچ مشخص با تخصیص FEFO روی بچ‌های انبار
    /// انجام می‌شود و برای هر بچ یک گردش جدا ثبت می‌شود؛ بچ منقضی در خروج
    /// شرکت نمی‌کند و بچ بدون تاریخ (قدیمی) آخر صف است.
    /// </summary>
    public static async Task<MovementResult> CreateMovementAsync(
        HasebDbContext db,
        int productId,
        string? type,
        decimal quantity,
        string? description,
        string? idempotencyKey,
        int? warehouseId = null,
        int? stockBatchId = null,
        string? unit = null,
        CancellationToken cancellationToken = default)
    {
        if (productId <= 0 || quantity <= 0)
            return Bad("شناسه کالا و مقدار باید معتبر و مثبت باشند.");
        if ((description?.Trim().Length ?? 0) > 500)
            return Bad("شرح گردش نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");

        var normalizedType = type?.Trim().ToLowerInvariant();
        if (normalizedType is not ("in" or "out"))
            return Bad("نوع گردش باید in یا out باشد.");

        var keyError = ValidateIdempotencyKey(idempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);

        if (normalizedKey is not null)
        {
            var replay = await FindReplayAsync(db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var warehouse = await ResolveWarehouseAsync(db, warehouseId, cancellationToken);
            if (warehouse is null)
                return new MovementResult(MovementStatus.NotFound, Error: "انبار پیدا نشد.");
            if (!warehouse.IsActive)
                return Bad("این انبار غیرفعال است و گردش روی آن ثبت نمی‌شود.");
            // موجودی در راه فقط با سند انتقال جابه‌جا می‌شود و خروج از قرنطینه
            // فقط با سند برگشت به انبار اصلی یا سند حذف است (فاز ۴).
            if (warehouse.Type == WarehouseTypes.Transit)
                return Bad("گردش دستی روی انبار در راه مجاز نیست؛ موجودی در راه فقط با سند انتقال جابه‌جا می‌شود.");
            if (warehouse.Type == WarehouseTypes.Quarantine && normalizedType == "out")
                return Bad("خروج از قرنطینه فقط با سند برگشت به انبار اصلی یا سند حذف آسیب/انقضا انجام می‌شود.");

            await LockWarehouseProductAsync(db, warehouse.Id, productId, cancellationToken);

            // رزرو منقضی این کالا پیش از محاسبه‌ی موجودی قابل فروش آزاد می‌شود.
            await ReservationService.ExpireOverdueCoreAsync(
                db, warehouse.Id, new[] { productId }, cancellationToken);

            if (normalizedKey is not null)
            {
                var replay = await FindReplayAsync(db, normalizedKey, cancellationToken);
                if (replay is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == productId, cancellationToken);
            if (product is null)
                return new MovementResult(MovementStatus.NotFound, Error: "کالا پیدا نشد.");

            var conversion = await ConvertToBaseAsync(db, product, quantity, unit, cancellationToken);
            if (conversion.Error is not null)
                return Bad(conversion.Error);
            var baseQuantity = conversion.BaseQuantity;

            var movements = new List<StockMovement>();
            if (normalizedType == "in")
            {
                StockBatch batch;
                if (stockBatchId is not null)
                {
                    var chosen = await db.StockBatches.SingleOrDefaultAsync(
                        b => b.Id == stockBatchId && b.ProductId == productId, cancellationToken);
                    if (chosen is null)
                        return new MovementResult(MovementStatus.NotFound, Error: "بچ انتخابی پیدا نشد.");
                    if (IsExpired(chosen) && warehouse.Type != WarehouseTypes.Quarantine)
                        return Bad("بچ انتخابی منقضی شده است و ورود آن فقط به انبار قرنطینه مجاز است.");
                    batch = chosen;
                }
                else
                {
                    batch = await EnsureSystemBatchAsync(db, product, cancellationToken);
                }

                var balance = await EnsureBalanceAsync(db, warehouse.Id, productId, batch.Id, cancellationToken);
                balance.Quantity += baseQuantity;
                balance.UpdatedAt = DateTime.UtcNow;
                movements.Add(NewMovement(product, warehouse, batch, "in",
                    MovementTypes.AdjustmentIn, baseQuantity, balance.Quantity,
                    description, quantity, unit ?? product.Unit, normalizedKey));
            }
            else
            {
                var issue = await IssueFefoAsync(db, product, warehouse, baseQuantity,
                    stockBatchId, description, quantity, unit ?? product.Unit,
                    normalizedKey, MovementTypes.AdjustmentOut, cancellationToken);
                if (issue.Error is not null)
                    return issue.Error;
                movements.AddRange(issue.Movements);
            }

            db.StockMovements.AddRange(movements);
            await db.SaveChangesAsync(cancellationToken);
            await SyncLegacyInventoryAsync(db, productId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new MovementResult(MovementStatus.Created, movements[0], product,
                Movements: movements);
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var replay = await FindReplayAsync(db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
            throw;
        }
    }

    /// <summary>
    /// رسید بچ‌محور: بچ ساخته یا بازیابی می‌شود، مانده و گردش غیرقابل ویرایش
    /// در یک تراکنش ثبت می‌شوند و تکرار با همان کلید، رسید قبلی را برمی‌گرداند.
    /// </summary>
    public static async Task<MovementResult> CreateReceiptAsync(
        HasebDbContext db,
        ReceiptRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ProductId <= 0 || request.Quantity <= 0)
            return Bad("شناسه کالا و مقدار رسید باید معتبر و مثبت باشند.");
        if ((request.Description?.Trim().Length ?? 0) > 500)
            return Bad("شرح رسید نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.");
        if (request.UnitCost is < 0)
            return Bad("هزینه واحد نمی‌تواند منفی باشد.");
        if (request.ProductionDate is not null && request.ExpiryDate is not null
            && request.ProductionDate > request.ExpiryDate)
            return Bad("تاریخ تولید نمی‌تواند بعد از تاریخ انقضا باشد.");

        var keyError = ValidateIdempotencyKey(request.IdempotencyKey, out var normalizedKey);
        if (keyError is not null)
            return Bad(keyError);

        if (normalizedKey is not null)
        {
            var replay = await FindReplayAsync(db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var warehouse = await ResolveWarehouseAsync(db, request.WarehouseId, cancellationToken);
            if (warehouse is null)
                return new MovementResult(MovementStatus.NotFound, Error: "انبار پیدا نشد.");
            if (!warehouse.IsActive)
                return Bad("این انبار غیرفعال است و رسید روی آن ثبت نمی‌شود.");
            if (warehouse.Type == WarehouseTypes.Transit)
                return Bad("رسید مستقیم به انبار در راه مجاز نیست؛ کالا اول وارد انبار اصلی یا قرنطینه می‌شود.");

            await LockWarehouseProductAsync(db, warehouse.Id, request.ProductId, cancellationToken);

            if (normalizedKey is not null)
            {
                var replay = await FindReplayAsync(db, normalizedKey, cancellationToken);
                if (replay is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            var product = await db.Products.SingleOrDefaultAsync(
                p => p.Id == request.ProductId, cancellationToken);
            if (product is null)
                return new MovementResult(MovementStatus.NotFound, Error: "کالا پیدا نشد.");
            if (!product.IsActive)
                return Bad("کالای غیرفعال قابل رسید نیست؛ ابتدا آن را فعال کنید.");

            // تأمین‌کننده‌ی رسید از فاز A خرید مرجع واقعی است؛ شناسه‌ی
            // ناموجود یا تأمین‌کننده‌ی غیرفعال رسید را می‌بندد.
            if (request.SupplierId is not null)
            {
                var supplier = await db.Suppliers.AsNoTracking()
                    .SingleOrDefaultAsync(s => s.Id == request.SupplierId,
                        cancellationToken);
                if (supplier is null)
                    return new MovementResult(MovementStatus.NotFound,
                        Error: "تأمین‌کننده‌ی رسید پیدا نشد.");
                if (!supplier.IsActive)
                    return Bad("تأمین‌کننده‌ی رسید غیرفعال است؛ اول تأمین‌کننده را فعال کنید.");
            }

            var conversion = await ConvertToBaseAsync(
                db, product, request.Quantity, request.Unit, cancellationToken);
            if (conversion.Error is not null)
                return Bad(conversion.Error);

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            StockBatch batch;
            if (product.TrackBatch)
            {
                var batchCode = request.BatchCode?.Trim();
                if (string.IsNullOrWhiteSpace(batchCode))
                    return Bad("این کالا بچ‌محور است و کد بچ الزامی است.");
                if (batchCode.Length > 100)
                    return Bad("کد بچ نمی‌تواند بیشتر از ۱۰۰ نویسه باشد.");
                if (product.TrackExpiry && request.ExpiryDate is null)
                    return Bad("این کالا تاریخ‌دار است و تاریخ انقضا در رسید الزامی است.");

                // رسید کالای از قبل منقضی ممنوع است، مگر مستقیم به قرنطینه و با دلیل.
                if (request.ExpiryDate is not null && request.ExpiryDate < today)
                {
                    if (warehouse.Type != WarehouseTypes.Quarantine)
                        return Bad("رسید کالای منقضی به انبار اصلی ممنوع است؛ فقط با دلیل به قرنطینه وارد می‌شود.");
                    if (string.IsNullOrWhiteSpace(request.Description))
                        return Bad("ورود کالای منقضی به قرنطینه نیازمند ذکر دلیل است.");
                }

                batch = await db.StockBatches.SingleOrDefaultAsync(
                    b => b.ProductId == product.Id && b.BatchCode == batchCode
                        && b.ExpiryDate == request.ExpiryDate, cancellationToken)
                    ?? new StockBatch
                    {
                        ProductId = product.Id,
                        BatchCode = batchCode,
                        ProductionDate = request.ProductionDate,
                        ExpiryDate = request.ExpiryDate,
                        SupplierId = request.SupplierId,
                        ReceivedAt = DateTime.UtcNow,
                        UnitCost = request.UnitCost
                    };
                if (batch.Id == 0)
                {
                    db.StockBatches.Add(batch);
                    await db.SaveChangesAsync(cancellationToken);
                }
                else
                {
                    // رسید دوم همان بچ به همان رکورد وصل می‌شود؛ هزینه و تأمین‌کننده
                    // فقط اگر قبلاً خالی بوده‌اند کامل می‌شوند تا سابقه عوض نشود.
                    batch.UnitCost ??= request.UnitCost;
                    batch.SupplierId ??= request.SupplierId;
                    batch.ProductionDate ??= request.ProductionDate;
                    batch.IsActive = true;
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(request.BatchCode) || request.ExpiryDate is not null)
                    return Bad("این کالا بچ‌محور نیست؛ کد بچ و تاریخ انقضا برای آن ثبت نمی‌شود.");
                batch = await EnsureSystemBatchAsync(db, product, cancellationToken);
                if (request.UnitCost is not null)
                    batch.UnitCost = request.UnitCost;
            }

            var balance = await EnsureBalanceAsync(
                db, warehouse.Id, product.Id, batch.Id, cancellationToken);
            balance.Quantity += conversion.BaseQuantity;
            balance.UpdatedAt = DateTime.UtcNow;

            var movement = NewMovement(product, warehouse, batch, "in",
                MovementTypes.PurchaseReceipt, conversion.BaseQuantity, balance.Quantity,
                request.Description, request.Quantity, request.Unit ?? product.Unit,
                normalizedKey);
            movement.ReferenceType = "PurchaseReceipt";

            db.StockMovements.Add(movement);
            await db.SaveChangesAsync(cancellationToken);
            await SyncLegacyInventoryAsync(db, product.Id, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new MovementResult(MovementStatus.Created, movement, product,
                Movements: new[] { movement });
        }
        catch (DbUpdateException) when (normalizedKey is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var replay = await FindReplayAsync(db, normalizedKey, cancellationToken);
            if (replay is not null)
                return replay;
            throw;
        }
    }

    // خروج FEFO: نزدیک‌ترین انقضا اول، بچ بدون تاریخ آخر، در تساوی قدیمی‌ترین رسید.
    // بچ منقضی و مقدار رزروشده در موجودی قابل فروش حساب نمی‌شوند.
    private static async Task<(List<StockMovement> Movements, MovementResult? Error)> IssueFefoAsync(
        HasebDbContext db, Product product, Warehouse warehouse, decimal baseQuantity,
        int? stockBatchId, string? description, decimal originalQuantity, string originalUnit,
        string? idempotencyKey, string movementType, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var balances = await db.InventoryBalances
            .Include(b => b.StockBatch)
            .Where(b => b.WarehouseId == warehouse.Id && b.ProductId == product.Id)
            .ToListAsync(cancellationToken);

        if (stockBatchId is not null)
        {
            var chosen = balances.SingleOrDefault(b => b.StockBatchId == stockBatchId);
            var batch = chosen?.StockBatch ?? await db.StockBatches.SingleOrDefaultAsync(
                b => b.Id == stockBatchId && b.ProductId == product.Id, cancellationToken);
            if (batch is null)
                return (new(), new MovementResult(MovementStatus.NotFound, Error: "بچ انتخابی پیدا نشد."));
            if (IsExpired(batch, today))
                return (new(), Bad("بچ انتخابی منقضی شده است و قابل فروش نیست."));
            balances = chosen is null ? new() : new() { chosen };
        }
        else
        {
            balances = balances
                .Where(b => b.StockBatch!.IsActive && !IsExpired(b.StockBatch, today))
                .OrderBy(b => b.StockBatch!.ExpiryDate is null)
                .ThenBy(b => b.StockBatch!.ExpiryDate)
                .ThenBy(b => b.StockBatch!.ReceivedAt)
                .ThenBy(b => b.StockBatchId)
                .ToList();
        }

        var available = balances.Sum(b => Math.Max(0, b.Quantity - b.ReservedQuantity));
        if (available < baseQuantity)
            return (new(), new MovementResult(MovementStatus.BadRequest,
                Error: "موجودی قابل فروش کافی نیست.", Available: available));

        var movements = new List<StockMovement>();
        var remaining = baseQuantity;
        foreach (var balance in balances)
        {
            if (remaining <= 0)
                break;
            var take = Math.Min(remaining, Math.Max(0, balance.Quantity - balance.ReservedQuantity));
            if (take <= 0)
                continue;

            balance.Quantity -= take;
            balance.UpdatedAt = DateTime.UtcNow;
            remaining -= take;

            // کلید سند روی گردش اول است و خط‌های بعدی پسوند شماره می‌گیرند تا
            // ایندکس یکتا حفظ شود و تکرار درخواست همه‌ی خط‌ها را برگرداند.
            var lineKey = idempotencyKey is null
                ? null
                : movements.Count == 0 ? idempotencyKey : $"{idempotencyKey}#{movements.Count + 1}";
            movements.Add(NewMovement(product, warehouse, balance.StockBatch!, "out",
                movementType, take, balance.Quantity, description,
                originalQuantity, originalUnit, lineKey));
        }

        return (movements, null);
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
        // کالای دارای ردیف لیست قیمت هم حذف نمی‌شود تا لیست قیمت بی‌صدا ناقص نشود.
        var hasPriceItems = await db.PriceListItems
            .AnyAsync(i => i.ProductId == productId, cancellationToken);
        // کالای دارای ردیف سفارش هم حذف نمی‌شود تا سند فروش ناقص نشود (فاز B).
        var hasOrderLines = await db.SalesOrderLines
            .AnyAsync(l => l.ProductId == productId, cancellationToken);
        // کالای دارای ردیف سفارش خرید هم حذف نمی‌شود تا سند خرید ناقص نشود
        // (فاز A خرید).
        var hasPurchaseOrderLines = await db.PurchaseOrderLines
            .AnyAsync(l => l.ProductId == productId, cancellationToken);
        // ردیف رسید/فاکتور خرید هم سابقه است (فاز B خرید).
        var hasPurchaseDocumentLines =
            await db.PurchaseReceiptLines.AnyAsync(
                l => l.ProductId == productId, cancellationToken)
            || await db.PurchaseInvoiceLines.AnyAsync(
                l => l.ProductId == productId, cancellationToken)
            || await db.PurchaseReturnLines.AnyAsync(
                l => l.ProductId == productId, cancellationToken);
        if (hasMovements || hasBalance || hasPriceItems || hasOrderLines
            || hasPurchaseOrderLines || hasPurchaseDocumentLines
            || (inventory is not null && inventory.Quantity != 0))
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
    // موجودیت trackedای که در دیتابیس نیست (مثلاً seed انبار پیش‌فرض
    // داخل تراکنشی ساخته و بعد rollback شده، ولی نمونه‌اش با شناسه‌ی
    // گرفته‌شده در ChangeTracker مانده) جدا می‌شود تا ساخت دوباره با
    // همان شناسه به تعارض ردیابی نخورد.
    private static async Task DetachStaleTrackedAsync<T>(
        HasebDbContext db, Func<T, int> idOf,
        CancellationToken cancellationToken) where T : class
    {
        var entries = db.ChangeTracker.Entries<T>()
            .Where(e => idOf(e.Entity) > 0).ToList();
        if (entries.Count == 0)
            return;
        var ids = entries.Select(e => idOf(e.Entity)).ToList();
        var existing = await db.Set<T>().AsNoTracking()
            .Where(e => ids.Contains(EF.Property<int>(e, "Id")))
            .Select(e => EF.Property<int>(e, "Id"))
            .ToListAsync(cancellationToken);
        foreach (var entry in entries.Where(
                     e => !existing.Contains(idOf(e.Entity))))
            entry.State = EntityState.Detached;
    }

    public static async Task<Warehouse> EnsureDefaultWarehouseAsync(
        HasebDbContext db, CancellationToken cancellationToken = default)
    {
        await DetachStaleTrackedAsync<Company>(
            db, c => c.Id, cancellationToken);
        await DetachStaleTrackedAsync<Branch>(
            db, b => b.Id, cancellationToken);
        await DetachStaleTrackedAsync<Warehouse>(
            db, w => w.Id, cancellationToken);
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

        // کاربر شعبه‌دار: انبار پیش‌فرض همان شعبه‌ی خودش است.
        var branch = await db.Branches
            .Where(b => b.CompanyId == company.Id
                && (db.BranchScopeId == null
                    || b.Id == db.BranchScopeId))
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

    internal static async Task<Warehouse?> ResolveWarehouseAsync(
        HasebDbContext db, int? warehouseId, CancellationToken cancellationToken)
    {
        // ساخت انبارهای پیش‌فرض برای دیتابیس تازه/تست؛ در محیط واقعی Migration آن‌ها را ساخته است.
        var main = await EnsureDefaultWarehouseAsync(db, cancellationToken);
        if (warehouseId is null)
            return main;
        return await db.Warehouses.SingleOrDefaultAsync(
            w => w.Id == warehouseId, cancellationToken);
    }

    // قفل به‌ازای انبار + کالا است (سند طراحی بخش ۴) تا تخصیص FEFO و خروج
    // هم‌زمان روی بچ‌های یک کالا در یک انبار با هم تداخل نکنند.
    internal static async Task LockWarehouseProductAsync(
        HasebDbContext db, int warehouseId, int productId, CancellationToken cancellationToken)
    {
        if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true)
            return;
        var lockKey = unchecked(warehouseId * 1000003 ^ productId);
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { AdvisoryLockNamespace, lockKey },
            cancellationToken);
    }

    // تبدیل مقدار سند به واحد پایه؛ مقدار ذخیره‌شده همیشه واحد پایه است و
    // مقدار و واحد اصلی روی گردش نگه داشته می‌شود.
    internal static async Task<(decimal BaseQuantity, string? Error)> ConvertToBaseAsync(
        HasebDbContext db, Product product, decimal quantity, string? unit,
        CancellationToken cancellationToken)
    {
        var normalizedUnit = string.IsNullOrWhiteSpace(unit) ? product.Unit : unit.Trim();
        if (normalizedUnit == product.Unit)
            return (quantity, null);

        var conversion = await db.ProductUnitConversions.SingleOrDefaultAsync(
            c => c.ProductId == product.Id && c.UnitName == normalizedUnit, cancellationToken);
        if (conversion is null)
            return (0, $"برای واحد «{normalizedUnit}» تبدیل واحدی برای این کالا تعریف نشده است.");
        if (conversion.FactorToBase <= 0)
            return (0, "ضریب تبدیل واحد این کالا معتبر نیست.");
        return (quantity * conversion.FactorToBase, null);
    }

    // قفل چند انبار+کالا با ترتیب ثابت (شناسه انبار، بعد شناسه کالا) تا عملیات
    // چندانباره‌ی فاز ۴ (انتقال، برگشت از قرنطینه) بن‌بست نسازد.
    internal static async Task LockWarehouseProductsAsync(
        HasebDbContext db, IEnumerable<(int WarehouseId, int ProductId)> pairs,
        CancellationToken cancellationToken)
    {
        foreach (var (warehouseId, productId) in pairs
            .Distinct().OrderBy(p => p.WarehouseId).ThenBy(p => p.ProductId))
            await LockWarehouseProductAsync(db, warehouseId, productId, cancellationToken);
    }

    // کلید سند روی گردش اول است و خط‌های بعدی پسوند شماره می‌گیرند تا ایندکس
    // یکتا حفظ شود و تکرار درخواست همه‌ی خط‌ها را برگرداند.
    internal static string? LineKey(string? idempotencyKey, int lineIndex) =>
        idempotencyKey is null
            ? null
            : lineIndex == 0 ? idempotencyKey : $"{idempotencyKey}#{lineIndex + 1}";

    // مانده‌های یک کالا در یک انبار به ترتیب FEFO: نزدیک‌ترین انقضا اول، بچ
    // بدون تاریخ آخر، در تساوی قدیمی‌ترین رسید. بچ منقضی فقط وقتی می‌آید که
    // سند حذف انقضا یا انتقال به قرنطینه صریحاً بخواهد.
    internal static async Task<List<InventoryBalance>> FefoBalancesAsync(
        HasebDbContext db, int warehouseId, int productId, bool includeExpired,
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var balances = await db.InventoryBalances
            .Include(b => b.StockBatch)
            .Where(b => b.WarehouseId == warehouseId && b.ProductId == productId)
            .ToListAsync(cancellationToken);
        return balances
            .Where(b => b.StockBatch!.IsActive
                && (includeExpired || !IsExpired(b.StockBatch, today)))
            .OrderBy(b => b.StockBatch!.ExpiryDate is null)
            .ThenBy(b => b.StockBatch!.ExpiryDate)
            .ThenBy(b => b.StockBatch!.ReceivedAt)
            .ThenBy(b => b.StockBatchId)
            .ToList();
    }

    // انبار پیش‌فرض یک نوع (قرنطینه/در راه) یا انبار مشخص‌شده از همان نوع.
    internal static async Task<Warehouse?> ResolveTypedWarehouseAsync(
        HasebDbContext db, int? warehouseId, string type, string defaultCode,
        CancellationToken cancellationToken)
    {
        await EnsureDefaultWarehouseAsync(db, cancellationToken);
        if (warehouseId is not null)
            return await db.Warehouses.SingleOrDefaultAsync(
                w => w.Id == warehouseId && w.Type == type, cancellationToken);
        return await db.Warehouses
            .Where(w => w.Type == type && w.IsActive)
            .OrderByDescending(w => w.Code == defaultCode)
            .ThenBy(w => w.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    internal static async Task<InventoryBalance> EnsureBalanceAsync(
        HasebDbContext db, int warehouseId, int productId, int batchId,
        CancellationToken cancellationToken)
    {
        var balance = await db.InventoryBalances.SingleOrDefaultAsync(
            b => b.WarehouseId == warehouseId && b.ProductId == productId
                && b.StockBatchId == batchId, cancellationToken);
        if (balance is not null)
            return balance;

        balance = new InventoryBalance
        {
            WarehouseId = warehouseId,
            ProductId = productId,
            StockBatchId = batchId,
            Quantity = 0
        };
        db.InventoryBalances.Add(balance);
        await db.SaveChangesAsync(cancellationToken);
        return balance;
    }

    // جدول موجودی قدیمی در دوره گذار، مجموع مانده‌های انبار اصلی را نگه می‌دارد
    // تا نمای فعلی موجودی بدون تغییر رفتار کار کند.
    internal static async Task SyncLegacyInventoryAsync(
        HasebDbContext db, int productId, CancellationToken cancellationToken)
    {
        var main = await db.Warehouses.Where(w => w.Code == "MAIN")
            .OrderBy(w => w.Id).FirstOrDefaultAsync(cancellationToken);
        if (main is null)
            return;

        var total = await db.InventoryBalances
            .Where(b => b.WarehouseId == main.Id && b.ProductId == productId)
            .SumAsync(b => (decimal?)b.Quantity, cancellationToken) ?? 0;

        var inventory = await db.Inventories.SingleOrDefaultAsync(
            i => i.ProductId == productId, cancellationToken);
        if (inventory is null)
        {
            inventory = new Inventory { ProductId = productId };
            db.Inventories.Add(inventory);
        }
        inventory.Quantity = total;
        inventory.UpdatedAt = DateTime.UtcNow;
    }

    internal static StockMovement NewMovement(
        Product product, Warehouse warehouse, StockBatch batch, string type,
        string movementType, decimal baseQuantity, decimal balanceAfter,
        string? description, decimal originalQuantity, string originalUnit,
        string? idempotencyKey) => new()
    {
        ProductId = product.Id,
        Type = type,
        MovementType = movementType,
        WarehouseId = warehouse.Id,
        StockBatchId = batch.Id,
        Quantity = baseQuantity,
        BalanceAfter = balanceAfter,
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
        OriginalQuantity = originalQuantity,
        OriginalUnit = originalUnit,
        IdempotencyKey = idempotencyKey,
        CreatedAt = DateTime.UtcNow,
        Product = product,
        Warehouse = warehouse,
        StockBatch = batch
    };

    internal static bool IsExpired(StockBatch batch, DateOnly? today = null) =>
        batch.ExpiryDate is not null
        && batch.ExpiryDate < (today ?? DateOnly.FromDateTime(DateTime.UtcNow));

    private static MovementResult Bad(string error) =>
        new(MovementStatus.BadRequest, Error: error);

    internal static string? ValidateIdempotencyKey(string? idempotencyKey, out string? normalized)
    {
        normalized = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (normalized is { Length: > 100 })
            return "کلید Idempotency نمی‌تواند بیشتر از ۱۰۰ نویسه باشد.";
        if (normalized?.Contains('#') == true)
            return "کلید Idempotency نمی‌تواند شامل نویسه # باشد.";
        return null;
    }

    // درخواست تکراری با همان کلید، همان سند قبلی (همه‌ی خط‌هایش) را برمی‌گرداند
    // و موجودی را دوباره تغییر نمی‌دهد.
    internal static async Task<MovementResult?> FindReplayAsync(
        HasebDbContext db, string key, CancellationToken cancellationToken)
    {
        var prefix = key + "#";
        var movements = await db.StockMovements
            .Include(m => m.Product)
            .Include(m => m.Warehouse)
            .Include(m => m.StockBatch)
            .Where(m => m.IdempotencyKey == key
                || (m.IdempotencyKey != null && m.IdempotencyKey.StartsWith(prefix)))
            .OrderBy(m => m.Id)
            .ToListAsync(cancellationToken);
        if (movements.Count == 0)
            return null;
        return new MovementResult(MovementStatus.Replayed, movements[0],
            movements[0].Product, Movements: movements);
    }

    // بچ قدیمی/سیستمی کالا برای کالای بدون ردیابی بچ و گردش دستی دوره گذار.
    internal static async Task<StockBatch> EnsureSystemBatchAsync(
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
}
