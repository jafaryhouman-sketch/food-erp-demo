using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز A خرید و تأمین‌کنندگان: تأمین‌کننده (کد یکتا، اعتبارسنجی
// فارسی، Idempotency، حذف فقط بدون سابقه)، سفارش خرید (جمع‌ها و مالیات و
// تخفیف سمت سرور، تبدیل واحد، عکس‌برداری مهلت پرداخت، چرخه‌ی وضعیت،
// بی‌اثر بودن تأیید روی موجودی) و کاتالوگ دسترسی/نقش‌های خرید. بررسی
// ۴۰۱/۴۰۳ واقعی endpointها در بررسی زمان اجرا با PostgreSQL انجام می‌شود؛
// اینجا ماتریس نقش‌ها که مبنای همان اجبار سمت سرور است ثابت می‌شود.
public class PurchasingPhaseATests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly PurchasingSettings Settings = new(10m, 30);
    private static readonly ActorContext Manager = new(
        7, "purchasing.manager", "مدیر خرید",
        new[] { "purchasing-manager" },
        new[] { "purchase-orders.confirm", "purchase-orders.cancel" });

    public PurchasingPhaseATests()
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
        string code = "P-1", bool isActive = true, decimal? taxRate = null)
    {
        var product = new Product
        {
            Code = code, Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = 15000, IsActive = isActive,
            TrackBatch = true, TrackExpiry = true, TaxRatePercent = taxRate
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task<Supplier> AddSupplierAsync(
        string code = "S-1", int termsDays = 45, bool isActive = true)
    {
        var result = await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest(code, "پخش نمونه", "آقای نمونه", "09120000000",
                "info@example.com", "تهران", "خیابان نمونه", "1234567890",
                "411111111111", termsDays, IsActive: isActive),
            Settings.DefaultPaymentTermsDays);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        return result.Supplier!;
    }

    private async Task<PurchaseOrder> AddOrderAsync(
        Supplier supplier, Product product, string? key = null)
    {
        var result = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 10, null, 10000) },
                IdempotencyKey: key),
            Settings, actor: Manager);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        return result.Order!;
    }

    [Fact]
    public async Task CreateSupplier_DefaultsDuplicateCodeAndUniqueIndex()
    {
        var supplier = await AddSupplierAsync();
        Assert.Equal(45, supplier.PaymentTermsDays);
        Assert.True(supplier.IsActive);
        Assert.Equal(DateTimeKind.Utc, supplier.CreatedAt.Kind);

        var duplicate = await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest("S-1", "تأمین‌کننده‌ی دیگر"));
        Assert.Equal(PurchasingStatus.Conflict, duplicate.Status);
        Assert.Contains("تکراری", duplicate.Error);
        Assert.Equal(1, await _db.Suppliers.CountAsync());

        // شاخص یکتای دیتابیس پشتوانه‌ی مسابقه‌ی هم‌زمانی است: درج مستقیم
        // کد تکراری در همان شعبه حتی بدون بررسی سرویس هم رد می‌شود.
        _db.Suppliers.Add(new Supplier
        {
            BranchId = supplier.BranchId, Code = "S-1", Name = "درج مستقیم"
        });
        await Assert.ThrowsAsync<DbUpdateException>(
            () => _db.SaveChangesAsync());
        _db.ChangeTracker.Clear();
        Assert.Equal(1, await _db.Suppliers.CountAsync());
    }

    [Fact]
    public async Task CreateSupplier_ValidationIsPersianAndStrict()
    {
        var cases = new[]
        {
            new SupplierRequest("", "بدون کد"),
            new SupplierRequest("S-X", ""),
            new SupplierRequest("S-X", "تلفن نامعتبر", Phone: "abc!"),
            new SupplierRequest("S-X", "ایمیل نامعتبر", Email: "not-an-email"),
            new SupplierRequest("S-X", "مهلت نامعتبر", PaymentTermsDays: 400),
            new SupplierRequest("S-X", "مهلت منفی", PaymentTermsDays: -1)
        };
        foreach (var input in cases)
        {
            var result = await PurchasingService.CreateSupplierAsync(_db, input);
            Assert.Equal(PurchasingStatus.BadRequest, result.Status);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }
        Assert.Equal(0, await _db.Suppliers.CountAsync());

        // شناسه‌های مالیاتی اختیاری‌اند و مهلت پرداخت پیش‌فرض می‌نشیند.
        var minimal = await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest("S-MIN", "تأمین‌کننده‌ی کوچک"));
        Assert.Equal(PurchasingStatus.Created, minimal.Status);
        Assert.Equal(30, minimal.Supplier!.PaymentTermsDays);
        Assert.Null(minimal.Supplier.TaxId);
        Assert.Null(minimal.Supplier.EconomicCode);
    }

    [Fact]
    public async Task CreateSupplier_IdempotentReplayReturnsOriginal()
    {
        var input = new SupplierRequest(
            "S-9", "تأمین‌کننده‌ی ضد تکرار", IdempotencyKey: "supplier-key-1");
        var first = await PurchasingService.CreateSupplierAsync(_db, input);
        var replay = await PurchasingService.CreateSupplierAsync(_db, input);
        Assert.Equal(PurchasingStatus.Created, first.Status);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        Assert.Equal(first.Supplier!.Id, replay.Supplier!.Id);
        Assert.Equal(1, await _db.Suppliers.CountAsync());
    }

    [Fact]
    public async Task Supplier_UpdateDeactivateAndDeleteWithoutHistory()
    {
        var supplier = await AddSupplierAsync();

        var updated = await PurchasingService.UpdateSupplierAsync(_db, supplier.Id,
            new SupplierRequest("S-1", "نام تازه", PaymentTermsDays: 60));
        Assert.Equal(PurchasingStatus.Ok, updated.Status);
        Assert.Equal("نام تازه", updated.Supplier!.Name);
        Assert.Equal(60, updated.Supplier.PaymentTermsDays);

        var deactivated = await PurchasingService.SetSupplierActiveAsync(
            _db, supplier.Id, false);
        Assert.False(deactivated.Supplier!.IsActive);
        var activated = await PurchasingService.SetSupplierActiveAsync(
            _db, supplier.Id, true);
        Assert.True(activated.Supplier!.IsActive);

        var deleted = await PurchasingService.DeleteSupplierAsync(_db, supplier.Id);
        Assert.Equal(PurchasingStatus.Ok, deleted.Status);
        Assert.Equal(0, await _db.Suppliers.CountAsync());
        Assert.Equal(PurchasingStatus.NotFound,
            (await PurchasingService.DeleteSupplierAsync(_db, supplier.Id)).Status);
    }

    [Fact]
    public async Task Supplier_DeleteWithPurchaseHistoryIsConflict()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        await AddOrderAsync(supplier, product);

        var result = await PurchasingService.DeleteSupplierAsync(_db, supplier.Id);
        Assert.Equal(PurchasingStatus.Conflict, result.Status);
        Assert.Contains("غیرفعال", result.Error);
        Assert.Equal(1, await _db.Suppliers.CountAsync());

        // بچ وصل به تأمین‌کننده هم سابقه‌ی خرید است.
        var other = await AddSupplierAsync("S-2");
        _db.StockBatches.Add(new StockBatch
        {
            ProductId = product.Id, BatchCode = "B-1", SupplierId = other.Id
        });
        await _db.SaveChangesAsync();
        var batchResult = await PurchasingService.DeleteSupplierAsync(_db, other.Id);
        Assert.Equal(PurchasingStatus.Conflict, batchResult.Status);
    }

    [Fact]
    public async Task PurchaseOrder_TotalsTaxDiscountAndUnitConversion()
    {
        var supplier = await AddSupplierAsync(termsDays: 45);
        var oil = await AddProductAsync("P-OIL");
        _db.ProductUnitConversions.Add(new ProductUnitConversion
        {
            ProductId = oil.Id, UnitName = "کارتن", FactorToBase = 12,
            IsDefaultForPurchase = true
        });
        var exempt = await AddProductAsync("P-EXEMPT", taxRate: 0);
        await _db.SaveChangesAsync();

        var result = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(supplier.Id, null,
                new[]
                {
                    // ۱۰ کارتن × ۱۲۰٬۰۰۰ با ۱۰٪ تخفیف ردیف
                    new PurchaseOrderLineRequest(oil.Id, 10, "کارتن", 120000, 10),
                    // کالای معاف از مالیات: ۵ × ۲۰٬۰۰۰
                    new PurchaseOrderLineRequest(exempt.Id, 5, null, 20000)
                },
                ExpectedDeliveryDate: new DateOnly(2027, 1, 10),
                OrderDiscountPercent: 10),
            Settings, actor: Manager);

        Assert.Equal(PurchasingStatus.Created, result.Status);
        var order = result.Order!;
        Assert.Equal($"PO-{order.Id:D6}", order.OrderNumber);
        Assert.Equal(PurchaseOrderStatuses.Draft, order.Status);
        Assert.Equal(45, order.PaymentTermsDays);
        Assert.Equal(10, order.TaxRatePercent);
        Assert.Equal(1300000, order.Subtotal);
        Assert.Equal(120000, order.LineDiscountTotal);
        Assert.Equal(118000, order.OrderDiscountTotal);
        Assert.Equal(97200, order.TaxTotal);
        Assert.Equal(1159200, order.GrandTotal);

        var line1 = order.Lines[0];
        Assert.Equal(120, line1.BaseQuantity);
        Assert.Equal(12, line1.ConversionFactorToBase);
        Assert.Equal(10000, line1.BaseUnitCost);
        Assert.Equal(1200000, line1.LineSubtotal);
        Assert.Equal(108000, line1.OrderDiscountAllocated);
        Assert.Equal(97200, line1.LineTaxAmount);
        Assert.Equal(1069200, line1.LineTotal);

        var line2 = order.Lines[1];
        Assert.Equal(0, line2.TaxRatePercent);
        Assert.Equal(0, line2.LineTaxAmount);
        Assert.Equal(90000, line2.LineTotal);

        // تغییر بعدی مهلت پرداخت تأمین‌کننده سند را عوض نمی‌کند.
        await PurchasingService.UpdateSupplierAsync(_db, supplier.Id,
            new SupplierRequest("S-1", "پخش نمونه", PaymentTermsDays: 90));
        _db.ChangeTracker.Clear();
        var reloaded = await PurchasingService.LoadOrderAsync(_db, order.Id);
        Assert.Equal(45, reloaded!.PaymentTermsDays);
        Assert.Equal(1159200, reloaded.GrandTotal);
    }

    [Fact]
    public async Task PurchaseOrder_OrderDiscountAmountWinsOverPercent()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var result = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 2, null, 50000) },
                OrderDiscountPercent: 50, OrderDiscountAmount: 10000),
            Settings);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        // جمع خام ۱۰۰٬۰۰۰ − تخفیف مبلغی ۱۰٬۰۰۰ = ۹۰٬۰۰۰ + مالیات ۹٬۰۰۰
        Assert.Equal(10000, result.Order!.OrderDiscountTotal);
        Assert.Equal(9000, result.Order.TaxTotal);
        Assert.Equal(99000, result.Order.GrandTotal);
    }

    [Fact]
    public async Task PurchaseOrder_ValidationBlocksInactiveAndBadLines()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var inactiveProduct = await AddProductAsync("P-OFF", isActive: false);
        var inactiveSupplier = await AddSupplierAsync("S-OFF", isActive: false);
        await InventoryService.EnsureDefaultWarehouseAsync(_db);
        var quarantine = await _db.Warehouses
            .SingleAsync(w => w.Type == WarehouseTypes.Quarantine);

        var cases = new[]
        {
            // تأمین‌کننده‌ی غیرفعال سفارش تازه نمی‌گیرد.
            (new PurchaseOrderRequest(inactiveSupplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 1, null, 1000) }),
                PurchasingStatus.Conflict),
            // کالای غیرفعال
            (new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(inactiveProduct.Id, 1, null, 1000) }),
                PurchasingStatus.Conflict),
            // بدون ردیف
            (new PurchaseOrderRequest(supplier.Id, null,
                Array.Empty<PurchaseOrderLineRequest>()),
                PurchasingStatus.BadRequest),
            // مقدار صفر و بهای منفی و تخفیف بالای ۱۰۰
            (new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 0, null, 1000) }),
                PurchasingStatus.BadRequest),
            (new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 1, null, -5) }),
                PurchasingStatus.BadRequest),
            (new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 1, null, 1000, 101) }),
                PurchasingStatus.BadRequest),
            // واحد بدون تبدیل تعریف‌شده
            (new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 1, "پالت", 1000) }),
                PurchasingStatus.BadRequest),
            // مقصد قرنطینه نیست
            (new PurchaseOrderRequest(supplier.Id, quarantine.Id,
                new[] { new PurchaseOrderLineRequest(product.Id, 1, null, 1000) }),
                PurchasingStatus.BadRequest),
            // تأمین‌کننده‌ی ناموجود
            (new PurchaseOrderRequest(999, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 1, null, 1000) }),
                PurchasingStatus.NotFound)
        };
        foreach (var (input, expected) in cases)
        {
            var result = await PurchasingService.CreateDraftAsync(
                _db, input, Settings);
            Assert.Equal(expected, result.Status);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }
        Assert.Equal(0, await _db.PurchaseOrders.CountAsync());
    }

    [Fact]
    public async Task PurchaseOrder_CreateIdempotentReplay()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var first = await AddOrderAsync(supplier, product, key: "po-key-1");
        var replay = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 10, null, 10000) },
                IdempotencyKey: "po-key-1"),
            Settings);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        Assert.Equal(first.Id, replay.Order!.Id);
        Assert.Equal(first.OrderNumber, replay.Order.OrderNumber);
        Assert.Equal(1, await _db.PurchaseOrders.CountAsync());
    }

    [Fact]
    public async Task Confirm_LeavesStockUnchangedAndAuditsActor()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var main = await InventoryService.EnsureDefaultWarehouseAsync(_db);
        var batch = new StockBatch { ProductId = product.Id, BatchCode = "B-1" };
        _db.StockBatches.Add(batch);
        await _db.SaveChangesAsync();
        _db.InventoryBalances.Add(new InventoryBalance
        {
            WarehouseId = main.Id, ProductId = product.Id,
            StockBatchId = batch.Id, Quantity = 40
        });
        await _db.SaveChangesAsync();
        var movementsBefore = await _db.StockMovements.CountAsync();

        var order = await AddOrderAsync(supplier, product);
        var confirmed = await PurchasingService.ConfirmAsync(_db, order.Id,
            new PurchaseOrderActionRequest(IdempotencyKey: "confirm-1"),
            actor: Manager);
        Assert.Equal(PurchasingStatus.Ok, confirmed.Status);
        Assert.Equal(PurchaseOrderStatuses.Confirmed, confirmed.Order!.Status);
        Assert.Equal(Manager.UserId, confirmed.Order.ConfirmedByUserId);
        Assert.NotNull(confirmed.Order.ConfirmedAt);

        // قاعده‌ی قطعی: تأیید سفارش خرید موجودی را زیاد نمی‌کند.
        _db.ChangeTracker.Clear();
        Assert.Equal(movementsBefore, await _db.StockMovements.CountAsync());
        Assert.Equal(40, await _db.InventoryBalances
            .Where(b => b.ProductId == product.Id)
            .SumAsync(b => b.Quantity));

        var audit = await _db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "purchase-orders.confirm");
        Assert.Equal(Manager.UserId, audit.ActorUserId);
        Assert.Equal(order.Id.ToString(), audit.EntityId);

        // تکرار با همان کلید پاسخ قبلی و با کلید دیگر تعارض است.
        var replay = await PurchasingService.ConfirmAsync(_db, order.Id,
            new PurchaseOrderActionRequest(IdempotencyKey: "confirm-1"),
            actor: Manager);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        var again = await PurchasingService.ConfirmAsync(_db, order.Id,
            new PurchaseOrderActionRequest(IdempotencyKey: "confirm-2"),
            actor: Manager);
        Assert.Equal(PurchasingStatus.Conflict, again.Status);
        Assert.Contains("تأییدشده", again.Error);
    }

    [Fact]
    public async Task Confirm_BlockedWhenSupplierDeactivatedAfterDraft()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddOrderAsync(supplier, product);
        await PurchasingService.SetSupplierActiveAsync(_db, supplier.Id, false);

        var result = await PurchasingService.ConfirmAsync(_db, order.Id,
            new PurchaseOrderActionRequest(), actor: Manager);
        Assert.Equal(PurchasingStatus.Conflict, result.Status);
        Assert.Contains("غیرفعال", result.Error);
        _db.ChangeTracker.Clear();
        Assert.Equal(PurchaseOrderStatuses.Draft,
            (await PurchasingService.LoadOrderAsync(_db, order.Id))!.Status);
    }

    [Fact]
    public async Task Transitions_UpdateCancelCompleteRules()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddOrderAsync(supplier, product);

        // تکمیل پیش‌نویس و سفارش تأییدشده‌ی نرسیده ممکن نیست.
        var completeDraft = await PurchasingService.CompleteAsync(_db, order.Id,
            new PurchaseOrderActionRequest(), actor: Manager);
        Assert.Equal(PurchasingStatus.Conflict, completeDraft.Status);

        await PurchasingService.ConfirmAsync(_db, order.Id,
            new PurchaseOrderActionRequest(), actor: Manager);

        // ویرایش بعد از تأیید ممکن نیست.
        var update = await PurchasingService.UpdateDraftAsync(_db, order.Id,
            new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 1, null, 1000) }),
            Settings);
        Assert.Equal(PurchasingStatus.Conflict, update.Status);

        // لغو سفارش تأییدشده دلیل می‌خواهد.
        var cancelNoReason = await PurchasingService.CancelAsync(_db, order.Id,
            new PurchaseOrderActionRequest(), actor: Manager);
        Assert.Equal(PurchasingStatus.BadRequest, cancelNoReason.Status);
        var cancelled = await PurchasingService.CancelAsync(_db, order.Id,
            new PurchaseOrderActionRequest("تأمین‌کننده موجودی ندارد", "cancel-1"),
            actor: Manager);
        Assert.Equal(PurchasingStatus.Ok, cancelled.Status);
        Assert.Equal(PurchaseOrderStatuses.Cancelled, cancelled.Order!.Status);
        Assert.Equal("تأمین‌کننده موجودی ندارد", cancelled.Order.CancelReason);

        // لغوشده پایانی است؛ تکرار با همان کلید پاسخ قبلی است.
        var replay = await PurchasingService.CancelAsync(_db, order.Id,
            new PurchaseOrderActionRequest("تأمین‌کننده موجودی ندارد", "cancel-1"),
            actor: Manager);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        var confirmCancelled = await PurchasingService.ConfirmAsync(_db, order.Id,
            new PurchaseOrderActionRequest(), actor: Manager);
        Assert.Equal(PurchasingStatus.Conflict, confirmCancelled.Status);
    }

    [Fact]
    public async Task Complete_CloseRemainderAfterPartialReceipt()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddOrderAsync(supplier, product);
        await PurchasingService.ConfirmAsync(_db, order.Id,
            new PurchaseOrderActionRequest(), actor: Manager);

        // شبیه‌سازی رسید جزئی فاز B: ۴ از ۱۰ واحد پایه رسیده است.
        var tracked = await PurchasingService.LoadOrderAsync(_db, order.Id);
        tracked!.Status = PurchaseOrderStatuses.PartiallyReceived;
        tracked.Lines[0].ReceivedQuantity = 4;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        // پس از شروع رسید، لغو کامل ممکن نیست.
        var cancel = await PurchasingService.CancelAsync(_db, order.Id,
            new PurchaseOrderActionRequest("دلیل"), actor: Manager);
        Assert.Equal(PurchasingStatus.Conflict, cancel.Status);
        Assert.Contains("رسید", cancel.Error);

        // بستن باقی‌مانده دلیل می‌خواهد و مقدار نرسیده را ثبت می‌کند.
        var noReason = await PurchasingService.CompleteAsync(_db, order.Id,
            new PurchaseOrderActionRequest(), actor: Manager);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);
        var completed = await PurchasingService.CompleteAsync(_db, order.Id,
            new PurchaseOrderActionRequest("باقی‌مانده تولید نمی‌شود", "complete-1"),
            actor: Manager);
        Assert.Equal(PurchasingStatus.Ok, completed.Status);
        Assert.Equal(PurchaseOrderStatuses.Completed, completed.Order!.Status);
        Assert.Equal(6, completed.Order.Lines[0].RemainingCancelledQuantity);
        Assert.Equal(4, completed.Order.Lines[0].ReceivedQuantity);

        var replay = await PurchasingService.CompleteAsync(_db, order.Id,
            new PurchaseOrderActionRequest("باقی‌مانده تولید نمی‌شود", "complete-1"),
            actor: Manager);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
    }

    [Fact]
    public async Task UpdateDraft_RecomputesTotals()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddOrderAsync(supplier, product);
        Assert.Equal(110000, order.GrandTotal);

        var updated = await PurchasingService.UpdateDraftAsync(_db, order.Id,
            new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 20, null, 10000) }),
            Settings);
        Assert.Equal(PurchasingStatus.Ok, updated.Status);
        Assert.Equal(220000, updated.Order!.GrandTotal);
        Assert.Single(updated.Order.Lines);
        Assert.Equal(20, updated.Order.Lines[0].BaseQuantity);
    }

    [Fact]
    public async Task PermissionCatalog_AndPurchasingRoleMatrix()
    {
        // کاتالوگ در فاز A خرید به ۶۶، در فاز B به ۷۵ و در فاز C
        // (پرداخت و برگشت) به ۸۱ دسترسی رسیده و کدهای خرید در انتهای آن‌اند.
        Assert.Equal(118, AuthSeed.PermissionCodes.Count);
        Assert.Equal(118, await _db.Permissions.CountAsync());
        Assert.Equal(14, await _db.Roles.CountAsync());
        foreach (var code in new[]
                 {
                     "suppliers.view", "suppliers.create", "suppliers.update",
                     "suppliers.activate", "suppliers.delete",
                     "purchase-orders.view", "purchase-orders.create",
                     "purchase-orders.update", "purchase-orders.confirm",
                     "purchase-orders.cancel", "purchase-orders.complete"
                 })
            Assert.Contains(code, AuthSeed.PermissionCodes);

        async Task<List<string>> RoleCodesAsync(string roleCode)
        {
            var role = await _db.Roles.SingleAsync(r => r.Code == roleCode);
            return await _db.RolePermissions
                .Where(rp => rp.RoleId == role.Id)
                .Join(_db.Permissions, rp => rp.PermissionId, p => p.Id,
                    (_, p) => p.Code)
                .ToListAsync();
        }

        var manager = await RoleCodesAsync("purchasing-manager");
        Assert.Contains("purchase-orders.confirm", manager);
        Assert.Contains("purchase-orders.cancel", manager);
        Assert.Contains("suppliers.delete", manager);

        // کارشناس خرید پیش‌نویس می‌سازد ولی تعهد را تأیید/لغو نمی‌کند.
        var specialist = await RoleCodesAsync("purchasing-specialist");
        Assert.Contains("purchase-orders.create", specialist);
        Assert.Contains("suppliers.create", specialist);
        Assert.DoesNotContain("purchase-orders.confirm", specialist);
        Assert.DoesNotContain("purchase-orders.cancel", specialist);
        Assert.DoesNotContain("suppliers.delete", specialist);
        Assert.DoesNotContain("suppliers.activate", specialist);

        // نقش‌های فروش به خرید دسترسی ندارند؛ انبار و مالی فقط مشاهده دارند.
        var salesRep = await RoleCodesAsync("sales-rep");
        Assert.DoesNotContain("suppliers.view", salesRep);
        Assert.DoesNotContain("purchase-orders.view", salesRep);
        var warehouseManager = await RoleCodesAsync("warehouse-manager");
        Assert.Contains("purchase-orders.view", warehouseManager);
        Assert.DoesNotContain("purchase-orders.confirm", warehouseManager);
        var finance = await RoleCodesAsync("finance-manager");
        Assert.Contains("suppliers.view", finance);
        Assert.DoesNotContain("suppliers.create", finance);
    }
}
