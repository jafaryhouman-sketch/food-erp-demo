using System.IO.Compression;
using System.Text;
using Haseb.Api;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// ممیزی فاز C: سیاست GPS، مرجع تصویر، محافظ Excel و جدایی مغایرت
// قفسه از موجودی انبار. روی SQLite در حافظه؛ endpointهای HTTP در
// تست دود سرتاسری پوشش داده می‌شوند.
public class AuditCTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly ActorContext Counter =
        new(2, "counter", "شمارشگر", ["shop-manager"], []);
    private static readonly ActorContext Manager =
        new(3, "manager", "مدیر مغازه", ["shop-manager"], []);

    public AuditCTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<HasebDbContext>()
            .UseSqlite(_connection).Options;
        _db = new HasebDbContext(options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData("Completed", true)]
    [InlineData("Closed", true)]
    [InlineData("Cancelled", true)]
    [InlineData("Departed", false)]
    [InlineData("InProgress", false)]
    [InlineData("Planned", false)]
    public void Gps_ClosedTripIsRejected(string status, bool closed) =>
        Assert.Equal(closed, GpsPolicy.IsClosedTrip(status));

    [Fact]
    public void Gps_RetentionAndBranchScope()
    {
        Assert.Equal(90, GpsPolicy.RetentionDays(null));
        Assert.Equal(90, GpsPolicy.RetentionDays("خراب"));
        Assert.Equal(30, GpsPolicy.RetentionDays("30"));
        Assert.True(GpsPolicy.BranchAllowed(7, null));
        Assert.True(GpsPolicy.BranchAllowed(7, "3,7"));
        Assert.False(GpsPolicy.BranchAllowed(7, "3,4"));
    }

    [Theory]
    [InlineData("https://cdn.example.com/shelf/1.jpg", true)]
    [InlineData("media/shelf-1.mp4", true)]
    [InlineData("uploads/2026/shelf.webp", true)]
    [InlineData("local-file:IMG_0001.jpg", true)]
    [InlineData("javascript:alert(1).jpg", false)]
    [InlineData("data:image/png;base64,AAAA", false)]
    [InlineData("/etc/passwd.jpg", false)]
    [InlineData("media/../secret.jpg", false)]
    [InlineData("https://user:pass@example.com/a.jpg", false)]
    [InlineData("http://example.com/a.jpg", false)]
    [InlineData("media/shelf.exe", false)]
    [InlineData("local-file:../a.jpg", false)]
    public void MediaReference_Validation(string value, bool valid) =>
        Assert.Equal(valid, MediaReference.Validate(value, true) is null);

    [Fact]
    public void Pagination_NormalizesAndSlices()
    {
        Assert.Equal((1, 100), Pagination.Normalize(null, null));
        Assert.Equal((1, 500), Pagination.Normalize(0, 9999));
        Assert.False(Pagination.Requested(null, null));
        Assert.True(Pagination.Requested(null, 50));
        Assert.Equal([3, 4], Pagination.Slice([1, 2, 3, 4, 5], 2, 2));
    }

    private static byte[] Xlsx(Action<ZipArchive> fill)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            fill(zip);
        return stream.ToArray();
    }

    private static void Entry(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(
            zip.CreateEntry(name).Open(), Encoding.UTF8);
        writer.Write(content);
    }

    [Fact]
    public void Excel_RejectsTooManyZipEntries()
    {
        var bytes = Xlsx(zip =>
        {
            for (var i = 0; i <= TabularFile.MaxZipEntries; i++)
                Entry(zip, $"xl/extra{i}.xml", "<x/>");
            Entry(zip, "xl/worksheets/sheet1.xml",
                "<worksheet><sheetData><row><c r=\"A1\"><v>1</v></c></row></sheetData></worksheet>");
        });
        Assert.False(TabularFile.Parse(bytes, "x.xlsx").Ok);
    }

    [Fact]
    public void Excel_RejectsZipBombRatio()
    {
        // یک مدخل بزرگِ بسیار فشرده‌پذیر: نسبت بازشده/فشرده > ۱۰۰.
        var big = new string('a', 2 * 1024 * 1024);
        var bytes = Xlsx(zip =>
        {
            Entry(zip, "xl/sharedStrings.xml",
                $"<sst><si><t>{big}</t></si></sst>");
            Entry(zip, "xl/worksheets/sheet1.xml",
                "<worksheet><sheetData><row><c r=\"A1\"><v>1</v></c></row></sheetData></worksheet>");
        });
        Assert.True(bytes.Length < TabularFile.MaxBytes);
        Assert.False(TabularFile.Parse(bytes, "x.xlsx").Ok);
    }

    [Fact]
    public void Excel_RejectsDtdAndTooManyColumns()
    {
        var dtd = Xlsx(zip => Entry(zip, "xl/worksheets/sheet1.xml",
            "<?xml version=\"1.0\"?><!DOCTYPE worksheet [<!ENTITY x \"y\">]>" +
            "<worksheet><sheetData><row><c r=\"A1\"><v>&x;</v></c></row></sheetData></worksheet>"));
        Assert.False(TabularFile.Parse(dtd, "x.xlsx").Ok);

        var wide = Xlsx(zip => Entry(zip, "xl/worksheets/sheet1.xml",
            "<worksheet><sheetData><row><c r=\"ZZ1\"><v>1</v></c></row></sheetData></worksheet>"));
        Assert.False(TabularFile.Parse(wide, "x.xlsx").Ok);

        var csvWide = string.Join(",", Enumerable.Range(1, 100)
            .Select(i => $"c{i}")) + "\n1\n";
        Assert.False(TabularFile.Parse(
            Encoding.UTF8.GetBytes(csvWide), "x.csv").Ok);
    }

    private async Task<(Warehouse Warehouse, Product Product,
        ShelfSlot SlotA, ShelfSlot SlotB)> SeedShelfAsync(decimal stock)
    {
        var warehouse = await InventoryService
            .EnsureDefaultWarehouseAsync(_db);
        var product = new Product
        {
            Code = "P-1", Name = "چای", Category = "مواد غذایی",
            Unit = "عدد", Price = 1000
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        var batch = new StockBatch { ProductId = product.Id, BatchCode = "B-1" };
        _db.StockBatches.Add(batch);
        await _db.SaveChangesAsync();
        _db.InventoryBalances.Add(new InventoryBalance
        {
            WarehouseId = warehouse.Id, ProductId = product.Id,
            StockBatchId = batch.Id, Quantity = stock
        });
        var slotA = new ShelfSlot
        {
            WarehouseId = warehouse.Id, Code = "A1", LocationName = "قفسه ۱",
            ProductId = product.Id, Capacity = 10
        };
        var slotB = new ShelfSlot
        {
            WarehouseId = warehouse.Id, Code = "A2", LocationName = "قفسه ۲",
            ProductId = product.Id, Capacity = 10
        };
        _db.ShelfSlots.AddRange(slotA, slotB);
        await _db.SaveChangesAsync();
        return (warehouse, product, slotA, slotB);
    }

    [Fact]
    public async Task Visual_ExpectedAllocatesWarehouseWithoutDoubleCount()
    {
        var (warehouse, _, slotA, slotB) = await SeedShelfAsync(12);
        var map = await RetailService.ExpectedSlotQuantitiesAsync(
            _db, [slotA, slotB]);
        // موجودی انبار ۱۲ است؛ دو قفسه نباید هرکدام ۱۰ «مورد انتظار» بگیرند.
        Assert.Equal(10, map[slotA.Id]);
        Assert.Equal(2, map[slotB.Id]);
        Assert.Equal(12, map.Values.Sum());
        Assert.Equal(12, await RetailService.WarehouseQuantityAsync(
            _db, warehouse.Id, slotA.ProductId));
    }

    [Fact]
    public async Task Visual_ApproveDoesNotAdjustWarehouseStock()
    {
        var (warehouse, product, slotA, _) = await SeedShelfAsync(12);
        var created = await RetailService.CreateVisualSessionAsync(
            _db, warehouse.Id, "media/shelf-a1.jpg", null,
            [(slotA.Id, 4, "Manual", 99, null)], Counter);
        Assert.NotNull(created.Value);
        var line = created.Value!.Lines.Single();
        Assert.Equal(10, line.ExpectedQuantity);
        Assert.Equal(-6, line.Variance);
        // شمارش دستی اطمینان ندارد؛ عدد فرستاده‌شده دور انداخته می‌شود.
        Assert.Null(line.ConfidencePercent);

        var decided = await RetailService.DecideVisualSessionAsync(
            _db, created.Value.Id, true, "پیگیری شود", Manager);
        Assert.NotNull(decided.Value);
        Assert.Equal("Approved", decided.Value!.Status);
        // موجودی انبار دست نخورده و هیچ گردش اصلاحی ساخته نشده است.
        Assert.Equal(12, await RetailService.WarehouseQuantityAsync(
            _db, warehouse.Id, product.Id));
        Assert.Equal(0, await _db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task Visual_RejectsBadMediaAndFakeConfidence()
    {
        var (warehouse, _, slotA, _) = await SeedShelfAsync(5);
        var badMedia = await RetailService.CreateVisualSessionAsync(
            _db, warehouse.Id, "javascript:alert(1).jpg", null,
            [(slotA.Id, 1, "Manual", null, null)], Counter);
        Assert.Null(badMedia.Value);

        var noConfidence = await RetailService.CreateVisualSessionAsync(
            _db, warehouse.Id, "media/a.jpg", null,
            [(slotA.Id, 1, "AiAssisted", null, null)], Counter);
        Assert.Null(noConfidence.Value);

        var withConfidence = await RetailService.CreateVisualSessionAsync(
            _db, warehouse.Id, "media/a.jpg", null,
            [(slotA.Id, 1, "AiAssisted", 55, null)], Counter);
        Assert.NotNull(withConfidence.Value);
        Assert.Equal(55, withConfidence.Value!.Lines.Single()
            .ConfidencePercent);
    }
}
