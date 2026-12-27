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

// ورود دسته‌ای CSV/Excel و انبارگردانی دوره‌ای روی SQLite در حافظه؛
// تراکنش و ایندکس یکتا واقعی‌اند، قفل مشورتی PostgreSQL اینجا اجرا نمی‌شود.
public class ImportStocktakeTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly ActorContext Actor =
        new(1, "admin", "مدیر", ["system-admin"], []);

    public ImportStocktakeTests()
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

    private static List<string[]> Csv(string text)
    {
        var parsed = TabularFile.Parse(Encoding.UTF8.GetBytes(text), "x.csv");
        Assert.True(parsed.Ok, parsed.Error);
        return parsed.Rows!;
    }

    private async Task<(Warehouse Warehouse, Product Product, StockBatch Batch)>
        SeedStockAsync(decimal quantity = 10, decimal reserved = 0)
    {
        var warehouse = await InventoryService.EnsureDefaultWarehouseAsync(_db);
        var product = new Product
        {
            Code = "P-1", Name = "برنج", Category = "مواد غذایی",
            Unit = "کیلو", Price = 1000, Barcode = "6260001"
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        var batch = new StockBatch
        {
            ProductId = product.Id, BatchCode = "B-1",
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(6))
        };
        _db.StockBatches.Add(batch);
        await _db.SaveChangesAsync();
        _db.InventoryBalances.Add(new InventoryBalance
        {
            WarehouseId = warehouse.Id, ProductId = product.Id,
            StockBatchId = batch.Id, Quantity = quantity,
            ReservedQuantity = reserved
        });
        await _db.SaveChangesAsync();
        return (warehouse, product, batch);
    }

    [Fact]
    public void CsvParser_HandlesSemicolonQuotesAndPersianDigits()
    {
        var rows = Csv("کد کالا;نام کالا;قیمت فروش\nP-9;\"روغن; مایع\";۱۲٬۵۰۰\n");
        Assert.Equal("روغن; مایع", rows[1][1]);
        Assert.True(TabularFile.TryParseDecimal(rows[1][2], out var price));
        Assert.Equal(12500, price);
    }

    [Fact]
    public void XlsxParser_ReadsSharedStringsAndNumbers()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Entry(string name, string content)
            {
                using var writer = new StreamWriter(
                    zip.CreateEntry(name).Open(), Encoding.UTF8);
                writer.Write(content);
            }
            Entry("xl/sharedStrings.xml",
                """<?xml version="1.0"?><sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" count="4"><si><t>code</t></si><si><t>name</t></si><si><t>price</t></si><si><t>P-7</t></si><si><t>چای</t></si></sst>""");
            Entry("xl/worksheets/sheet1.xml",
                """<?xml version="1.0"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="s"><v>2</v></c></row><row r="2"><c r="A2" t="s"><v>3</v></c><c r="B2" t="s"><v>4</v></c><c r="C2"><v>45000</v></c></row></sheetData></worksheet>""");
        }
        var parsed = TabularFile.Parse(stream.ToArray(), "products.xlsx");
        Assert.True(parsed.Ok, parsed.Error);
        Assert.Equal(["P-7", "چای", "45000"], parsed.Rows![1]);
    }

    [Fact]
    public async Task ProductImport_PreviewWritesNothing_CommitIsIdempotent()
    {
        await SeedStockAsync();
        var rows = Csv(
            "code,name,barcode,category,unit,price\n" +
            "P-1,برنج تکراری,6260001,مواد غذایی,کیلو,1000\n" +
            "P-2,روغن,6260002,مواد غذایی,عدد,50000\n" +
            "P-2,روغن تکراری,,مواد غذایی,عدد,1\n" +
            ",بدون کد,,مواد غذایی,عدد,1\n" +
            "P-3,بارکد دیگری,6260001,مواد غذایی,عدد,1\n");
        var preview = await ImportService.PreviewProductsAsync(_db, rows);
        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(1, preview.ExistingCount);
        Assert.Equal(3, preview.ErrorCount);
        Assert.Equal(1, await _db.Products.CountAsync());

        var commit = await ImportService.CommitProductsAsync(_db, rows, Actor);
        Assert.Equal(1, commit.Created);
        Assert.Equal(1, commit.SkippedExisting);
        Assert.Equal(3, commit.ErrorRows.Count);
        var again = await ImportService.CommitProductsAsync(_db, rows, Actor);
        Assert.Equal(0, again.Created);
        Assert.Equal(2, again.SkippedExisting);
        Assert.Equal(2, await _db.Products.CountAsync());
        Assert.Contains(await _db.AuditLogs.ToListAsync(),
            a => a.Action == "import.products");
    }

    [Fact]
    public async Task CustomerImport_PersianTypeAndCredit_AndMissingHeader()
    {
        var rows = Csv(
            "کد مشتری,نام مشتری,نوع مشتری,تلفن,شهر,سقف اعتبار,مهلت پرداخت\n" +
            "C-1,فروشگاه الف,عمده‌فروش,09120000000,تهران,۵۰۰۰۰۰۰,۴۵\n" +
            "C-2,نوع خراب,نامعلوم,,,,,\n");
        var preview = await ImportService.PreviewCustomersAsync(_db, rows);
        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(1, preview.ErrorCount);
        var commit = await ImportService.CommitCustomersAsync(_db, rows, Actor);
        Assert.Equal(1, commit.Created);
        var customer = await _db.Customers.SingleAsync();
        Assert.Equal(CustomerTypes.Wholesale, customer.Type);
        Assert.Equal(5000000, customer.CreditLimit);
        Assert.Equal(45, customer.PaymentTermsDays);

        var bad = await ImportService.PreviewCustomersAsync(
            _db, Csv("foo,bar\n1,2\n"));
        Assert.NotNull(bad.FatalError);
    }

    [Fact]
    public async Task Stocktake_FullCycle_AdjustsWithMovementAndIsIdempotent()
    {
        var (warehouse, product, _) = await SeedStockAsync(10);
        var created = await StocktakeService.CreateAsync(
            _db, warehouse.Id, "شمارش ماهانه", Actor);
        Assert.Null(created.Error);
        var session = created.Session!;
        Assert.Single(session.Lines);
        Assert.Equal(10, session.Lines[0].ExpectedQuantity);

        // جلسه‌ی باز دوم برای همان انبار ممنوع است.
        var duplicate = await StocktakeService.CreateAsync(
            _db, warehouse.Id, null, Actor);
        Assert.Equal(409, duplicate.Status);

        // تأیید پیش از شمارش رد می‌شود.
        var early = await StocktakeService.ApproveAsync(
            _db, session.Id, null, Actor);
        Assert.NotNull(early.Error);

        var counted = await StocktakeService.SetCountsAsync(_db, session.Id,
            [new(session.Lines[0].Id, null, null, 7, "کسری")], Actor);
        Assert.Null(counted.Error);
        Assert.Equal(-3, counted.Session!.Lines[0].Variance);

        var approved = await StocktakeService.ApproveAsync(
            _db, session.Id, "کسری انبارگردانی", Actor);
        Assert.Null(approved.Error);
        Assert.Equal(StocktakeStatuses.Approved, approved.Session!.Status);
        var balance = await _db.InventoryBalances.AsNoTracking()
            .SingleAsync(b => b.ProductId == product.Id);
        Assert.Equal(7, balance.Quantity);
        var movement = await _db.StockMovements.AsNoTracking().SingleAsync();
        Assert.Equal(MovementTypes.AdjustmentOut, movement.MovementType);
        Assert.Equal(3, movement.Quantity);
        Assert.Equal("Stocktake", movement.ReferenceType);
        Assert.Contains("کسری انبارگردانی", movement.Description);

        // تأیید دوباره گردش تازه نمی‌سازد؛ لغو جلسه‌ی تأییدشده هم ممنوع.
        var again = await StocktakeService.ApproveAsync(
            _db, session.Id, null, Actor);
        Assert.Null(again.Error);
        Assert.Equal(1, await _db.StockMovements.CountAsync());
        var cancel = await StocktakeService.CancelAsync(
            _db, session.Id, null, Actor);
        Assert.Equal(409, cancel.Status);
        Assert.Contains(await _db.AuditLogs.ToListAsync(),
            a => a.Action == "stocktake.approve");
    }

    [Fact]
    public async Task Stocktake_FoundProduct_BlockedByReserved_AndCancel()
    {
        var (warehouse, product, _) = await SeedStockAsync(5, reserved: 4);
        var created = await StocktakeService.CreateAsync(
            _db, warehouse.Id, null, Actor);
        var session = created.Session!;
        // شمارش کمتر از رزرو: تأیید رد می‌شود و موجودی دست نمی‌خورد.
        await StocktakeService.SetCountsAsync(_db, session.Id,
            [new(session.Lines[0].Id, null, null, 2)], Actor);
        var blocked = await StocktakeService.ApproveAsync(
            _db, session.Id, null, Actor);
        Assert.NotNull(blocked.Error);
        Assert.Equal(5, (await _db.InventoryBalances.AsNoTracking()
            .SingleAsync()).Quantity);
        _db.ChangeTracker.Clear();

        // کالای پیداشده‌ی بدون خط اولیه با شمارش اضافه می‌شود.
        var found = new Product { Code = "P-9", Name = "قند", Price = 10 };
        _db.Products.Add(found);
        await _db.SaveChangesAsync();
        var counted = await StocktakeService.SetCountsAsync(_db, session.Id,
        [
            new(session.Lines[0].Id, null, null, 5),
            new(null, found.Id, null, 3)
        ], Actor);
        Assert.Null(counted.Error);
        Assert.Equal(2, counted.Session!.Lines.Count);
        var approved = await StocktakeService.ApproveAsync(
            _db, session.Id, null, Actor);
        Assert.Null(approved.Error);
        Assert.Equal(3, (await _db.InventoryBalances.AsNoTracking()
            .SingleAsync(b => b.ProductId == found.Id)).Quantity);
        // گردش اصلاحی فقط برای کالای پیداشده ساخته شده است.
        Assert.Equal(found.Id, (await _db.StockMovements.AsNoTracking()
            .SingleAsync()).ProductId);
        _ = product;
    }

    [Fact]
    public async Task Stocktake_CancelOpenSession_AllowsNewOne()
    {
        var (warehouse, _, _) = await SeedStockAsync();
        var created = await StocktakeService.CreateAsync(
            _db, warehouse.Id, null, Actor);
        var cancelled = await StocktakeService.CancelAsync(
            _db, created.Session!.Id, "اشتباه", Actor);
        Assert.Equal(StocktakeStatuses.Cancelled, cancelled.Session!.Status);
        var next = await StocktakeService.CreateAsync(
            _db, warehouse.Id, null, Actor);
        Assert.Null(next.Error);
    }

    [Fact]
    public void Permissions_ExistAndGrantedToSensibleRoles()
    {
        var codes = AuthSeed.PermissionCodes;
        foreach (var code in new[]
        {
            "import.products", "import.customers", "stocktake.view",
            "stocktake.create", "stocktake.count", "stocktake.approve"
        })
            Assert.Contains(code, codes);
        // شناسه‌ها به انتهای کاتالوگ اضافه شده‌اند (۱۲۸ تا ۱۳۳).
        Assert.Equal(133, AuthSeed.Permissions.Max(p => p.Id));
        var roleCode = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permCode = AuthSeed.Permissions.ToDictionary(p => p.Id, p => p.Code);
        var grants = AuthSeed.RolePermissions
            .Select(rp => (roleCode[rp.RoleId], permCode[rp.PermissionId]))
            .ToHashSet();
        Assert.Contains(("warehouse-manager", "stocktake.approve"), grants);
        Assert.Contains(("warehouse-manager", "import.products"), grants);
        Assert.Contains(("sales-manager", "import.customers"), grants);
        Assert.Contains(("storekeeper", "stocktake.count"), grants);
        Assert.DoesNotContain(("storekeeper", "stocktake.approve"), grants);
        Assert.DoesNotContain(("sales-rep", "import.customers"), grants);
    }
}
