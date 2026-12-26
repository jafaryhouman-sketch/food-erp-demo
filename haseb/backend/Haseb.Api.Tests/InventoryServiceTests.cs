using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

public class InventoryServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;

    public InventoryServiceTests()
    {
        // دیتابیس SQLite در حافظه؛ قفل مشورتی PostgreSQL در سرویس با نام provider
        // محافظت شده و اینجا اجرا نمی‌شود، اما تراکنش و ایندکس یکتا واقعی‌اند.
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

    private async Task<Product> AddProductAsync(string code = "P-1")
    {
        var product = new Product
        {
            Code = code,
            Name = "کالای آزمایشی",
            Category = "مواد غذایی",
            Unit = "عدد",
            Price = 1000,
            IsActive = true
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private Task<decimal> QuantityAsync(int productId) =>
        _db.Inventories.AsNoTracking()
            .Where(i => i.ProductId == productId)
            .Select(i => i.Quantity)
            .SingleAsync();

    [Fact]
    public async Task StockIn_IncreasesQuantityAndRecordsMovement()
    {
        var product = await AddProductAsync();

        var result = await InventoryService.CreateMovementAsync(
            _db, product.Id, "in", 10, "ورود اول", null);

        Assert.Equal(MovementStatus.Created, result.Status);
        Assert.Equal(10, result.Movement!.BalanceAfter);
        Assert.Equal(10, await QuantityAsync(product.Id));
        Assert.Equal(1, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task StockOut_DecreasesQuantity()
    {
        var product = await AddProductAsync();
        await InventoryService.CreateMovementAsync(_db, product.Id, "in", 10, null, null);

        var result = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 4, "خروج", null);

        Assert.Equal(MovementStatus.Created, result.Status);
        Assert.Equal(6, result.Movement!.BalanceAfter);
        Assert.Equal(6, await QuantityAsync(product.Id));
    }

    [Fact]
    public async Task StockOut_MoreThanAvailable_IsRejectedWithoutMovement()
    {
        var product = await AddProductAsync();
        await InventoryService.CreateMovementAsync(_db, product.Id, "in", 3, null, null);

        var result = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 5, null, null);

        Assert.Equal(MovementStatus.BadRequest, result.Status);
        Assert.Equal(3, result.Available);
        Assert.Equal(3, await QuantityAsync(product.Id));
        // فقط گردش ورود ثبت شده و خروج ناموفق سندی نساخته است.
        Assert.Equal(1, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task DuplicateIdempotencyKey_DoesNotApplyTwice()
    {
        var product = await AddProductAsync();

        var first = await InventoryService.CreateMovementAsync(
            _db, product.Id, "in", 10, "رسید", "receipt-123");
        var second = await InventoryService.CreateMovementAsync(
            _db, product.Id, "in", 10, "رسید", "receipt-123");

        Assert.Equal(MovementStatus.Created, first.Status);
        Assert.Equal(MovementStatus.Replayed, second.Status);
        Assert.Equal(first.Movement!.Id, second.Movement!.Id);
        Assert.Equal(10, await QuantityAsync(product.Id));
        Assert.Equal(1, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task DeleteProduct_WithMovementHistory_IsRejected()
    {
        var product = await AddProductAsync();
        await InventoryService.CreateMovementAsync(_db, product.Id, "in", 10, null, null);
        await InventoryService.CreateMovementAsync(_db, product.Id, "out", 10, null, null);

        // حتی با موجودی صفر، سابقه گردش مانع حذف است.
        var status = await InventoryService.DeleteProductAsync(_db, product.Id);

        Assert.Equal(DeleteProductStatus.Conflict, status);
        Assert.True(await _db.Products.AnyAsync(p => p.Id == product.Id));
        Assert.Equal(2, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task DeleteProduct_WithoutHistory_Works()
    {
        var product = await AddProductAsync();

        var status = await InventoryService.DeleteProductAsync(_db, product.Id);

        Assert.Equal(DeleteProductStatus.Deleted, status);
        Assert.False(await _db.Products.AnyAsync(p => p.Id == product.Id));
    }

    [Fact]
    public async Task DeleteProduct_WithZeroInventoryRecordButNoMovement_Works()
    {
        var product = await AddProductAsync();
        _db.Inventories.Add(new Inventory
        {
            ProductId = product.Id,
            Quantity = 0,
            MinimumQuantity = 5
        });
        await _db.SaveChangesAsync();

        var status = await InventoryService.DeleteProductAsync(_db, product.Id);

        Assert.Equal(DeleteProductStatus.Deleted, status);
        Assert.False(await _db.Products.AnyAsync(p => p.Id == product.Id));
        Assert.False(await _db.Inventories.AnyAsync(i => i.ProductId == product.Id));
    }

    [Fact]
    public async Task Movement_WritesWarehouseBatchAndBalance()
    {
        var product = await AddProductAsync();

        var result = await InventoryService.CreateMovementAsync(
            _db, product.Id, "in", 10, "ورود", null);

        Assert.Equal(MovementStatus.Created, result.Status);
        var warehouse = await _db.Warehouses.SingleAsync(w => w.Code == "MAIN");
        Assert.Equal(warehouse.Id, result.Movement!.WarehouseId);
        Assert.Equal(MovementTypes.AdjustmentIn, result.Movement.MovementType);
        var batch = await _db.StockBatches.SingleAsync(b => b.Id == result.Movement.StockBatchId);
        Assert.Equal(product.Id, batch.ProductId);
        Assert.True(batch.IsLegacy);
        var balance = await _db.InventoryBalances.SingleAsync(b => b.ProductId == product.Id);
        Assert.Equal(10, balance.Quantity);
        Assert.Equal(0, balance.ReservedQuantity);
        Assert.Equal(10, balance.AvailableQuantity);
        // آشتی: مجموع مانده‌ها با موجودی دوره گذار برابر است.
        Assert.Equal(await QuantityAsync(product.Id),
            await _db.InventoryBalances.Where(b => b.ProductId == product.Id).SumAsync(b => b.Quantity));
        // سه انبار پیش‌فرض ساخته شده‌اند.
        Assert.Equal(3, await _db.Warehouses.CountAsync());
    }

    [Fact]
    public async Task StockOut_UpdatesBalanceAndNeverGoesNegative()
    {
        var product = await AddProductAsync();
        await InventoryService.CreateMovementAsync(_db, product.Id, "in", 6, null, null);

        var ok = await InventoryService.CreateMovementAsync(_db, product.Id, "out", 6, null, null);
        var rejected = await InventoryService.CreateMovementAsync(_db, product.Id, "out", 1, null, null);

        Assert.Equal(MovementStatus.Created, ok.Status);
        Assert.Equal(MovementStatus.BadRequest, rejected.Status);
        Assert.Equal(0, (await _db.InventoryBalances.SingleAsync(b => b.ProductId == product.Id)).Quantity);
    }

    [Fact]
    public async Task NonBatchProduct_UsesSystemBatch()
    {
        var product = await AddProductAsync();
        product.TrackBatch = false;
        product.TrackExpiry = false;
        await _db.SaveChangesAsync();

        var result = await InventoryService.CreateMovementAsync(_db, product.Id, "in", 5, null, null);

        var batch = await _db.StockBatches.SingleAsync(b => b.Id == result.Movement!.StockBatchId);
        Assert.Equal("SYSTEM", batch.BatchCode);
        Assert.False(batch.IsLegacy);
    }
}
