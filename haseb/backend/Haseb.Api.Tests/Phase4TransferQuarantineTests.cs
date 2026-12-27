using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز ۴: انتقال دومرحله‌ای با انبار در راه، رسید جزئی و کسری، لغو،
// قرنطینه‌ی مرجوعی، برگشت به انبار اصلی و سند حذف آسیب/انقضا.
public class Phase4TransferQuarantineTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public Phase4TransferQuarantineTests()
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

    private async Task<Warehouse> WarehouseAsync(string type)
    {
        // انبارهای پیش‌فرض ممکن است هنوز ساخته نشده باشند (تست قرنطینه
        // پیش از هر رسیدی آن‌ها را می‌خواهد) و انبار اصلی دومی هم از نوع
        // Main ساخته می‌شود؛ اصلی همان کد MAIN است.
        await InventoryService.EnsureDefaultWarehouseAsync(_db);
        return type == WarehouseTypes.Main
            ? await _db.Warehouses.AsNoTracking()
                .SingleAsync(w => w.Code == "MAIN")
            : await _db.Warehouses.AsNoTracking()
                .SingleAsync(w => w.Type == type);
    }

    private async Task<Warehouse> AddSecondMainWarehouseAsync()
    {
        var main = await InventoryService.EnsureDefaultWarehouseAsync(_db);
        var warehouse = new Warehouse
        {
            BranchId = main.BranchId, Code = "BRANCH2",
            Name = "انبار شعبه دوم", Type = WarehouseTypes.Main
        };
        _db.Warehouses.Add(warehouse);
        await _db.SaveChangesAsync();
        return warehouse;
    }

    private async Task<decimal> BalanceAsync(
        int warehouseId, int productId, string? batchCode = null)
    {
        var query = _db.InventoryBalances.AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId && b.ProductId == productId);
        if (batchCode is not null)
            query = query.Where(b => b.StockBatch!.BatchCode == batchCode);
        return await query.SumAsync(b => (decimal?)b.Quantity) ?? 0;
    }

    private static CreateTransferRequest Transfer(
        int toWarehouseId, int productId, decimal quantity, string? key = null,
        string? reason = null, int? stockBatchId = null) =>
        new(null, toWarehouseId, reason,
            new[] { new TransferItemRequest(productId, quantity, null, stockBatchId) },
            key);

    [Fact]
    public async Task Transfer_ShipAndReceive_TotalStockConstant()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "EARLY", 10);
        await ReceiptAsync(product.Id, 10, "LATE", 90);
        var destination = await AddSecondMainWarehouseAsync();
        var main = await WarehouseAsync(WarehouseTypes.Main);
        var transit = await WarehouseAsync(WarehouseTypes.Transit);

        var created = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 15, key: "tr-1"));
        Assert.Equal(TransferResultStatus.Created, created.Status);
        Assert.Equal(TransferStatuses.Draft, created.Transfer!.Status);
        // تخصیص FEFO: EARLY کامل و LATE جزئی؛ پیش‌نویس موجودی را کم نمی‌کند.
        var lines = created.Transfer.Lines.OrderBy(l => l.Id).ToList();
        Assert.Equal("EARLY", lines[0].StockBatch!.BatchCode);
        Assert.Equal(10, lines[0].Quantity);
        Assert.Equal(5, lines[1].Quantity);
        Assert.Equal(20, await BalanceAsync(main.Id, product.Id));

        var shipped = await TransferService.ShipAsync(
            _db, created.Transfer.Id, new TransferActionRequest("ship-1"));
        Assert.Equal(TransferResultStatus.Ok, shipped.Status);
        Assert.Equal(TransferStatuses.InTransit, shipped.Transfer!.Status);
        Assert.Equal(5, await BalanceAsync(main.Id, product.Id));
        Assert.Equal(15, await BalanceAsync(transit.Id, product.Id));
        Assert.Equal(0, await BalanceAsync(destination.Id, product.Id));

        var received = await TransferService.ReceiveAsync(
            _db, created.Transfer.Id,
            new ReceiveTransferRequest(null, null, "recv-1"));
        Assert.Equal(TransferResultStatus.Ok, received.Status);
        Assert.Equal(TransferStatuses.Received, received.Transfer!.Status);
        Assert.Equal(5, await BalanceAsync(main.Id, product.Id));
        Assert.Equal(0, await BalanceAsync(transit.Id, product.Id));
        Assert.Equal(15, await BalanceAsync(destination.Id, product.Id));
        // بچ و تاریخ انقضا در انتقال عوض نمی‌شود.
        Assert.Equal(10, await BalanceAsync(destination.Id, product.Id, "EARLY"));
        Assert.Equal(5, await BalanceAsync(destination.Id, product.Id, "LATE"));
        // دفتر: ۲ رسید + ۴ گردش انتقال (خروج/ورود هر خط) و ۲ گردش رسید.
        Assert.Equal(2, await _db.StockMovements.CountAsync(
            m => m.MovementType == MovementTypes.TransferOut
                && m.WarehouseId == main.Id));
        Assert.Equal(2, await _db.StockMovements.CountAsync(
            m => m.MovementType == MovementTypes.TransferIn
                && m.WarehouseId == destination.Id));
    }

    [Fact]
    public async Task Transfer_PartialReceiveAndShortage_HasSeparateDocument()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var destination = await AddSecondMainWarehouseAsync();
        var transit = await WarehouseAsync(WarehouseTypes.Transit);

        var created = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 10));
        var transferId = created.Transfer!.Id;
        var lineId = created.Transfer.Lines.Single().Id;
        await TransferService.ShipAsync(
            _db, transferId, new TransferActionRequest("ship-1"));

        var partial = await TransferService.ReceiveAsync(_db, transferId,
            new ReceiveTransferRequest(
                new[] { new ReceiveTransferLineRequest(lineId, 6) },
                null, "recv-1"));
        Assert.Equal(TransferStatuses.PartiallyReceived, partial.Transfer!.Status);
        Assert.Equal(4, await BalanceAsync(transit.Id, product.Id));
        Assert.Equal(6, await BalanceAsync(destination.Id, product.Id));

        // کسری بدون دلیل رد می‌شود.
        var noReason = await TransferService.ReceiveAsync(_db, transferId,
            new ReceiveTransferRequest(
                new[] { new ReceiveTransferLineRequest(lineId, 3, 1) },
                null, "recv-x"));
        Assert.Equal(TransferResultStatus.BadRequest, noReason.Status);

        var rest = await TransferService.ReceiveAsync(_db, transferId,
            new ReceiveTransferRequest(
                new[] { new ReceiveTransferLineRequest(lineId, 3, 1) },
                "یک عدد در راه آسیب دید", "recv-2"));
        Assert.Equal(TransferStatuses.Received, rest.Transfer!.Status);
        Assert.Equal(0, await BalanceAsync(transit.Id, product.Id));
        Assert.Equal(9, await BalanceAsync(destination.Id, product.Id));
        var line = rest.Transfer.Lines.Single();
        Assert.Equal(9, line.ReceivedQuantity);
        Assert.Equal(1, line.ShortageQuantity);
        // کسری سند تعدیل جدا با دلیل دارد.
        var shortage = await _db.StockMovements.AsNoTracking().SingleAsync(
            m => m.MovementType == MovementTypes.AdjustmentOut);
        Assert.Equal(1, shortage.Quantity);
        Assert.Contains("کسری انتقال", shortage.Description);
    }

    [Fact]
    public async Task Transfer_CancelInTransit_RestoresSource_AndAfterPartialReceiveRejected()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var destination = await AddSecondMainWarehouseAsync();
        var main = await WarehouseAsync(WarehouseTypes.Main);
        var transit = await WarehouseAsync(WarehouseTypes.Transit);

        var created = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 4));
        await TransferService.ShipAsync(
            _db, created.Transfer!.Id, new TransferActionRequest("ship-1"));
        Assert.Equal(6, await BalanceAsync(main.Id, product.Id));

        var cancelled = await TransferService.CancelAsync(
            _db, created.Transfer.Id,
            new TransferActionRequest("cancel-1", "اشتباه در مقصد"));
        Assert.Equal(TransferResultStatus.Ok, cancelled.Status);
        Assert.Equal(TransferStatuses.Cancelled, cancelled.Transfer!.Status);
        Assert.Equal(10, await BalanceAsync(main.Id, product.Id));
        Assert.Equal(0, await BalanceAsync(transit.Id, product.Id));

        // پس از رسید جزئی لغو ممکن نیست.
        var second = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 5));
        var lineId = second.Transfer!.Lines.Single().Id;
        await TransferService.ShipAsync(
            _db, second.Transfer.Id, new TransferActionRequest("ship-2"));
        await TransferService.ReceiveAsync(_db, second.Transfer.Id,
            new ReceiveTransferRequest(
                new[] { new ReceiveTransferLineRequest(lineId, 2) },
                null, "recv-1"));
        var cancelLate = await TransferService.CancelAsync(
            _db, second.Transfer.Id, new TransferActionRequest("cancel-2"));
        Assert.Equal(TransferResultStatus.Conflict, cancelLate.Status);
        Assert.Equal(3, await BalanceAsync(transit.Id, product.Id));
    }

    [Fact]
    public async Task Transfer_ReservedStockCannotBeTransferred()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var destination = await AddSecondMainWarehouseAsync();
        var reservation = await ReservationService.CreateAsync(_db,
            new CreateReservationRequest(null, "Order", 1001,
                new[] { new ReservationItemRequest(product.Id, 8, null) },
                null, 48));
        Assert.Equal(ReservationStatus.Created, reservation.Status);

        var tooMuch = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 5));
        Assert.Equal(TransferResultStatus.BadRequest, tooMuch.Status);
        Assert.Equal(2, tooMuch.Available);

        var ok = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 2));
        Assert.Equal(TransferResultStatus.Created, ok.Status);
        var shipped = await TransferService.ShipAsync(
            _db, ok.Transfer!.Id, new TransferActionRequest("ship-1"));
        Assert.Equal(TransferResultStatus.Ok, shipped.Status);
        // فیزیکی مبدأ ۸ و همه‌اش رزروشده است.
        var main = await WarehouseAsync(WarehouseTypes.Main);
        var balance = await _db.InventoryBalances.AsNoTracking().SingleAsync(
            b => b.WarehouseId == main.Id && b.ProductId == product.Id);
        Assert.Equal(8, balance.Quantity);
        Assert.Equal(8, balance.ReservedQuantity);
    }

    [Fact]
    public async Task Transfer_IdempotentCreateShipReceiveCancel()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var destination = await AddSecondMainWarehouseAsync();
        var main = await WarehouseAsync(WarehouseTypes.Main);
        var transit = await WarehouseAsync(WarehouseTypes.Transit);

        var created = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 6, key: "tr-1"));
        var createdRepeat = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 6, key: "tr-1"));
        Assert.Equal(TransferResultStatus.Replayed, createdRepeat.Status);
        Assert.Equal(created.Transfer!.Id, createdRepeat.Transfer!.Id);
        Assert.Equal(1, await _db.StockTransfers.CountAsync());

        var id = created.Transfer.Id;
        await TransferService.ShipAsync(_db, id, new TransferActionRequest("ship-1"));
        var shipRepeat = await TransferService.ShipAsync(
            _db, id, new TransferActionRequest("ship-1"));
        Assert.Equal(TransferResultStatus.Replayed, shipRepeat.Status);
        Assert.Equal(4, await BalanceAsync(main.Id, product.Id));
        Assert.Equal(6, await BalanceAsync(transit.Id, product.Id));

        // ارسال دوباره با کلید تازه تعارض وضعیت است.
        var shipAgain = await TransferService.ShipAsync(
            _db, id, new TransferActionRequest("ship-2"));
        Assert.Equal(TransferResultStatus.Conflict, shipAgain.Status);

        await TransferService.ReceiveAsync(_db, id,
            new ReceiveTransferRequest(null, null, "recv-1"));
        var receiveRepeat = await TransferService.ReceiveAsync(_db, id,
            new ReceiveTransferRequest(null, null, "recv-1"));
        Assert.Equal(TransferResultStatus.Replayed, receiveRepeat.Status);
        Assert.Equal(6, await BalanceAsync(destination.Id, product.Id));

        var second = await TransferService.CreateAsync(
            _db, Transfer(destination.Id, product.Id, 2, key: "tr-2"));
        await TransferService.ShipAsync(
            _db, second.Transfer!.Id, new TransferActionRequest("ship-3"));
        await TransferService.CancelAsync(
            _db, second.Transfer.Id, new TransferActionRequest("cancel-1"));
        var cancelRepeat = await TransferService.CancelAsync(
            _db, second.Transfer.Id, new TransferActionRequest("cancel-1"));
        Assert.Equal(TransferResultStatus.Replayed, cancelRepeat.Status);
        Assert.Equal(4, await BalanceAsync(main.Id, product.Id));
        Assert.Equal(0, await BalanceAsync(transit.Id, product.Id));
    }

    [Fact]
    public async Task Transfer_ToQuarantineNeedsReason_ExpiredBatchOnlyToQuarantine()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "OLD", 5);
        var batch = await _db.StockBatches.SingleAsync();
        batch.ExpiryDate = Today.AddDays(-1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var destination = await AddSecondMainWarehouseAsync();
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);

        // بچ منقضی به انبار اصلی منتقل نمی‌شود.
        var toMain = await TransferService.CreateAsync(_db,
            Transfer(destination.Id, product.Id, 4, stockBatchId: batch.Id));
        Assert.Equal(TransferResultStatus.BadRequest, toMain.Status);

        // مقصد قرنطینه بدون دلیل رد می‌شود.
        var noReason = await TransferService.CreateAsync(_db,
            Transfer(quarantine.Id, product.Id, 4, stockBatchId: batch.Id));
        Assert.Equal(TransferResultStatus.BadRequest, noReason.Status);

        var ok = await TransferService.CreateAsync(_db,
            Transfer(quarantine.Id, product.Id, 4,
                reason: "منقضی شده، برای تعیین تکلیف", stockBatchId: batch.Id));
        Assert.Equal(TransferResultStatus.Created, ok.Status);
        await TransferService.ShipAsync(
            _db, ok.Transfer!.Id, new TransferActionRequest("ship-1"));
        var received = await TransferService.ReceiveAsync(_db, ok.Transfer.Id,
            new ReceiveTransferRequest(null, null, "recv-1"));
        Assert.Equal(TransferStatuses.Received, received.Transfer!.Status);
        Assert.Equal(4, await BalanceAsync(quarantine.Id, product.Id));
    }

    [Fact]
    public async Task Quarantine_ReturnReleaseAndWriteOff()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var main = await WarehouseAsync(WarehouseTypes.Main);
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);
        var batch = await _db.StockBatches.AsNoTracking().SingleAsync();

        // مرجوعی بدون دلیل رد می‌شود.
        var noReason = await QuarantineService.ReceiveReturnAsync(_db,
            new ReturnToQuarantineRequest(product.Id, null, 5, null, batch.Id,
                null, null, null, "Order", 1001, null));
        Assert.Equal(MovementStatus.BadRequest, noReason.Status);

        var returned = await QuarantineService.ReceiveReturnAsync(_db,
            new ReturnToQuarantineRequest(product.Id, null, 5, null, batch.Id,
                null, null, "مرجوعی مشتری، نیازمند بررسی", "Order", 1001, "ret-1"));
        Assert.Equal(MovementStatus.Created, returned.Status);
        Assert.Equal(MovementTypes.ReturnToQuarantine,
            returned.Movement!.MovementType);
        Assert.Equal(5, await BalanceAsync(quarantine.Id, product.Id));
        // موجودی قرنطینه قابل رزرو نیست.
        var reserve = await ReservationService.CreateAsync(_db,
            new CreateReservationRequest(quarantine.Id, "Order", 7,
                new[] { new ReservationItemRequest(product.Id, 1, null) },
                null, 48));
        Assert.Equal(ReservationStatus.BadRequest, reserve.Status);

        // تکرار ورود مرجوعی با همان کلید موجودی را دوبار زیاد نمی‌کند.
        var repeat = await QuarantineService.ReceiveReturnAsync(_db,
            new ReturnToQuarantineRequest(product.Id, null, 5, null, batch.Id,
                null, null, "مرجوعی مشتری، نیازمند بررسی", "Order", 1001, "ret-1"));
        Assert.Equal(MovementStatus.Replayed, repeat.Status);
        Assert.Equal(5, await BalanceAsync(quarantine.Id, product.Id));

        // برگشت ۳ عدد سالم به انبار اصلی با نتیجه بررسی.
        var released = await QuarantineService.ReleaseAsync(_db,
            new ReleaseFromQuarantineRequest(product.Id, null, null, batch.Id,
                3, null, "بررسی شد؛ سالم است", "rel-1"));
        Assert.Equal(MovementStatus.Created, released.Status);
        Assert.Equal(2, released.Movements!.Count);
        Assert.Equal(2, await BalanceAsync(quarantine.Id, product.Id));
        Assert.Equal(13, await BalanceAsync(main.Id, product.Id));

        var releaseRepeat = await QuarantineService.ReleaseAsync(_db,
            new ReleaseFromQuarantineRequest(product.Id, null, null, batch.Id,
                3, null, "بررسی شد؛ سالم است", "rel-1"));
        Assert.Equal(MovementStatus.Replayed, releaseRepeat.Status);
        Assert.Equal(13, await BalanceAsync(main.Id, product.Id));

        // حذف آسیب باقی‌مانده‌ی قرنطینه.
        var writeOff = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, quarantine.Id, batch.Id, 2, null,
                "Damage", "بسته‌بندی آسیب دیده و غیرقابل فروش است", "wo-1"));
        Assert.Equal(MovementStatus.Created, writeOff.Status);
        Assert.Equal(MovementTypes.DamageWriteOff,
            writeOff.Movement!.MovementType);
        Assert.Equal(0, await BalanceAsync(quarantine.Id, product.Id));

        var writeOffRepeat = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, quarantine.Id, batch.Id, 2, null,
                "Damage", "بسته‌بندی آسیب دیده و غیرقابل فروش است", "wo-1"));
        Assert.Equal(MovementStatus.Replayed, writeOffRepeat.Status);
        Assert.Equal(0, await BalanceAsync(quarantine.Id, product.Id));
    }

    [Fact]
    public async Task Quarantine_ReturnWithUnknownBatch_CreatesMarkedReturnBatch()
    {
        var product = await AddProductAsync();
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);

        var returned = await QuarantineService.ReceiveReturnAsync(_db,
            new ReturnToQuarantineRequest(product.Id, null, 4, null, null,
                "RET-1", Today.AddDays(20), "مرجوعی بدون بچ مشخص",
                "CustomerReturn", 55, "ret-1"));
        Assert.Equal(MovementStatus.Created, returned.Status);
        Assert.True(returned.Movement!.StockBatch!.IsReturnBatch);
        Assert.Equal(4, await BalanceAsync(quarantine.Id, product.Id));
    }

    [Fact]
    public async Task WriteOff_ExpiredFromMain_AndRules()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "OLD", 5);
        await ReceiptAsync(product.Id, 10, "FRESH", 90);
        var old = await _db.StockBatches.SingleAsync(b => b.BatchCode == "OLD");
        old.ExpiryDate = Today.AddDays(-2);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var main = await WarehouseAsync(WarehouseTypes.Main);
        var fresh = await _db.StockBatches.AsNoTracking()
            .SingleAsync(b => b.BatchCode == "FRESH");

        // سند انقضا روی بچ سالم رد می‌شود.
        var wrongKind = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, null, fresh.Id, 1, null,
                "Expiry", "اشتباه", null));
        Assert.Equal(MovementStatus.BadRequest, wrongKind.Status);

        // بدون بچ مشخص، سند انقضا فقط از بچ منقضی برمی‌دارد.
        var writeOff = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, null, null, 10, null,
                "Expiry", "انقضای بچ OLD", "wo-1"));
        Assert.Equal(MovementStatus.Created, writeOff.Status);
        Assert.Equal(MovementTypes.ExpiryWriteOff,
            writeOff.Movement!.MovementType);
        Assert.Equal(0, await BalanceAsync(main.Id, product.Id, "OLD"));
        Assert.Equal(10, await BalanceAsync(main.Id, product.Id, "FRESH"));

        var repeat = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, null, null, 10, null,
                "Expiry", "انقضای بچ OLD", "wo-1"));
        Assert.Equal(MovementStatus.Replayed, repeat.Status);
        Assert.Equal(10, await BalanceAsync(main.Id, product.Id));

        // بیش از موجودی منقضی سند انقضا زده نمی‌شود.
        var tooMuch = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, null, null, 1, null,
                "Expiry", "دیگر منقضی نیست", "wo-2"));
        Assert.Equal(MovementStatus.BadRequest, tooMuch.Status);
        Assert.Equal(0, tooMuch.Available);
    }

    [Fact]
    public async Task Quarantine_ExpiredBatchCannotReleaseToMain()
    {
        var product = await AddProductAsync();
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);
        var returned = await QuarantineService.ReceiveReturnAsync(_db,
            new ReturnToQuarantineRequest(product.Id, null, 4, null, null,
                "RET-OLD", Today.AddDays(-1), "مرجوعی منقضی",
                "CustomerReturn", 9, "ret-1"));
        Assert.Equal(MovementStatus.Created, returned.Status);
        var batchId = returned.Movement!.StockBatchId;

        var release = await QuarantineService.ReleaseAsync(_db,
            new ReleaseFromQuarantineRequest(product.Id, null, null, batchId,
                4, null, "بررسی شد", "rel-1"));
        Assert.Equal(MovementStatus.BadRequest, release.Status);
        Assert.Equal(4, await BalanceAsync(quarantine.Id, product.Id));

        var writeOff = await QuarantineService.WriteOffAsync(_db,
            new WriteOffRequest(product.Id, quarantine.Id, batchId, 4, null,
                "Expiry", "منقضی و غیرقابل فروش", "wo-1"));
        Assert.Equal(MovementStatus.Created, writeOff.Status);
        Assert.Equal(0, await BalanceAsync(quarantine.Id, product.Id));
    }

    [Fact]
    public async Task ManualMovement_TransitAndQuarantineOutBlocked()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 30);
        var transit = await WarehouseAsync(WarehouseTypes.Transit);
        var quarantine = await WarehouseAsync(WarehouseTypes.Quarantine);

        var transitIn = await InventoryService.CreateMovementAsync(
            _db, product.Id, "in", 1, "دستی", null, transit.Id);
        Assert.Equal(MovementStatus.BadRequest, transitIn.Status);

        var quarantineOut = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 1, "دستی", null, quarantine.Id);
        Assert.Equal(MovementStatus.BadRequest, quarantineOut.Status);
    }
}
