using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز ۲: رسید بچ‌محور، انقضا، تخصیص FEFO و تبدیل واحد.
public class Phase2ReceiptFefoTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public Phase2ReceiptFefoTests()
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

    private async Task<Product> AddProductAsync(
        string code = "P-1", bool trackBatch = true, bool trackExpiry = true)
    {
        var product = new Product
        {
            Code = code,
            Name = "روغن مایع",
            Category = "مواد غذایی",
            Unit = "عدد",
            Price = 1000,
            IsActive = true,
            TrackBatch = trackBatch,
            TrackExpiry = trackBatch && trackExpiry
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private static ReceiptRequest Receipt(
        int productId, decimal quantity, string? batchCode = "B1",
        DateOnly? expiry = null, string? unit = null, string? key = null,
        int? warehouseId = null, string? description = null, decimal? unitCost = null) =>
        new(productId, warehouseId, quantity, unit, batchCode, null,
            expiry ?? Today.AddDays(90), unitCost, null, description, key);

    [Fact]
    public async Task Receipt_CreatesBatchBalanceAndMovement()
    {
        var product = await AddProductAsync();

        var result = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 10, unitCost: 500));

        Assert.Equal(MovementStatus.Created, result.Status);
        Assert.Equal(MovementTypes.PurchaseReceipt, result.Movement!.MovementType);
        var batch = await _db.StockBatches.SingleAsync(b => b.Id == result.Movement.StockBatchId);
        Assert.Equal("B1", batch.BatchCode);
        Assert.Equal(Today.AddDays(90), batch.ExpiryDate);
        Assert.Equal(500, batch.UnitCost);
        var balance = await _db.InventoryBalances.SingleAsync(b => b.ProductId == product.Id);
        Assert.Equal(10, balance.Quantity);
        Assert.Equal(10, (await _db.Inventories.SingleAsync(i => i.ProductId == product.Id)).Quantity);
    }

    [Fact]
    public async Task Receipt_SecondTimeSameBatch_ReusesBatchRecord()
    {
        var product = await AddProductAsync();
        await InventoryService.CreateReceiptAsync(_db, Receipt(product.Id, 10));
        var second = await InventoryService.CreateReceiptAsync(_db, Receipt(product.Id, 5));

        Assert.Equal(MovementStatus.Created, second.Status);
        Assert.Equal(1, await _db.StockBatches.CountAsync(b => b.ProductId == product.Id));
        Assert.Equal(15, (await _db.InventoryBalances.SingleAsync()).Quantity);
    }

    [Fact]
    public async Task Receipt_BatchTrackedWithoutBatchCode_IsRejected()
    {
        var product = await AddProductAsync();

        var result = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 10, batchCode: null));

        Assert.Equal(MovementStatus.BadRequest, result.Status);
        Assert.Contains("کد بچ الزامی", result.Error);
        Assert.Equal(0, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task Receipt_ExpiryTrackedWithoutExpiryDate_IsRejected()
    {
        var product = await AddProductAsync();

        var result = await InventoryService.CreateReceiptAsync(
            _db, new ReceiptRequest(product.Id, null, 10, null, "B1", null, null,
                null, null, null, null));

        Assert.Equal(MovementStatus.BadRequest, result.Status);
        Assert.Contains("تاریخ انقضا", result.Error);
    }

    [Fact]
    public async Task Receipt_ExpiredToMainWarehouse_IsRejected_ButQuarantineWithReasonWorks()
    {
        var product = await AddProductAsync();
        var expired = Today.AddDays(-1);

        var rejected = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 10, expiry: expired));
        Assert.Equal(MovementStatus.BadRequest, rejected.Status);
        Assert.Contains("منقضی", rejected.Error);

        await InventoryService.EnsureDefaultWarehouseAsync(_db);
        var quarantine = await _db.Warehouses.SingleAsync(w => w.Code == "QUARANTINE");
        var noReason = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 10, expiry: expired, warehouseId: quarantine.Id));
        Assert.Equal(MovementStatus.BadRequest, noReason.Status);

        var accepted = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 10, expiry: expired, warehouseId: quarantine.Id,
                description: "مرجوعی منقضی برای تعیین تکلیف"));
        Assert.Equal(MovementStatus.Created, accepted.Status);
        // موجودی قرنطینه در نمای موجودی انبار اصلی دیده نمی‌شود.
        Assert.Equal(0, (await _db.Inventories.SingleAsync(i => i.ProductId == product.Id)).Quantity);
    }

    [Fact]
    public async Task Receipt_UnitConversion_TwoCartonsBecome24Pieces()
    {
        var product = await AddProductAsync();
        _db.ProductUnitConversions.Add(new ProductUnitConversion
        {
            ProductId = product.Id, UnitName = "کارتن", FactorToBase = 12,
            IsDefaultForPurchase = true
        });
        await _db.SaveChangesAsync();

        var result = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 2, unit: "کارتن"));

        Assert.Equal(MovementStatus.Created, result.Status);
        Assert.Equal(24, result.Movement!.Quantity);
        Assert.Equal(2, result.Movement.OriginalQuantity);
        Assert.Equal("کارتن", result.Movement.OriginalUnit);
        Assert.Equal(24, (await _db.InventoryBalances.SingleAsync()).Quantity);
    }

    [Fact]
    public async Task Receipt_UnknownUnit_IsRejected()
    {
        var product = await AddProductAsync();

        var result = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 2, unit: "پالت"));

        Assert.Equal(MovementStatus.BadRequest, result.Status);
        Assert.Contains("تبدیل واحد", result.Error);
    }

    [Fact]
    public async Task Receipt_DuplicateIdempotencyKey_DoesNotApplyTwice()
    {
        var product = await AddProductAsync();

        var first = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 10, key: "receipt-1"));
        var second = await InventoryService.CreateReceiptAsync(
            _db, Receipt(product.Id, 10, key: "receipt-1"));

        Assert.Equal(MovementStatus.Created, first.Status);
        Assert.Equal(MovementStatus.Replayed, second.Status);
        Assert.Equal(first.Movement!.Id, second.Movement!.Id);
        Assert.Equal(10, (await _db.InventoryBalances.SingleAsync()).Quantity);
        Assert.Equal(1, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task StockOut_FefoOrder_NearestExpiryFirstAndLegacyLast()
    {
        var product = await AddProductAsync();
        // موجودی قدیمی بدون تاریخ: ۵ عدد در بچ LEGACY.
        await InventoryService.CreateMovementAsync(_db, product.Id, "in", 5, null, null);
        await InventoryService.CreateReceiptAsync(_db,
            Receipt(product.Id, 10, batchCode: "LATE", expiry: Today.AddDays(180)));
        await InventoryService.CreateReceiptAsync(_db,
            Receipt(product.Id, 10, batchCode: "EARLY", expiry: Today.AddDays(30)));

        // خروج ۱۲: اول ۱۰ از EARLY، بعد ۲ از LATE، بچ قدیمی دست نمی‌خورد.
        var result = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 12, null, "issue-1");

        Assert.Equal(MovementStatus.Created, result.Status);
        Assert.Equal(2, result.Movements!.Count);
        var batches = await _db.StockBatches.ToDictionaryAsync(b => b.Id, b => b.BatchCode);
        Assert.Equal("EARLY", batches[result.Movements[0].StockBatchId]);
        Assert.Equal(10, result.Movements[0].Quantity);
        Assert.Equal("LATE", batches[result.Movements[1].StockBatchId]);
        Assert.Equal(2, result.Movements[1].Quantity);
        var legacy = await _db.InventoryBalances
            .Include(b => b.StockBatch)
            .SingleAsync(b => b.StockBatch!.IsLegacy);
        Assert.Equal(5, legacy.Quantity);
        Assert.Equal(13, (await _db.Inventories.SingleAsync(i => i.ProductId == product.Id)).Quantity);

        // تکرار همان خروج با همان کلید، هر دو خط را برمی‌گرداند و موجودی عوض نمی‌شود.
        var replay = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 12, null, "issue-1");
        Assert.Equal(MovementStatus.Replayed, replay.Status);
        Assert.Equal(2, replay.Movements!.Count);
        Assert.Equal(13, (await _db.Inventories.SingleAsync(i => i.ProductId == product.Id)).Quantity);
    }

    [Fact]
    public async Task StockOut_ExpiredBatchIsSkippedAndInsufficientNonExpiredRejected()
    {
        var product = await AddProductAsync();
        await InventoryService.CreateReceiptAsync(_db,
            Receipt(product.Id, 10, batchCode: "OLD", expiry: Today.AddDays(10)));
        // بچ را منقضی می‌کنیم تا در خروج شرکت نکند.
        var batch = await _db.StockBatches.SingleAsync(b => b.BatchCode == "OLD");
        batch.ExpiryDate = Today.AddDays(-1);
        await _db.SaveChangesAsync();
        await InventoryService.CreateReceiptAsync(_db,
            Receipt(product.Id, 3, batchCode: "NEW", expiry: Today.AddDays(60)));

        var tooMuch = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 5, null, null);
        Assert.Equal(MovementStatus.BadRequest, tooMuch.Status);
        Assert.Equal(3, tooMuch.Available);

        var ok = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 3, null, null);
        Assert.Equal(MovementStatus.Created, ok.Status);
        var expiredBalance = await _db.InventoryBalances
            .SingleAsync(b => b.StockBatchId == batch.Id);
        Assert.Equal(10, expiredBalance.Quantity);
    }

    [Fact]
    public async Task StockOut_ChosenExpiredBatch_IsRejected()
    {
        var product = await AddProductAsync();
        await InventoryService.CreateReceiptAsync(_db,
            Receipt(product.Id, 10, batchCode: "OLD", expiry: Today.AddDays(10)));
        var batch = await _db.StockBatches.SingleAsync(b => b.BatchCode == "OLD");
        batch.ExpiryDate = Today.AddDays(-2);
        await _db.SaveChangesAsync();

        var result = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 1, null, null, stockBatchId: batch.Id);

        Assert.Equal(MovementStatus.BadRequest, result.Status);
        Assert.Contains("منقضی", result.Error);
    }

    [Fact]
    public async Task Receipt_NonBatchProduct_UsesSystemBatchAndRejectsBatchCode()
    {
        var product = await AddProductAsync(trackBatch: false, trackExpiry: false);

        var withCode = await InventoryService.CreateReceiptAsync(
            _db, new ReceiptRequest(product.Id, null, 5, null, "B1", null, null,
                null, null, null, null));
        Assert.Equal(MovementStatus.BadRequest, withCode.Status);

        var ok = await InventoryService.CreateReceiptAsync(
            _db, new ReceiptRequest(product.Id, null, 5, null, null, null, null,
                null, null, null, null));
        Assert.Equal(MovementStatus.Created, ok.Status);
        var batch = await _db.StockBatches.SingleAsync(b => b.Id == ok.Movement!.StockBatchId);
        Assert.Equal("SYSTEM", batch.BatchCode);
    }
}
