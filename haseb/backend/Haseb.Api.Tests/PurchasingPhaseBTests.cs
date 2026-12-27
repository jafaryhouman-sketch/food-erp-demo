using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز B خرید: رسید جزئی/کامل و وضعیت سفارش، بچ/انقضا و قرنطینه‌ی
// کالای منقضی، تفکیک ردشده، بیش‌دریافت با دسترسی و دلیل، رسید بدون سفارش،
// ضدتکرار رسید، فاکتور خرید و شماره‌ی تکراری، تطبیق سه‌جانبه و تلرانس،
// مانده‌ی تأمین‌کننده و سند برگشتی. بررسی ۴۰۱/۴۰۳ واقعی endpointها در
// بررسی زمان اجرا با PostgreSQL انجام می‌شود؛ اینجا دروازه‌ی دسترسی
// استثناها در خود سرویس و ماتریس نقش‌ها ثابت می‌شود.
public class PurchasingPhaseBTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly PurchasingSettings Settings = new(10m, 30, 2m);
    private static readonly DateOnly FutureExpiry =
        DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(6);
    private static readonly DateOnly PastExpiry =
        DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);

    private static readonly ActorContext Storekeeper = new(
        11, "storekeeper", "انباردار", new[] { "storekeeper" },
        new[] { "purchase-receipts.view", "purchase-receipts.create" });
    private static readonly ActorContext PurchasingManager = new(
        7, "purchasing.manager", "مدیر خرید",
        new[] { "purchasing-manager" },
        new[]
        {
            "purchase-receipts.create", "purchase-orders.over-receive",
            "purchase-receipts.without-order", "purchase-invoices.create",
            "purchase-invoices.reverse", "purchase-invoices.match.approve"
        });
    private static readonly ActorContext Finance = new(
        9, "finance.manager", "مدیر مالی", new[] { "finance-manager" },
        new[]
        {
            "purchase-invoices.create", "purchase-invoices.reverse",
            "purchase-invoices.match.approve", "suppliers.balance.view"
        });

    public PurchasingPhaseBTests()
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

    private int _sequence;

    private async Task<Product> AddProductAsync(
        string? code = null, bool trackBatch = true, bool trackExpiry = true)
    {
        var product = new Product
        {
            Code = code ?? $"P-{++_sequence}", Name = "روغن مایع",
            Category = "مواد غذایی",
            Unit = "عدد", Price = 15000, IsActive = true,
            TrackBatch = trackBatch, TrackExpiry = trackExpiry
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task<Supplier> AddSupplierAsync(
        string? code = null, int termsDays = 45)
    {
        var result = await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest(code ?? $"S-{++_sequence}", "پخش نمونه",
                PaymentTermsDays: termsDays),
            Settings.DefaultPaymentTermsDays);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        return result.Supplier!;
    }

    private async Task<PurchaseOrder> AddConfirmedOrderAsync(
        Supplier supplier, Product product, decimal quantity = 10,
        decimal unitCost = 10000, string? unit = null)
    {
        var created = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(supplier.Id, null,
                new[]
                {
                    new PurchaseOrderLineRequest(
                        product.Id, quantity, unit, unitCost)
                }),
            Settings, actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Created, created.Status);
        var confirmed = await PurchasingService.ConfirmAsync(
            _db, created.Order!.Id, new PurchaseOrderActionRequest(),
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Ok, confirmed.Status);
        return confirmed.Order!;
    }

    private PurchaseReceiptLineRequest ReceiptLine(
        PurchaseOrder order, decimal quantity, string batchCode = "B-1",
        DateOnly? expiry = null, decimal? unitCost = null) => new(
        PurchaseOrderLineId: order.Lines[0].Id,
        Quantity: quantity,
        BatchCode: batchCode,
        ExpiryDate: expiry ?? FutureExpiry,
        UnitCost: unitCost);

    private async Task<decimal> MainStockAsync(int productId)
    {
        var main = await _db.Warehouses.SingleAsync(w => w.Code == "MAIN");
        return await _db.InventoryBalances
            .Where(b => b.WarehouseId == main.Id && b.ProductId == productId)
            .SumAsync(b => (decimal?)b.Quantity) ?? 0;
    }

    private async Task<decimal> QuarantineStockAsync(int productId)
    {
        var quarantine = await _db.Warehouses
            .SingleAsync(w => w.Code == "QUARANTINE");
        return await _db.InventoryBalances
            .Where(b => b.WarehouseId == quarantine.Id
                && b.ProductId == productId)
            .SumAsync(b => (decimal?)b.Quantity) ?? 0;
    }

    [Fact]
    public async Task PartialReceipt_UpdatesStockBatchAndOrderStatus()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product);
        Assert.Equal(0, await MainStockAsync(product.Id));

        var first = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[] { ReceiptLine(order, 4) },
                IdempotencyKey: "gr-1"),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, first.Status);
        Assert.Equal("GR-000001", first.Receipt!.ReceiptNumber);
        Assert.Equal(PurchaseOrderStatuses.PartiallyReceived,
            first.Order!.Status);
        Assert.Equal(4, first.Order.Lines[0].ReceivedQuantity);
        Assert.Equal(4, await MainStockAsync(product.Id));

        // بچ با تأمین‌کننده‌ی سفارش و بهای سفارش ساخته شده و گردش دفتر به
        // سند رسید ارجاع می‌دهد.
        var batch = await _db.StockBatches.SingleAsync();
        Assert.Equal(supplier.Id, batch.SupplierId);
        Assert.Equal(10000, batch.UnitCost);
        Assert.Equal(FutureExpiry, batch.ExpiryDate);
        var movement = await _db.StockMovements.SingleAsync();
        Assert.Equal(MovementTypes.PurchaseReceipt, movement.MovementType);
        Assert.Equal("PurchaseReceipt", movement.ReferenceType);
        Assert.Equal(first.Receipt.Id, movement.ReferenceId);
        Assert.Equal(Storekeeper.UserId, movement.CreatedByUserId);

        var second = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[] { ReceiptLine(order, 6, "B-2") },
                IdempotencyKey: "gr-2"),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, second.Status);
        Assert.Equal(PurchaseOrderStatuses.Received, second.Order!.Status);
        Assert.Equal(10, second.Order.Lines[0].ReceivedQuantity);
        Assert.Equal(10, await MainStockAsync(product.Id));
        Assert.Equal(2, await _db.StockBatches.CountAsync());
    }

    [Fact]
    public async Task Receipt_UnitConversionAndCostVariance()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        _db.ProductUnitConversions.Add(new ProductUnitConversion
        {
            ProductId = product.Id, UnitName = "کارتن", FactorToBase = 12,
            IsDefaultForPurchase = true
        });
        await _db.SaveChangesAsync();
        // ۲ کارتن × ۱۲۰٬۰۰۰ = بهای واحد پایه ۱۰٬۰۰۰؛ رسید ۱ کارتن با بهای
        // واقعی ۱۳۲٬۰۰۰ یعنی واحد پایه ۱۱٬۰۰۰ و مغایرت ۱۲×۱٬۰۰۰.
        var order = await AddConfirmedOrderAsync(
            supplier, product, quantity: 2, unitCost: 120000, unit: "کارتن");
        Assert.Equal(24, order.Lines[0].BaseQuantity);

        var result = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id,
                        Quantity: 1, Unit: "کارتن", BatchCode: "B-1",
                        ExpiryDate: FutureExpiry, UnitCost: 132000)
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        var line = result.Receipt!.Lines[0];
        Assert.Equal(12, line.BaseQuantity);
        Assert.Equal(11000, line.BaseUnitCost);
        Assert.Equal(10000, line.OrderedBaseUnitCost);
        Assert.Equal(12000, line.CostVarianceAmount);
        Assert.Equal(12, await MainStockAsync(product.Id));
        Assert.Equal(PurchaseOrderStatuses.PartiallyReceived,
            result.Order!.Status);
    }

    [Fact]
    public async Task Receipt_BatchAndExpiryValidation()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product);

        var noBatch = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id, Quantity: 1,
                        ExpiryDate: FutureExpiry)
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.BadRequest, noBatch.Status);
        Assert.Contains("کد بچ", noBatch.Error);

        var noExpiry = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id, Quantity: 1,
                        BatchCode: "B-1")
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.BadRequest, noExpiry.Status);
        Assert.Contains("تاریخ انقضا", noExpiry.Error);
        Assert.Equal(0, await MainStockAsync(product.Id));
        Assert.Equal(0, await _db.PurchaseReceipts.CountAsync());

        // کالای بدون بچ، کد بچ و انقضا نمی‌گیرد.
        var plain = await AddProductAsync("P-PLAIN", trackBatch: false,
            trackExpiry: false);
        var plainOrder = await AddConfirmedOrderAsync(supplier, plain);
        var withBatch = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(plainOrder.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: plainOrder.Lines[0].Id,
                        Quantity: 3, BatchCode: "X")
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.BadRequest, withBatch.Status);

        var ok = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(plainOrder.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: plainOrder.Lines[0].Id,
                        Quantity: 3)
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, ok.Status);
        Assert.Equal(3, await MainStockAsync(plain.Id));
    }

    [Fact]
    public async Task ExpiredGoods_MainRejected_QuarantineWithReasonOnly()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product);
        var quarantine = await _db.Warehouses
            .SingleAsync(w => w.Code == "QUARANTINE");

        var toMain = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[] { ReceiptLine(order, 2, expiry: PastExpiry) }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.BadRequest, toMain.Status);
        Assert.Contains("منقضی", toMain.Error);
        Assert.Equal(0, await MainStockAsync(product.Id));

        var noReason = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id, Quantity: 2,
                        BatchCode: "B-OLD", ExpiryDate: PastExpiry,
                        WarehouseId: quarantine.Id)
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);
        Assert.Contains("دلیل", noReason.Error);

        var toQuarantine = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id, Quantity: 2,
                        BatchCode: "B-OLD", ExpiryDate: PastExpiry,
                        WarehouseId: quarantine.Id,
                        RejectionReason: "منقضی رسیده؛ در انتظار تعیین‌تکلیف")
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, toQuarantine.Status);
        Assert.Equal(0, await MainStockAsync(product.Id));
        Assert.Equal(2, await QuarantineStockAsync(product.Id));
        Assert.Equal(2, toQuarantine.Order!.Lines[0].ReceivedQuantity);
    }

    [Fact]
    public async Task RejectedQuantity_ExplicitSplitNeverIntoMainStock()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product);

        // رد بدون سرنوشت صریح رد می‌شود.
        var ambiguous = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id, Quantity: 8,
                        BatchCode: "B-1", ExpiryDate: FutureExpiry,
                        RejectedQuantity: 2)
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.BadRequest, ambiguous.Status);

        // ۸ پذیرفته + ۲ ردشده به قرنطینه با دلیل: موجودی اصلی ۸، قرنطینه
        // ۲ و مقدار دریافتی سفارش فقط ۸ (ردشده سفارش را پر نمی‌کند).
        var result = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id, Quantity: 8,
                        BatchCode: "B-1", ExpiryDate: FutureExpiry,
                        RejectedQuantity: 2,
                        RejectedDisposition: RejectedDispositions.Quarantine,
                        RejectionReason: "دو عدد آسیب‌دیده")
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        Assert.Equal(8, await MainStockAsync(product.Id));
        Assert.Equal(2, await QuarantineStockAsync(product.Id));
        Assert.Equal(8, result.Order!.Lines[0].ReceivedQuantity);
        Assert.Equal(PurchaseOrderStatuses.PartiallyReceived,
            result.Order.Status);
        Assert.NotNull(result.Receipt!.Lines[0].RejectedStockMovementId);

        // ردشده‌ی تحویل‌نگرفته هیچ موجودی نمی‌سازد و سفارش را کامل می‌کند.
        var rest = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id, Quantity: 2,
                        BatchCode: "B-2", ExpiryDate: FutureExpiry,
                        RejectedQuantity: 1,
                        RejectedDisposition: RejectedDispositions.NotReceived,
                        RejectionReason: "یک عدد اضافی برگشت خورد")
                }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, rest.Status);
        Assert.Equal(10, await MainStockAsync(product.Id));
        Assert.Equal(2, await QuarantineStockAsync(product.Id));
        Assert.Equal(PurchaseOrderStatuses.Received, rest.Order!.Status);
    }

    [Fact]
    public async Task OverReceipt_PermissionAndReasonGate()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product);

        // انباردار دسترسی بیش‌دریافت ندارد: ۴۰۳ و هیچ موجودی ساخته نمی‌شود.
        var forbidden = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[] { ReceiptLine(order, 12) },
                OverReceiptReason: "اضافی فرستاده"),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Forbidden, forbidden.Status);
        Assert.Equal(0, await MainStockAsync(product.Id));

        // مدیر خرید بدون دلیل هم نمی‌تواند.
        var noReason = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[] { ReceiptLine(order, 12) }),
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);
        Assert.Contains("دلیل", noReason.Error);

        var ok = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[] { ReceiptLine(order, 12) },
                OverReceiptReason: "دو عدد اضافی با توافق تأمین‌کننده پذیرفته شد"),
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Created, ok.Status);
        Assert.True(ok.Receipt!.IsOverReceipt);
        Assert.Equal(12, await MainStockAsync(product.Id));
        Assert.Equal(PurchaseOrderStatuses.Received, ok.Order!.Status);
        Assert.True(await _db.AuditLogs.AnyAsync(a =>
            a.Action == "purchase-orders.over-receive"
            && a.ActorUserId == PurchasingManager.UserId));
    }

    [Fact]
    public async Task Receipt_IdempotentRepeatNoDoubleStock()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product);
        var request = new PurchaseReceiptRequest(order.Id,
            Lines: new[] { ReceiptLine(order, 4) },
            IdempotencyKey: "gr-repeat");

        var first = await PurchaseReceiptService.CreateAsync(
            _db, request, actor: Storekeeper);
        var second = await PurchaseReceiptService.CreateAsync(
            _db, request, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, first.Status);
        Assert.Equal(PurchasingStatus.Replayed, second.Status);
        Assert.Equal(first.Receipt!.Id, second.Receipt!.Id);
        Assert.Equal(4, await MainStockAsync(product.Id));
        Assert.Equal(1, await _db.PurchaseReceipts.CountAsync());
        Assert.Equal(1, await _db.StockMovements.CountAsync());
        Assert.Equal(4, second.Order!.Lines[0].ReceivedQuantity);
    }

    [Fact]
    public async Task ReceiptWithoutOrder_RequiresPermissionAndReason()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();

        var forbidden = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(SupplierId: supplier.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        ProductId: product.Id, Quantity: 5,
                        BatchCode: "B-1", ExpiryDate: FutureExpiry,
                        UnitCost: 9000)
                },
                WithoutOrderReason: "خرید فوری"),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Forbidden, forbidden.Status);

        var noReason = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(SupplierId: supplier.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        ProductId: product.Id, Quantity: 5,
                        BatchCode: "B-1", ExpiryDate: FutureExpiry,
                        UnitCost: 9000)
                }),
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);

        var ok = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(SupplierId: supplier.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        ProductId: product.Id, Quantity: 5,
                        BatchCode: "B-1", ExpiryDate: FutureExpiry,
                        UnitCost: 9000)
                },
                WithoutOrderReason: "خرید فوری بدون سفارش با تأیید مدیر خرید"),
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Created, ok.Status);
        Assert.Null(ok.Receipt!.PurchaseOrderId);
        Assert.Equal(5, await MainStockAsync(product.Id));
        Assert.True(await _db.AuditLogs.AnyAsync(a =>
            a.Action == "purchase-receipts.without-order"));
    }

    [Fact]
    public async Task Receipt_DraftOrCancelledOrderRejected()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var draft = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(supplier.Id, null,
                new[] { new PurchaseOrderLineRequest(product.Id, 10, null, 10000) }),
            Settings, actor: PurchasingManager);
        var result = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(draft.Order!.Id,
                Lines: new[] { ReceiptLine(draft.Order, 1) }),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Conflict, result.Status);
        Assert.Equal(0, await MainStockAsync(product.Id));
    }

    private async Task<(PurchaseOrder Order, PurchaseReceipt Receipt)>
        ReceivedOrderAsync(decimal orderQuantity = 10,
            decimal receivedQuantity = 10)
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(
            supplier, product, orderQuantity);
        var receipt = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[] { ReceiptLine(order, receivedQuantity) },
                IdempotencyKey: $"gr-invoice-{++_sequence}"),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, receipt.Status);
        return (receipt.Order!, receipt.Receipt!);
    }

    [Fact]
    public async Task Invoice_TotalsDueDateMatchAndPayable()
    {
        var (order, receipt) = await ReceivedOrderAsync();
        var receiptLineId = receipt.Lines[0].Id;

        // ۱۰ عدد × ۱۰٬۰۰۰ با مالیات ۱۰٪ = ۱۱۰٬۰۰۰؛ سررسید = صدور + ۴۵ روز
        // مهلت عکس‌برداری‌شده‌ی سفارش.
        var issueDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var result = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-100", IssueDate: issueDate,
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receiptLineId, 10)
                },
                IdempotencyKey: "pi-1"),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        var invoice = result.Invoice!;
        Assert.Equal("PI-000001", invoice.InvoiceNumber);
        Assert.Equal(100000, invoice.Subtotal);
        Assert.Equal(10000, invoice.TaxTotal);
        Assert.Equal(110000, invoice.GrandTotal);
        Assert.Equal(45, invoice.PaymentTermsDays);
        Assert.Equal(issueDate.AddDays(45), invoice.DueDate);
        Assert.Equal(PurchaseInvoiceMatchStatuses.Matched, invoice.MatchStatus);
        Assert.False(invoice.Lines[0].HasVariance);

        var payable = await PurchaseInvoiceService.ComputePayableAsync(
            _db, order.SupplierId);
        Assert.NotNull(payable);
        Assert.Equal(110000, payable!.PayableBalance);
        Assert.Equal(1, payable.OpenInvoiceCount);
        Assert.Equal(0, payable.OverdueInvoiceCount);
        Assert.True(await _db.AuditLogs.AnyAsync(a =>
            a.Action == "purchase-invoices.finalize"
            && a.ActorUserId == Finance.UserId));

        // تکرار با همان کلید همان فاکتور را برمی‌گرداند و مانده دوبرابر نمی‌شود.
        var replay = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-100", IssueDate: issueDate,
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receiptLineId, 10)
                },
                IdempotencyKey: "pi-1"),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        Assert.Equal(invoice.Id, replay.Invoice!.Id);
        Assert.Equal(1, await _db.PurchaseInvoices.CountAsync());
    }

    [Fact]
    public async Task Invoice_DuplicateSupplierNumberRejected()
    {
        var (_, receipt) = await ReceivedOrderAsync();
        var receiptLineId = receipt.Lines[0].Id;
        var first = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-200",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receiptLineId, 5)
                }),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Created, first.Status);
        Assert.Equal(PurchaseInvoiceMatchStatuses.Partial,
            first.Invoice!.MatchStatus);

        var duplicate = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-200",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receiptLineId, 5)
                }),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Conflict, duplicate.Status);
        Assert.Contains("تکراری", duplicate.Error);
        Assert.Equal(1, await _db.PurchaseInvoices.CountAsync());
    }

    [Fact]
    public async Task Invoice_PriceVarianceBeyondToleranceFlagged()
    {
        var (order, receipt) = await ReceivedOrderAsync();
        // بهای فاکتور ۱۰٬۵۰۰ در برابر سفارش ۱۰٬۰۰۰ یعنی ۵٪ مغایرت و
        // تلرانس ۲٪ است: فاکتور ثبت ولی «دارای مغایرت» می‌شود.
        var result = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-300",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(
                        receipt.Lines[0].Id, 10, UnitCost: 10500)
                }),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        Assert.Equal(PurchaseInvoiceMatchStatuses.Variance,
            result.Invoice!.MatchStatus);
        Assert.True(result.Invoice.Lines[0].HasVariance);
        Assert.Equal(5m, result.Invoice.Lines[0].UnitCostVariancePercent);
        Assert.Equal(115500, result.Invoice.GrandTotal);

        var match = await PurchaseInvoiceService.ComputeOrderMatchAsync(
            _db, order.Id, Settings.InvoicePriceTolerancePercent);
        Assert.NotNull(match);
        Assert.Equal(PurchaseInvoiceMatchStatuses.Variance, match!.MatchStatus);
        Assert.True(match.Lines[0].HasPriceVariance);
        Assert.False(match.Lines[0].HasQuantityVariance);
        Assert.Equal(10, match.Lines[0].OrderedBaseQuantity);
        Assert.Equal(10, match.Lines[0].ReceivedBaseQuantity);
        Assert.Equal(10, match.Lines[0].InvoicedBaseQuantity);

        // مغایرت در تلرانس (۱٪) تطبیق‌شده می‌ماند.
        var (_, receipt2) = await ReceivedOrderAsync();
        var within = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-301",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(
                        receipt2.Lines[0].Id, 10, UnitCost: 10100)
                }),
            Settings, actor: Finance);
        Assert.Equal(PurchaseInvoiceMatchStatuses.Matched,
            within.Invoice!.MatchStatus);
    }

    [Fact]
    public async Task Invoice_QuantityBeyondReceivedNeedsException()
    {
        var (_, receipt) = await ReceivedOrderAsync(
            orderQuantity: 10, receivedQuantity: 6);
        var receiptLineId = receipt.Lines[0].Id;

        var specialist = new ActorContext(
            12, "purchasing.specialist", "کارشناس خرید",
            new[] { "purchasing-specialist" },
            new[] { "purchase-invoices.create" });
        var forbidden = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-400",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receiptLineId, 8)
                },
                MatchExceptionReason: "فاکتور جلوتر از رسید"),
            Settings, actor: specialist);
        Assert.Equal(PurchasingStatus.Forbidden, forbidden.Status);
        Assert.Equal(0, await _db.PurchaseInvoices.CountAsync());

        var noReason = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-400",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receiptLineId, 8)
                }),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);

        var ok = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-400",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receiptLineId, 8)
                },
                MatchExceptionReason: "دو عدد در راه است و فاکتور جلوتر صادر شده"),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Created, ok.Status);
        Assert.Equal(PurchaseInvoiceMatchStatuses.Variance,
            ok.Invoice!.MatchStatus);
        Assert.Equal(2, ok.Invoice.Lines[0].QuantityVariance);
        Assert.True(await _db.AuditLogs.AnyAsync(a =>
            a.Action == "purchase-invoices.match.approve"));
    }

    [Fact]
    public async Task Invoice_ReversalByCreditNoteZeroesPayable()
    {
        var (order, receipt) = await ReceivedOrderAsync();
        var created = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-500",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receipt.Lines[0].Id, 10)
                }),
            Settings, actor: Finance);
        var invoice = created.Invoice!;
        Assert.Equal(110000, (await PurchaseInvoiceService
            .ComputePayableAsync(_db, order.SupplierId))!.PayableBalance);

        var noReason = await PurchaseInvoiceService.ReverseAsync(
            _db, invoice.Id, null, "rev-1", actor: Finance);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);

        var reversed = await PurchaseInvoiceService.ReverseAsync(
            _db, invoice.Id, "شماره‌ی فاکتور اشتباه ثبت شده بود", "rev-1",
            actor: Finance);
        Assert.Equal(PurchasingStatus.Created, reversed.Status);
        Assert.Equal(PurchaseInvoiceDocumentTypes.CreditNote,
            reversed.Invoice!.DocumentType);
        Assert.Equal(invoice.Id, reversed.Invoice.ReversalOfInvoiceId);
        Assert.Equal(110000, reversed.Invoice.GrandTotal);

        var original = await PurchaseInvoiceService.LoadInvoiceAsync(
            _db, invoice.Id);
        Assert.Equal(PurchaseInvoiceStatuses.Reversed, original!.Status);
        var payable = await PurchaseInvoiceService.ComputePayableAsync(
            _db, order.SupplierId);
        Assert.Equal(0, payable!.PayableBalance);
        Assert.Equal(110000, payable.TotalInvoiced);
        Assert.Equal(110000, payable.TotalCreditNotes);
        Assert.Equal(0, payable.OpenInvoiceCount);

        // تکرار برگشت با همان کلید همان سند برگشتی را برمی‌گرداند؛ با کلید
        // دیگر تعارض است و سند دوم ساخته نمی‌شود.
        var replay = await PurchaseInvoiceService.ReverseAsync(
            _db, invoice.Id, "دلیل دیگر", "rev-1", actor: Finance);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        Assert.Equal(reversed.Invoice.Id, replay.Invoice!.Id);
        var again = await PurchaseInvoiceService.ReverseAsync(
            _db, invoice.Id, "برگشت دوباره", "rev-2", actor: Finance);
        Assert.Equal(PurchasingStatus.Conflict, again.Status);
        Assert.Equal(2, await _db.PurchaseInvoices.CountAsync());
        Assert.True(await _db.AuditLogs.AnyAsync(a =>
            a.Action == "purchase-invoices.reverse"
            && a.ActorUserId == Finance.UserId));

        // پس از برگشت، همان رسید با شماره‌ی تازه دوباره قابل فاکتور است.
        var reissued = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber: "INV-501",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(receipt.Lines[0].Id, 10)
                }),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Created, reissued.Status);
        Assert.Equal(110000, (await PurchaseInvoiceService
            .ComputePayableAsync(_db, order.SupplierId))!.PayableBalance);
    }

    [Fact]
    public async Task PermissionCatalog_PhaseBCodesAndRoleMatrix()
    {
        // فاز C شش دسترسی پرداخت/برگشت به انتهای کاتالوگ افزوده است.
        Assert.Equal(118, AuthSeed.PermissionCodes.Count);
        foreach (var code in new[]
                 {
                     "purchase-receipts.view", "purchase-receipts.create",
                     "purchase-orders.over-receive",
                     "purchase-receipts.without-order",
                     "purchase-invoices.view", "purchase-invoices.create",
                     "purchase-invoices.reverse",
                     "purchase-invoices.match.approve",
                     "suppliers.balance.view"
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

        var storekeeper = await RoleCodesAsync("storekeeper");
        Assert.Contains("purchase-receipts.create", storekeeper);
        Assert.DoesNotContain("purchase-orders.over-receive", storekeeper);
        Assert.DoesNotContain("purchase-receipts.without-order", storekeeper);
        Assert.DoesNotContain("purchase-invoices.create", storekeeper);

        var manager = await RoleCodesAsync("purchasing-manager");
        Assert.Contains("purchase-orders.over-receive", manager);
        Assert.Contains("purchase-receipts.without-order", manager);
        Assert.Contains("purchase-invoices.reverse", manager);

        var specialist = await RoleCodesAsync("purchasing-specialist");
        Assert.Contains("purchase-invoices.create", specialist);
        Assert.DoesNotContain("purchase-invoices.reverse", specialist);
        Assert.DoesNotContain("purchase-invoices.match.approve", specialist);
        Assert.DoesNotContain("purchase-receipts.create", specialist);

        var finance = await RoleCodesAsync("finance-manager");
        Assert.Contains("purchase-invoices.create", finance);
        Assert.Contains("purchase-invoices.match.approve", finance);
        Assert.Contains("suppliers.balance.view", finance);
        Assert.DoesNotContain("purchase-receipts.create", finance);
    }
}
