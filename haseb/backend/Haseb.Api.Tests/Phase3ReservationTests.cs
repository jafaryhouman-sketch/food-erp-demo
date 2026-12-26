using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز ۳: رزرو موجودی، تخصیص FEFO، آزادسازی، مصرف و انقضای رزرو.
public class Phase3ReservationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public Phase3ReservationTests()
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

    private async Task<Product> AddProductAsync(string code = "P-1")
    {
        var product = new Product
        {
            Code = code, Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = 1000, IsActive = true,
            TrackBatch = true, TrackExpiry = true
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task ReceiptAsync(
        int productId, decimal quantity, string batchCode, int expiryDays)
    {
        var result = await InventoryService.CreateReceiptAsync(_db, new ReceiptRequest(
            productId, null, quantity, null, batchCode, null,
            Today.AddDays(expiryDays), null, null, null, null));
        Assert.Equal(MovementStatus.Created, result.Status);
    }

    private static CreateReservationRequest Reserve(
        int productId, decimal quantity, string? key = null, double lifetimeHours = 48) =>
        new(null, "Order", 1001,
            new[] { new ReservationItemRequest(productId, quantity, null) },
            key, lifetimeHours);

    private async Task<decimal> AvailableAsync(int productId)
    {
        var balances = await _db.InventoryBalances.AsNoTracking()
            .Where(b => b.ProductId == productId).ToListAsync();
        return balances.Sum(b => Math.Max(0, b.Quantity - b.ReservedQuantity));
    }

    [Fact]
    public async Task Create_AllocatesFefoAndReducesAvailable()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "LATE", 90);
        await ReceiptAsync(product.Id, 10, "EARLY", 10);

        var result = await ReservationService.CreateAsync(_db, Reserve(product.Id, 15));

        Assert.Equal(ReservationStatus.Created, result.Status);
        var lines = result.Reservation!.Allocations.OrderBy(a => a.Id).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal("EARLY", lines[0].StockBatch!.BatchCode);
        Assert.Equal(10, lines[0].Quantity);
        Assert.Equal("LATE", lines[1].StockBatch!.BatchCode);
        Assert.Equal(5, lines[1].Quantity);
        Assert.Equal(5, await AvailableAsync(product.Id));
        // رزرو گردش موجودی نیست.
        Assert.Equal(2, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task Create_InsufficientAvailable_RejectedWhole()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        await ReservationService.CreateAsync(_db, Reserve(product.Id, 8));

        var result = await ReservationService.CreateAsync(_db, Reserve(product.Id, 5));

        Assert.Equal(ReservationStatus.BadRequest, result.Status);
        Assert.Equal(2, result.Available);
        Assert.Equal(1, await _db.StockReservations.CountAsync());
    }

    [Fact]
    public async Task Create_ExpiredBatchNotAllocatable()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 5);
        // بچ را منقضی می‌کنیم؛ موجودی فیزیکی هست ولی قابل فروش نیست.
        var batch = await _db.StockBatches.SingleAsync();
        batch.ExpiryDate = Today.AddDays(-1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await ReservationService.CreateAsync(_db, Reserve(product.Id, 1));

        Assert.Equal(ReservationStatus.BadRequest, result.Status);
        Assert.Equal(0, result.Available);
    }

    [Fact]
    public async Task ReservedStock_BlockedForManualOut()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        await ReservationService.CreateAsync(_db, Reserve(product.Id, 10));

        var outResult = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 1, "خروج دستی", null);

        Assert.Equal(MovementStatus.BadRequest, outResult.Status);
        Assert.Equal(0, outResult.Available);
    }

    [Fact]
    public async Task Release_RestoresAvailable_AndPartialReleaseKeepsFefo()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "EARLY", 10);
        await ReceiptAsync(product.Id, 10, "LATE", 90);
        var created = await ReservationService.CreateAsync(_db, Reserve(product.Id, 15));
        var id = created.Reservation!.Id;

        var partial = await ReservationService.ReleaseAsync(_db, id,
            new ReservationActionRequest(product.Id, 5, null, "rel-1"));
        Assert.Equal(ReservationStatus.Ok, partial.Status);
        Assert.Equal(ReservationStatuses.Active, partial.Reservation!.Status);
        // آزادسازی جزئی از بچ دیرتر انقضا کم می‌کند.
        var late = partial.Reservation.Allocations
            .Single(a => a.StockBatch!.BatchCode == "LATE");
        Assert.Equal(5, late.ReleasedQuantity);
        Assert.Equal(10, await AvailableAsync(product.Id));

        var full = await ReservationService.ReleaseAsync(_db, id,
            new ReservationActionRequest(null, null, null, "rel-2"));
        Assert.Equal(ReservationStatuses.Released, full.Reservation!.Status);
        Assert.Equal(20, await AvailableAsync(product.Id));
    }

    [Fact]
    public async Task Consume_PartialKeepsRemainderActive_ThenFullConsume()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "EARLY", 10);
        await ReceiptAsync(product.Id, 10, "LATE", 90);
        var created = await ReservationService.CreateAsync(_db, Reserve(product.Id, 15));
        var id = created.Reservation!.Id;

        var partial = await ReservationService.ConsumeAsync(_db, id,
            new ReservationActionRequest(product.Id, 12, null, "con-1"));
        Assert.Equal(ReservationStatus.Ok, partial.Status);
        Assert.Equal(ReservationStatuses.PartiallyConsumed, partial.Reservation!.Status);
        Assert.Equal(2, partial.Movements!.Count);
        Assert.All(partial.Movements,
            m => Assert.Equal(MovementTypes.SalesIssue, m.MovementType));
        Assert.Equal(3, partial.Reservation.Allocations
            .Sum(a => a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity));
        // فیزیکی ۸، رزروشده ۳، قابل فروش ۵.
        Assert.Equal(5, await AvailableAsync(product.Id));

        var rest = await ReservationService.ConsumeAsync(_db, id,
            new ReservationActionRequest(null, null, null, "con-2"));
        Assert.Equal(ReservationStatuses.Consumed, rest.Reservation!.Status);
        Assert.Equal(5, await AvailableAsync(product.Id));
    }

    [Fact]
    public async Task ExpiredReservation_FreesStock()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var created = await ReservationService.CreateAsync(
            _db, Reserve(product.Id, 10, lifetimeHours: 48));
        Assert.Equal(0, await AvailableAsync(product.Id));

        var reservation = await _db.StockReservations.SingleAsync();
        reservation.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var expired = await ReservationService.ExpireOverdueAsync(_db);
        Assert.Equal(1, expired);
        Assert.Equal(10, await AvailableAsync(product.Id));
        var after = await _db.StockReservations.AsNoTracking().SingleAsync();
        Assert.Equal(ReservationStatuses.Expired, after.Status);
        Assert.Equal(created.Reservation!.Id, after.Id);
    }

    [Fact]
    public async Task CreateAndConsume_IdempotentRepeatDoesNotDoubleApply()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);

        var first = await ReservationService.CreateAsync(
            _db, Reserve(product.Id, 6, key: "res-1"));
        var repeat = await ReservationService.CreateAsync(
            _db, Reserve(product.Id, 6, key: "res-1"));
        Assert.Equal(ReservationStatus.Replayed, repeat.Status);
        Assert.Equal(first.Reservation!.Id, repeat.Reservation!.Id);
        Assert.Equal(4, await AvailableAsync(product.Id));

        var id = first.Reservation.Id;
        var consume = await ReservationService.ConsumeAsync(_db, id,
            new ReservationActionRequest(null, null, null, "con-1"));
        var consumeRepeat = await ReservationService.ConsumeAsync(_db, id,
            new ReservationActionRequest(null, null, null, "con-1"));
        Assert.Equal(ReservationStatus.Replayed, consumeRepeat.Status);
        Assert.Equal(consume.Movements!.Count, consumeRepeat.Movements!.Count);
        var balance = await _db.InventoryBalances.AsNoTracking().SingleAsync();
        Assert.Equal(4, balance.Quantity);
        Assert.Equal(0, balance.ReservedQuantity);
    }

    [Fact]
    public async Task Release_IdempotentRepeatDoesNotDoubleRelease()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var created = await ReservationService.CreateAsync(_db, Reserve(product.Id, 10));
        var id = created.Reservation!.Id;

        await ReservationService.ReleaseAsync(_db, id,
            new ReservationActionRequest(product.Id, 4, null, "rel-1"));
        var repeat = await ReservationService.ReleaseAsync(_db, id,
            new ReservationActionRequest(product.Id, 4, null, "rel-1"));

        Assert.Equal(ReservationStatus.Replayed, repeat.Status);
        Assert.Equal(4, await AvailableAsync(product.Id));
    }

    [Fact]
    public async Task Create_UnitConversionReservesBaseQuantity()
    {
        var product = await AddProductAsync();
        _db.ProductUnitConversions.Add(new ProductUnitConversion
        {
            ProductId = product.Id, UnitName = "کارتن", FactorToBase = 12
        });
        await _db.SaveChangesAsync();
        await ReceiptAsync(product.Id, 30, "B1", 30);

        var result = await ReservationService.CreateAsync(_db,
            new CreateReservationRequest(null, "Order", 7,
                new[] { new ReservationItemRequest(product.Id, 2, "کارتن") },
                null, 48));

        Assert.Equal(ReservationStatus.Created, result.Status);
        Assert.Equal(24, result.Reservation!.Allocations.Sum(a => a.Quantity));
        Assert.Equal(6, await AvailableAsync(product.Id));
    }

    [Fact]
    public async Task Create_QuarantineWarehouseRejected()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var quarantine = await _db.Warehouses.SingleAsync(
            w => w.Type == WarehouseTypes.Quarantine);

        var result = await ReservationService.CreateAsync(_db,
            new CreateReservationRequest(quarantine.Id, "Order", 7,
                new[] { new ReservationItemRequest(product.Id, 1, null) },
                null, 48));

        Assert.Equal(ReservationStatus.BadRequest, result.Status);
    }
}
