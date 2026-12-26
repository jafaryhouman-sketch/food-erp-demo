using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز ۵: هشدارهای انبار (نزدیک انقضا، منقضی تعیین‌تکلیف‌نشده،
// کمبود موجودی قابل فروش با رزرو فعال، رزرو در آستانه انقضا، انتقال در راه
// طولانی) و پیش‌نمایش تخصیص FEFO.
public class Phase5AlertTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public Phase5AlertTests()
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
        int productId, decimal quantity, string batchCode, int expiryDays,
        int? warehouseId = null, string? description = null)
    {
        var result = await InventoryService.CreateReceiptAsync(_db, new ReceiptRequest(
            productId, warehouseId, quantity, null, batchCode, null,
            Today.AddDays(expiryDays), null, null, description, null));
        Assert.Equal(MovementStatus.Created, result.Status);
    }

    private async Task<Warehouse> WarehouseAsync(string type)
    {
        await InventoryService.EnsureDefaultWarehouseAsync(_db);
        return await _db.Warehouses.AsNoTracking().SingleAsync(w => w.Type == type);
    }

    private async Task SetMinimumAsync(int warehouseId, int productId, decimal minimum)
    {
        _db.WarehouseProductSettings.Add(new WarehouseProductSetting
        {
            WarehouseId = warehouseId, ProductId = productId,
            MinimumQuantity = minimum
        });
        await _db.SaveChangesAsync();
    }

    private async Task<InventoryAlertReport> AlertsAsync(
        int nearExpiryDays = 30, double reservationHours = 12, double staleDays = 3) =>
        await InventoryAlertService.GetAlertsAsync(
            _db, new AlertThresholds(nearExpiryDays, reservationHours, staleDays));

    private static List<InventoryAlert> OfType(
        InventoryAlertReport report, string type) =>
        report.Alerts.Where(a => a.Type == type).ToList();

    [Fact]
    public async Task NearExpiry_BoundaryAndExpiredSeparateType()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 5, "IN-10D", 10);
        await ReceiptAsync(product.Id, 5, "IN-30D", 30);
        await ReceiptAsync(product.Id, 5, "OUT-31D", 31);
        await ReceiptAsync(product.Id, 7, "EXPIRED", 2);
        // گذر زمان: بچ EXPIRED منقضی می‌شود.
        var expiredBatch = await _db.StockBatches
            .SingleAsync(b => b.BatchCode == "EXPIRED");
        expiredBatch.ExpiryDate = Today.AddDays(-3);
        // بچ نزدیک انقضای قرنطینه هشدار نزدیک انقضا نمی‌گیرد (قابل فروش نیست).
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);
        await ReceiptAsync(product.Id, 4, "Q-NEAR", 5, quarantine.Id);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var report = await AlertsAsync(nearExpiryDays: 30);

        var near = OfType(report, AlertTypes.NearExpiry);
        Assert.Equal(2, near.Count);
        var in10 = Assert.Single(near, a => a.BatchCode == "IN-10D");
        Assert.Equal(10, in10.DaysToExpiry);
        Assert.Equal(5, in10.Quantity);
        Assert.Equal(AlertSeverities.Warning, in10.Severity);
        Assert.Single(near, a => a.BatchCode == "IN-30D");
        Assert.DoesNotContain(near, a => a.BatchCode == "OUT-31D");
        Assert.DoesNotContain(near, a => a.BatchCode == "Q-NEAR");

        var expired = Assert.Single(OfType(report, AlertTypes.ExpiredPending));
        Assert.Equal("EXPIRED", expired.BatchCode);
        Assert.Equal(-3, expired.DaysToExpiry);
        Assert.Equal(7, expired.Quantity);
        Assert.Equal(0, expired.AvailableQuantity);
        Assert.Equal(AlertSeverities.Critical, expired.Severity);

        // بازه کوچک‌تر، بچ ۱۰ روزه را هم بیرون می‌گذارد.
        var narrow = await AlertsAsync(nearExpiryDays: 9);
        Assert.Empty(OfType(narrow, AlertTypes.NearExpiry));
    }

    [Fact]
    public async Task LowAvailable_WithActiveReservation_ThenReleased()
    {
        var product = await AddProductAsync();
        var main = await WarehouseAsync(WarehouseTypes.Main);
        await ReceiptAsync(product.Id, 20, "B1", 90);
        await SetMinimumAsync(main.Id, product.Id, 10);

        // فیزیکی و قابل فروش هر دو ۲۰ و بالاتر از حداقل‌اند: هشداری نیست.
        var before = await AlertsAsync();
        Assert.Empty(OfType(before, AlertTypes.LowAvailableStock));

        // رزرو فعال ۱۵: فیزیکی هنوز ۲۰ ولی قابل فروش ۵ و زیر حداقل است.
        var reservation = await ReservationService.CreateAsync(_db,
            new CreateReservationRequest(null, "Order", 1001,
                new[] { new ReservationItemRequest(product.Id, 15, null) }, "res-1"));
        Assert.Equal(ReservationStatus.Created, reservation.Status);

        var during = await AlertsAsync();
        var low = Assert.Single(OfType(during, AlertTypes.LowAvailableStock));
        Assert.Equal(20, low.PhysicalQuantity);
        Assert.Equal(15, low.ReservedQuantity);
        Assert.Equal(5, low.AvailableQuantity);
        Assert.Equal(10, low.MinimumQuantity);
        Assert.Equal(AlertSeverities.Warning, low.Severity);

        // آزادسازی رزرو، قابل فروش را برمی‌گرداند و هشدار می‌رود.
        var released = await ReservationService.ReleaseAsync(_db,
            reservation.Reservation!.Id,
            new ReservationActionRequest(null, null, null, "rel-1"));
        Assert.Equal(ReservationStatus.Ok, released.Status);
        var after = await AlertsAsync();
        Assert.Empty(OfType(after, AlertTypes.LowAvailableStock));
    }

    [Fact]
    public async Task LowAvailable_ZeroMinimumAndExpiredExcludedFromAvailable()
    {
        var product = await AddProductAsync();
        var other = await AddProductAsync("P-2");
        var main = await WarehouseAsync(WarehouseTypes.Main);
        // حداقل صفر یعنی هشدار کمبود تعریف نشده است، حتی با موجودی صفر.
        await SetMinimumAsync(main.Id, other.Id, 0);
        // موجودی فیزیکی ۲۰ است ولی ۱۴ تای آن منقضی است: قابل فروش ۶.
        await ReceiptAsync(product.Id, 6, "FRESH", 90);
        await ReceiptAsync(product.Id, 14, "OLD", 2);
        var oldBatch = await _db.StockBatches.SingleAsync(b => b.BatchCode == "OLD");
        oldBatch.ExpiryDate = Today.AddDays(-1);
        await SetMinimumAsync(main.Id, product.Id, 10);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var report = await AlertsAsync();

        var low = Assert.Single(OfType(report, AlertTypes.LowAvailableStock));
        Assert.Equal(product.Id, low.ProductId);
        Assert.Equal(20, low.PhysicalQuantity);
        Assert.Equal(14, low.ExpiredQuantity);
        Assert.Equal(6, low.AvailableQuantity);
        Assert.DoesNotContain(
            OfType(report, AlertTypes.LowAvailableStock),
            a => a.ProductId == other.Id);
    }

    [Fact]
    public async Task ExpiredPending_MainAndQuarantine_NotTransit()
    {
        var product = await AddProductAsync();
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);
        // رسید منقضی مستقیم به قرنطینه با دلیل مجاز است.
        await ReceiptAsync(product.Id, 3, "Q-EXPIRED", -2, quarantine.Id,
            "مرجوعی منقضی");
        await ReceiptAsync(product.Id, 8, "MAIN-OLD", 2);
        var mainBatch = await _db.StockBatches
            .SingleAsync(b => b.BatchCode == "MAIN-OLD");
        mainBatch.ExpiryDate = Today.AddDays(-1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var report = await AlertsAsync();
        var expired = OfType(report, AlertTypes.ExpiredPending);
        Assert.Equal(2, expired.Count);
        Assert.Single(expired, a => a.BatchCode == "Q-EXPIRED"
            && a.WarehouseType == WarehouseTypes.Quarantine && a.Quantity == 3);
        Assert.Single(expired, a => a.BatchCode == "MAIN-OLD"
            && a.WarehouseType == WarehouseTypes.Main && a.Quantity == 8);

        // سند حذف انقضا هشدار را برمی‌دارد.
        var writeOff = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, null, mainBatch.Id, 8, null,
                "Expiry", "حذف کالای منقضی", "wo-1"));
        Assert.Equal(MovementStatus.Created, writeOff.Status);
        var after = await AlertsAsync();
        Assert.DoesNotContain(OfType(after, AlertTypes.ExpiredPending),
            a => a.BatchCode == "MAIN-OLD");
    }

    [Fact]
    public async Task ReservationExpiring_WindowAndOverdueReleased()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 30, "B1", 90);

        async Task<int> ReserveAsync(decimal quantity, string key)
        {
            var result = await ReservationService.CreateAsync(_db,
                new CreateReservationRequest(null, "Order", 1001,
                    new[] { new ReservationItemRequest(product.Id, quantity, null) },
                    key));
            Assert.Equal(ReservationStatus.Created, result.Status);
            return result.Reservation!.Id;
        }

        var soonId = await ReserveAsync(5, "res-soon");
        var laterId = await ReserveAsync(5, "res-later");
        var overdueId = await ReserveAsync(5, "res-overdue");
        var now = DateTime.UtcNow;
        foreach (var (id, expiresAt) in new[]
                 {
                     (soonId, now.AddHours(6)),
                     (laterId, now.AddHours(20)),
                     (overdueId, now.AddHours(-1))
                 })
        {
            var reservation = await _db.StockReservations.SingleAsync(r => r.Id == id);
            reservation.ExpiresAt = expiresAt;
        }
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        // بازه ۱۲ ساعته: فقط رزرو ۶ ساعته؛ رزرو سررسیدگذشته آزاد شده است.
        var report = await AlertsAsync(reservationHours: 12);
        var expiring = Assert.Single(OfType(report, AlertTypes.ReservationExpiring));
        Assert.Equal(soonId, expiring.ReservationId);
        Assert.Equal(5, expiring.RemainingQuantity);
        Assert.InRange(expiring.HoursToReservationExpiry!.Value, 5.5, 6.0);
        Assert.Equal(AlertSeverities.Warning, expiring.Severity);
        var overdue = await _db.StockReservations.AsNoTracking()
            .SingleAsync(r => r.Id == overdueId);
        Assert.Equal(ReservationStatuses.Expired, overdue.Status);

        // بازه ۲۴ ساعته هر دو رزرو فعال را می‌گیرد.
        var wide = await AlertsAsync(reservationHours: 24);
        Assert.Equal(2, OfType(wide, AlertTypes.ReservationExpiring).Count);
    }

    [Fact]
    public async Task StaleTransfer_ThresholdPartialAndReceived()
    {
        var product = await AddProductAsync();
        var main = await WarehouseAsync(WarehouseTypes.Main);
        var destination = new Warehouse
        {
            BranchId = main.BranchId, Code = "BRANCH2",
            Name = "انبار شعبه دوم", Type = WarehouseTypes.Main
        };
        _db.Warehouses.Add(destination);
        await _db.SaveChangesAsync();
        await ReceiptAsync(product.Id, 30, "B1", 90);

        async Task<int> ShipAsync(decimal quantity, string key)
        {
            var created = await TransferService.CreateAsync(_db,
                new CreateTransferRequest(null, destination.Id, null,
                    new[] { new TransferItemRequest(product.Id, quantity, null, null) },
                    key));
            Assert.Equal(TransferResultStatus.Created, created.Status);
            var shipped = await TransferService.ShipAsync(_db,
                created.Transfer!.Id, new TransferActionRequest(key + "-ship"));
            Assert.Equal(TransferResultStatus.Ok, shipped.Status);
            return created.Transfer.Id;
        }

        var staleId = await ShipAsync(10, "tr-stale");
        var freshId = await ShipAsync(5, "tr-fresh");
        var now = DateTime.UtcNow;
        var stale = await _db.StockTransfers.SingleAsync(t => t.Id == staleId);
        stale.ShippedAt = now.AddDays(-4);
        var fresh = await _db.StockTransfers.SingleAsync(t => t.Id == freshId);
        fresh.ShippedAt = now.AddDays(-2);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        // آستانه ۳ روز: فقط انتقال ۴ روزه، با باقی‌مانده کامل ۱۰.
        var report = await AlertsAsync(staleDays: 3);
        var alert = Assert.Single(OfType(report, AlertTypes.StaleTransfer));
        Assert.Equal(staleId, alert.TransferId);
        Assert.Equal(10, alert.RemainingQuantity);
        Assert.InRange(alert.AgeDays!.Value, 3.9, 4.1);
        Assert.Equal(AlertSeverities.Warning, alert.Severity);
        Assert.Equal(destination.Id, alert.ToWarehouseId);

        // رسید جزئی ۴: هشدار می‌ماند و باقی‌مانده ۶ می‌شود.
        var line = await _db.StockTransferLines.AsNoTracking()
            .SingleAsync(l => l.StockTransferId == staleId);
        var partial = await TransferService.ReceiveAsync(_db, staleId,
            new ReceiveTransferRequest(
                new[] { new ReceiveTransferLineRequest(line.Id, 4, 0) },
                null, "recv-partial"));
        Assert.Equal(TransferResultStatus.Ok, partial.Status);
        var afterPartial = await AlertsAsync(staleDays: 3);
        var partialAlert = Assert.Single(OfType(afterPartial, AlertTypes.StaleTransfer));
        Assert.Equal(6, partialAlert.RemainingQuantity);
        Assert.Equal(TransferStatuses.PartiallyReceived, partialAlert.TransferStatus);

        // رسید کامل باقی‌مانده: هشدار می‌رود.
        var full = await TransferService.ReceiveAsync(_db, staleId,
            new ReceiveTransferRequest(null, null, "recv-full"));
        Assert.Equal(TransferResultStatus.Ok, full.Status);
        var afterFull = await AlertsAsync(staleDays: 3);
        Assert.Empty(OfType(afterFull, AlertTypes.StaleTransfer));
    }

    [Fact]
    public async Task FefoSuggestion_RespectsReservedAndExpired()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "EARLY", 10);
        await ReceiptAsync(product.Id, 10, "LATE", 90);
        await ReceiptAsync(product.Id, 5, "OLD", 2);
        var oldBatch = await _db.StockBatches.SingleAsync(b => b.BatchCode == "OLD");
        oldBatch.ExpiryDate = Today.AddDays(-1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        // رزرو ۴ از EARLY (FEFO) کنار گذاشته می‌شود.
        var reservation = await ReservationService.CreateAsync(_db,
            new CreateReservationRequest(null, "Order", 1001,
                new[] { new ReservationItemRequest(product.Id, 4, null) }, "res-1"));
        Assert.Equal(ReservationStatus.Created, reservation.Status);

        var result = await InventoryAlertService.GetFefoSuggestionAsync(
            _db, null, product.Id, 12, null);
        Assert.Equal(FefoSuggestionStatus.Ok, result.Status);
        var suggestion = result.Suggestion!;
        // قابل فروش: EARLY ۶ + LATE ۱۰ = ۱۶؛ بچ منقضی شرکت نمی‌کند.
        Assert.Equal(16, suggestion.AvailableQuantity);
        Assert.Equal(12, suggestion.AllocatedQuantity);
        Assert.Equal(0, suggestion.ShortfallQuantity);
        Assert.True(suggestion.IsFullyCovered);
        Assert.Equal(2, suggestion.Lines.Count);
        Assert.Equal("EARLY", suggestion.Lines[0].BatchCode);
        Assert.Equal(6, suggestion.Lines[0].SuggestedQuantity);
        Assert.Equal(4, suggestion.Lines[0].ReservedQuantity);
        Assert.Equal("LATE", suggestion.Lines[1].BatchCode);
        Assert.Equal(6, suggestion.Lines[1].SuggestedQuantity);

        // درخواست بیشتر از قابل فروش: کمبود گزارش می‌شود، سند ساخته نمی‌شود.
        var tooMuch = await InventoryAlertService.GetFefoSuggestionAsync(
            _db, null, product.Id, 20, null);
        Assert.Equal(16, tooMuch.Suggestion!.AllocatedQuantity);
        Assert.Equal(4, tooMuch.Suggestion.ShortfallQuantity);
        Assert.False(tooMuch.Suggestion.IsFullyCovered);
        Assert.Equal(3, await _db.StockMovements.CountAsync());

        // قرنطینه قابل فروش نیست و کالای ناموجود پیدا نمی‌شود.
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);
        var badWarehouse = await InventoryAlertService.GetFefoSuggestionAsync(
            _db, quarantine.Id, product.Id, 1, null);
        Assert.Equal(FefoSuggestionStatus.BadRequest, badWarehouse.Status);
        var missing = await InventoryAlertService.GetFefoSuggestionAsync(
            _db, null, 99999, 1, null);
        Assert.Equal(FefoSuggestionStatus.NotFound, missing.Status);
    }

    [Fact]
    public async Task Alerts_CountsSortedNoDuplicates()
    {
        var product = await AddProductAsync();
        var main = await WarehouseAsync(WarehouseTypes.Main);
        await ReceiptAsync(product.Id, 5, "NEAR", 5);
        await ReceiptAsync(product.Id, 5, "OLD", 2);
        var oldBatch = await _db.StockBatches.SingleAsync(b => b.BatchCode == "OLD");
        oldBatch.ExpiryDate = Today.AddDays(-1);
        await SetMinimumAsync(main.Id, product.Id, 10);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var report = await AlertsAsync();

        // نزدیک انقضای ۵ روزه (بحرانی) + منقضی (بحرانی) + کمبود (هشدار،
        // قابل فروش ۵ از حداقل ۱۰)؛ بدون هشدار تکراری برای یک موجودیت.
        Assert.Equal(3, report.Alerts.Count);
        Assert.Equal(1, report.CountsByType[AlertTypes.NearExpiry]);
        Assert.Equal(1, report.CountsByType[AlertTypes.ExpiredPending]);
        Assert.Equal(1, report.CountsByType[AlertTypes.LowAvailableStock]);
        Assert.Equal(0, report.CountsByType[AlertTypes.ReservationExpiring]);
        Assert.Equal(0, report.CountsByType[AlertTypes.StaleTransfer]);
        Assert.Equal(2, report.CountsBySeverity[AlertSeverities.Critical]);
        Assert.Equal(1, report.CountsBySeverity[AlertSeverities.Warning]);
        Assert.Equal(0, report.CountsBySeverity[AlertSeverities.Info]);
        Assert.Equal(report.Alerts.Count,
            report.CountsByType.Values.Sum());
        // مرتب‌سازی شدت: بحرانی‌ها پیش از هشدار.
        Assert.Equal(AlertSeverities.Critical, report.Alerts[0].Severity);
        Assert.Equal(AlertSeverities.Critical, report.Alerts[1].Severity);
        Assert.Equal(AlertSeverities.Warning, report.Alerts[2].Severity);
        Assert.Equal(30, report.Thresholds.NearExpiryDays);
    }
}
