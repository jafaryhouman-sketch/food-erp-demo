using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز C خرید: پرداخت چندفاکتوری و جزئی، پیش‌پرداخت و اعمال آن
// روی فاکتور بعدی، تأیید پرداخت فاکتور دارای مغایرت، برگشت پرداخت،
// برگشت کالا از انبار اصلی و قرنطینه با سقف دریافتی/موجودی، زمان اثر
// بستانکاری، آشتی صورت‌حساب، پیشنهاد سفارش مجدد و ضدتکرار. بررسی
// ۴۰۱/۴۰۳ واقعی endpointها در بررسی زمان اجرا با PostgreSQL انجام
// می‌شود؛ اینجا دروازه‌ی دسترسی در خود سرویس و ماتریس نقش‌ها ثابت
// می‌شود.
public class PurchasingPhaseCTests : IDisposable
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
        new[]
        {
            "purchase-receipts.view", "purchase-receipts.create",
            "purchase-returns.view", "purchase-returns.create"
        });
    private static readonly ActorContext PurchasingManager = new(
        7, "purchasing.manager", "مدیر خرید",
        new[] { "purchasing-manager" },
        new[]
        {
            "purchase-receipts.create", "purchase-orders.over-receive",
            "purchase-receipts.without-order", "purchase-invoices.create",
            "purchase-invoices.reverse", "purchase-invoices.match.approve",
            "purchase-returns.view", "purchase-returns.create",
            "purchase-returns.approve", "supplier-payments.view"
        });
    private static readonly ActorContext Finance = new(
        9, "finance.manager", "مدیر مالی", new[] { "finance-manager" },
        new[]
        {
            "purchase-invoices.create", "purchase-invoices.reverse",
            "purchase-invoices.match.approve", "suppliers.balance.view",
            "purchase-returns.view", "purchase-returns.approve",
            "supplier-payments.view", "supplier-payments.create",
            "supplier-payments.reverse"
        });
    // مالی بدون دسترسی تأیید مغایرت، برای اثبات دروازه‌ی ۴۰۳ سرویس.
    private static readonly ActorContext FinanceNoApprove = new(
        10, "finance.clerk", "کارشناس مالی", new[] { "finance-manager" },
        new[] { "supplier-payments.view", "supplier-payments.create" });

    public PurchasingPhaseCTests()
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

    private async Task<Product> AddProductAsync(string? code = null)
    {
        var product = new Product
        {
            Code = code ?? $"P-{++_sequence}", Name = "روغن مایع",
            Category = "مواد غذایی",
            Unit = "عدد", Price = 15000, IsActive = true,
            TrackBatch = true, TrackExpiry = true
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task<Supplier> AddSupplierAsync(string? code = null)
    {
        var result = await PurchasingService.CreateSupplierAsync(_db,
            new SupplierRequest(code ?? $"S-{++_sequence}", "پخش نمونه",
                PaymentTermsDays: 30),
            Settings.DefaultPaymentTermsDays);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        return result.Supplier!;
    }

    private async Task<PurchaseOrder> AddConfirmedOrderAsync(
        Supplier supplier, Product product, decimal quantity = 10,
        decimal unitCost = 10000)
    {
        var created = await PurchasingService.CreateDraftAsync(_db,
            new PurchaseOrderRequest(supplier.Id, null,
                new[]
                {
                    new PurchaseOrderLineRequest(
                        product.Id, quantity, null, unitCost)
                }),
            Settings, actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Created, created.Status);
        var confirmed = await PurchasingService.ConfirmAsync(
            _db, created.Order!.Id, new PurchaseOrderActionRequest(),
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Ok, confirmed.Status);
        return confirmed.Order!;
    }

    private async Task<PurchaseReceipt> ReceiveAsync(
        PurchaseOrder order, decimal quantity, string batchCode = "B-1",
        decimal rejectedQuantity = 0, string? rejectedDisposition = null,
        DateOnly? expiry = null, int? warehouseId = null)
    {
        var result = await PurchaseReceiptService.CreateAsync(_db,
            new PurchaseReceiptRequest(order.Id,
                Lines: new[]
                {
                    new PurchaseReceiptLineRequest(
                        PurchaseOrderLineId: order.Lines[0].Id,
                        Quantity: quantity,
                        BatchCode: batchCode,
                        ExpiryDate: expiry ?? FutureExpiry,
                        RejectedQuantity: rejectedQuantity,
                        RejectedDisposition: rejectedDisposition,
                        WarehouseId: warehouseId,
                        RejectionReason: rejectedQuantity > 0
                            ? "آسیب‌دیده" : null)
                },
                IdempotencyKey: $"gr-{++_sequence}"),
            actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        return result.Receipt!;
    }

    private async Task<PurchaseInvoice> InvoiceAsync(
        PurchaseReceipt receipt, decimal quantity,
        decimal? unitCost = null, string? supplierNumber = null)
    {
        var result = await PurchaseInvoiceService.CreateAsync(_db,
            new PurchaseInvoiceRequest(
                SupplierInvoiceNumber:
                    supplierNumber ?? $"INV-{++_sequence}",
                Lines: new[]
                {
                    new PurchaseInvoiceLineRequest(
                        receipt.Lines[0].Id, quantity,
                        UnitCost: unitCost)
                },
                IdempotencyKey: $"pi-{++_sequence}"),
            Settings, actor: Finance);
        Assert.Equal(PurchasingStatus.Created, result.Status);
        return result.Invoice!;
    }

    private async Task<decimal> StockAsync(string warehouseCode, int productId)
    {
        var warehouse = await _db.Warehouses
            .SingleAsync(w => w.Code == warehouseCode);
        return await _db.InventoryBalances
            .Where(b => b.WarehouseId == warehouse.Id
                && b.ProductId == productId)
            .SumAsync(b => (decimal?)b.Quantity) ?? 0;
    }

    private async Task<SupplierPayableSummary> PayableAsync(int supplierId) =>
        (await SupplierFinanceService.ComputePayableAsync(_db, supplierId))!;

    [Fact]
    public async Task MultiInvoiceAllocation_PartialAndFull()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 20);
        var receipt1 = await ReceiveAsync(order, 10, "B-1");
        var receipt2 = await ReceiveAsync(order, 10, "B-2");
        var invoice1 = await InvoiceAsync(receipt1, 10); // 110,000
        var invoice2 = await InvoiceAsync(receipt2, 10); // 110,000
        Assert.Equal(220000, (await PayableAsync(supplier.Id)).PayableBalance);

        // یک پرداخت، دو فاکتور: اولی کامل، دومی جزئی.
        var payment = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 150000,
                Method: PaymentMethods.Transfer, Reference: "TR-1",
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice1.Id, 110000),
                    new SupplierPaymentAllocationRequest(invoice2.Id, 40000)
                },
                IdempotencyKey: "pay-1"),
            actor: Finance);
        Assert.Equal(PurchasingStatus.Created, payment.Status);
        Assert.Equal("SPAY-000001", payment.Payment!.PaymentNumber);

        var summaries = await SupplierFinanceService.SummarizeInvoicesAsync(
            _db, new[] { invoice1, invoice2 });
        Assert.Equal(PurchaseInvoicePaymentStatuses.Paid,
            summaries[0].PaymentStatus);
        Assert.Equal(0, summaries[0].AmountRemaining);
        Assert.Equal(PurchaseInvoicePaymentStatuses.PartiallyPaid,
            summaries[1].PaymentStatus);
        Assert.Equal(70000, summaries[1].AmountRemaining);

        var payable = await PayableAsync(supplier.Id);
        Assert.Equal(70000, payable.PayableBalance);
        Assert.Equal(150000, payable.TotalPayments);
        Assert.Equal(0, payable.PrepaymentBalance);
        Assert.Equal(1, payable.OpenInvoiceCount);
        Assert.Equal(70000, payable.OpenInvoiceAmount);

        // تخصیص بیش از مانده و جمع تخصیص بیش از مبلغ پرداخت رد می‌شود.
        var overAllocate = await SupplierFinanceService.CreatePaymentAsync(
            _db, new SupplierPaymentRequest(supplier.Id, 100000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice2.Id, 70001)
                }), actor: Finance);
        Assert.Equal(PurchasingStatus.BadRequest, overAllocate.Status);
        var overSum = await SupplierFinanceService.CreatePaymentAsync(
            _db, new SupplierPaymentRequest(supplier.Id, 1000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice2.Id, 2000)
                }), actor: Finance);
        Assert.Equal(PurchasingStatus.BadRequest, overSum.Status);
    }

    [Fact]
    public async Task Overpayment_BecomesPrepayment_AppliedToFutureInvoice()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 20);
        var receipt1 = await ReceiveAsync(order, 10, "B-1");
        var invoice1 = await InvoiceAsync(receipt1, 10); // 110,000

        // پرداخت ۱۵۰٬۰۰۰ با تخصیص ۱۱۰٬۰۰۰: ۴۰٬۰۰۰ پیش‌پرداخت.
        var payment = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 150000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice1.Id, 110000)
                },
                IdempotencyKey: "pay-over"),
            actor: Finance);
        Assert.Equal(PurchasingStatus.Created, payment.Status);
        var payable = await PayableAsync(supplier.Id);
        Assert.Equal(-40000, payable.PayableBalance);
        Assert.Equal(40000, payable.PrepaymentBalance);
        Assert.Equal(0, payable.OpenInvoiceCount);

        // فاکتور بعدی پیش‌پرداخت را خودکار جذب می‌کند.
        var receipt2 = await ReceiveAsync(order, 10, "B-2");
        var invoice2 = await InvoiceAsync(receipt2, 10); // 110,000
        var summary = (await SupplierFinanceService.SummarizeInvoicesAsync(
            _db, new[] { invoice2 }))[0];
        Assert.Equal(40000, summary.AmountPaid);
        Assert.Equal(70000, summary.AmountRemaining);
        Assert.Equal(PurchaseInvoicePaymentStatuses.PartiallyPaid,
            summary.PaymentStatus);
        payable = await PayableAsync(supplier.Id);
        Assert.Equal(70000, payable.PayableBalance);
        Assert.Equal(0, payable.PrepaymentBalance);
    }

    [Fact]
    public async Task VarianceInvoice_PaymentAndCreditNeedApprovalAndReason()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 10);
        var receipt = await ReceiveAsync(order, 10);
        // بهای فاکتور ۲۰٪ بالاتر از سفارش و بیرون از تلرانس ۲٪.
        var invoice = await InvoiceAsync(receipt, 10, unitCost: 12000);
        Assert.Equal(PurchaseInvoiceMatchStatuses.Variance,
            invoice.MatchStatus);
        Assert.Equal(132000, invoice.GrandTotal);

        var noPermission = await SupplierFinanceService.CreatePaymentAsync(
            _db, new SupplierPaymentRequest(supplier.Id, 132000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice.Id, 132000)
                },
                VarianceApprovalReason: "قیمت جدید توافق شد"),
            actor: FinanceNoApprove);
        Assert.Equal(PurchasingStatus.Forbidden, noPermission.Status);

        var noReason = await SupplierFinanceService.CreatePaymentAsync(
            _db, new SupplierPaymentRequest(supplier.Id, 132000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice.Id, 132000)
                }),
            actor: Finance);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);

        var approved = await SupplierFinanceService.CreatePaymentAsync(
            _db, new SupplierPaymentRequest(supplier.Id, 132000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice.Id, 132000)
                },
                VarianceApprovalReason: "قیمت جدید توافق شد",
                IdempotencyKey: "pay-variance"),
            actor: Finance);
        Assert.Equal(PurchasingStatus.Created, approved.Status);
        Assert.Equal(0, (await PayableAsync(supplier.Id)).PayableBalance);
        Assert.True(await _db.AuditLogs.AnyAsync(
            a => a.Action == "supplier-payments.variance.approve"));
    }

    [Fact]
    public async Task PaymentReversal_RestoresBalances_AndIsIdempotent()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 10);
        var receipt = await ReceiveAsync(order, 10);
        var invoice = await InvoiceAsync(receipt, 10); // 110,000
        var payment = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 130000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice.Id, 110000)
                },
                IdempotencyKey: "pay-rev"),
            actor: Finance);
        Assert.Equal(PurchasingStatus.Created, payment.Status);
        Assert.Equal(-20000, (await PayableAsync(supplier.Id)).PayableBalance);

        // تکرار همان پرداخت سند دوم نمی‌سازد.
        var replay = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 130000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice.Id, 110000)
                },
                IdempotencyKey: "pay-rev"),
            actor: Finance);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        Assert.Equal(payment.Payment!.Id, replay.Payment!.Id);
        Assert.Equal(1, await _db.SupplierPayments.CountAsync());

        var reversed = await SupplierFinanceService.ReversePaymentAsync(
            _db, payment.Payment.Id, "حواله اشتباه بود", "pay-rev-undo",
            actor: Finance);
        Assert.Equal(PurchasingStatus.Ok, reversed.Status);
        var payable = await PayableAsync(supplier.Id);
        Assert.Equal(110000, payable.PayableBalance);
        Assert.Equal(0, payable.TotalPayments);
        Assert.Equal(0, payable.PrepaymentBalance);
        var summary = (await SupplierFinanceService.SummarizeInvoicesAsync(
            _db, new[] { invoice }))[0];
        Assert.Equal(PurchaseInvoicePaymentStatuses.Unpaid,
            summary.PaymentStatus);

        var replayReverse = await SupplierFinanceService.ReversePaymentAsync(
            _db, payment.Payment.Id, "حواله اشتباه بود", "pay-rev-undo",
            actor: Finance);
        Assert.Equal(PurchasingStatus.Replayed, replayReverse.Status);
        var doubleReverse = await SupplierFinanceService.ReversePaymentAsync(
            _db, payment.Payment.Id, "دوباره", "pay-rev-undo-2",
            actor: Finance);
        Assert.Equal(PurchasingStatus.Conflict, doubleReverse.Status);
    }

    [Fact]
    public async Task PayReversedInvoice_AndReversePaidInvoice_Conflict()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 20);
        var receipt1 = await ReceiveAsync(order, 10, "B-1");
        var receipt2 = await ReceiveAsync(order, 10, "B-2");
        var invoice1 = await InvoiceAsync(receipt1, 10);
        var invoice2 = await InvoiceAsync(receipt2, 10);

        var creditNote = await PurchaseInvoiceService.ReverseAsync(
            _db, invoice1.Id, "شماره اشتباه", "pi-rev-1", actor: Finance);
        Assert.Equal(PurchasingStatus.Created, creditNote.Status);
        var payReversed = await SupplierFinanceService.CreatePaymentAsync(
            _db, new SupplierPaymentRequest(supplier.Id, 110000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice1.Id, 110000)
                }), actor: Finance);
        Assert.Equal(PurchasingStatus.Conflict, payReversed.Status);

        var payment = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 50000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice2.Id, 50000)
                },
                IdempotencyKey: "pay-part"),
            actor: Finance);
        Assert.Equal(PurchasingStatus.Created, payment.Status);
        var reversePaid = await PurchaseInvoiceService.ReverseAsync(
            _db, invoice2.Id, "اشتباه", "pi-rev-2", actor: Finance);
        Assert.Equal(PurchasingStatus.Conflict, reversePaid.Status);
    }

    [Fact]
    public async Task ReturnFromMain_StockOutFirst_CreditOnlyAfterApproval()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 10);
        var receipt = await ReceiveAsync(order, 10);
        var invoice = await InvoiceAsync(receipt, 10); // 110,000
        Assert.Equal(10, await StockAsync("MAIN", product.Id));

        var created = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "خراب بود",
                new[]
                {
                    new PurchaseReturnLineRequest(receipt.Lines[0].Id, 3)
                },
                IdempotencyKey: "prt-1"),
            Settings, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, created.Status);
        Assert.Equal("PRT-000001", created.Return!.ReturnNumber);
        Assert.Equal(PurchaseReturnStatuses.PendingApproval,
            created.Return.Status);
        // بستانکاری ردیف: ۳×۱۰٬۰۰۰ + ۱۰٪ مالیات = ۳۳٬۰۰۰.
        Assert.Equal(33000, created.Return.TotalCreditAmount);
        Assert.Equal(0, created.Return.CreditAmount);
        Assert.Equal(7, await StockAsync("MAIN", product.Id));
        var movement = await _db.StockMovements
            .SingleAsync(m => m.MovementType == MovementTypes.PurchaseReturn);
        Assert.Equal("out", movement.Type);
        Assert.Equal(3, movement.Quantity);
        Assert.Equal(created.Return.Id, movement.ReferenceId);
        // پیش از تأیید مانده تغییری نکرده است.
        Assert.Equal(110000, (await PayableAsync(supplier.Id)).PayableBalance);

        // تکرار همان سند خروج دوم نمی‌سازد.
        var replay = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "خراب بود",
                new[]
                {
                    new PurchaseReturnLineRequest(receipt.Lines[0].Id, 3)
                },
                IdempotencyKey: "prt-1"),
            Settings, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Replayed, replay.Status);
        Assert.Equal(7, await StockAsync("MAIN", product.Id));
        Assert.Equal(1, await _db.PurchaseReturns.CountAsync());

        var approved = await PurchaseReturnService.DecideAsync(
            _db, created.Return.Id, approve: true, "تأیید شد", "prt-1-ok",
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Ok, approved.Status);
        Assert.Equal(33000, approved.Return!.CreditAmount);
        var payable = await PayableAsync(supplier.Id);
        Assert.Equal(77000, payable.PayableBalance);
        Assert.Equal(33000, payable.TotalReturnCredits);
        // بستانکاری روی همان فاکتور باز اعمال شده است.
        var summary = (await SupplierFinanceService.SummarizeInvoicesAsync(
            _db, new[] { invoice }))[0];
        Assert.Equal(33000, summary.AmountPaid);
        Assert.Equal(77000, summary.AmountRemaining);

        var replayApprove = await PurchaseReturnService.DecideAsync(
            _db, created.Return.Id, approve: true, "تأیید شد", "prt-1-ok",
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Replayed, replayApprove.Status);
        var doubleApprove = await PurchaseReturnService.DecideAsync(
            _db, created.Return.Id, approve: true, null, "prt-1-ok-2",
            actor: PurchasingManager);
        Assert.Equal(PurchasingStatus.Conflict, doubleApprove.Status);
    }

    [Fact]
    public async Task ReturnLimits_ReceivedAndAvailable()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 10);
        var receipt = await ReceiveAsync(order, 10);

        // بیشتر از دریافتی همان ردیف.
        var tooMuch = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "اضافی",
                new[]
                {
                    new PurchaseReturnLineRequest(receipt.Lines[0].Id, 11)
                }),
            Settings, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Conflict, tooMuch.Status);

        // بخشی از موجودی فروخته شده؛ برگشت از موجودی قابل خروج بیشتر است.
        var issue = await InventoryService.CreateMovementAsync(
            _db, product.Id, "out", 8, "خروج فروش", "issue-1");
        Assert.Equal(MovementStatus.Created, issue.Status);
        Assert.Equal(2, await StockAsync("MAIN", product.Id));
        var overAvailable = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "خراب",
                new[]
                {
                    new PurchaseReturnLineRequest(receipt.Lines[0].Id, 3)
                }),
            Settings, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Conflict, overAvailable.Status);
        Assert.Equal(2, await StockAsync("MAIN", product.Id));
        Assert.Equal(0, await _db.PurchaseReturns.CountAsync());
    }

    [Fact]
    public async Task ReturnRejectedQuarantine_ExpiredBatch()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 10);
        // بچ منقضی است: رسید پذیرفته به انبار اصلی ممنوع است و ۸ پذیرفته
        // با دلیل به قرنطینه می‌رود؛ ۲ ردشده هم در قرنطینه است.
        var quarantine = await _db.Warehouses
            .SingleAsync(w => w.Code == "QUARANTINE");
        var receipt = await ReceiveAsync(order, 8, "B-EXP",
            rejectedQuantity: 2,
            rejectedDisposition: RejectedDispositions.Quarantine,
            expiry: PastExpiry, warehouseId: quarantine.Id);
        Assert.Equal(10, await StockAsync("QUARANTINE", product.Id));
        Assert.Equal(0, await StockAsync("MAIN", product.Id));

        var created = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "منقضی برگشت خورد",
                new[]
                {
                    new PurchaseReturnLineRequest(
                        receipt.Lines[0].Id, 2,
                        SourceKind:
                            PurchaseReturnSourceKinds.RejectedQuarantine)
                },
                IdempotencyKey: "prt-q"),
            Settings, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, created.Status);
        Assert.Equal(8, await StockAsync("QUARANTINE", product.Id));
        Assert.Equal(0, await StockAsync("MAIN", product.Id));
        var line = created.Return!.Lines[0];
        Assert.Equal(PurchaseReturnSourceKinds.RejectedQuarantine,
            line.SourceKind);
        Assert.NotNull(line.StockMovementId);

        // همان مقدار ردشده دوباره برگشت‌پذیر نیست.
        var again = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "دوباره",
                new[]
                {
                    new PurchaseReturnLineRequest(
                        receipt.Lines[0].Id, 1,
                        SourceKind:
                            PurchaseReturnSourceKinds.RejectedQuarantine)
                }),
            Settings, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Conflict, again.Status);
    }

    [Fact]
    public async Task RejectedReturn_NoCreditEffect()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 10);
        var receipt = await ReceiveAsync(order, 10);
        await InvoiceAsync(receipt, 10);
        var created = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "خراب",
                new[]
                {
                    new PurchaseReturnLineRequest(receipt.Lines[0].Id, 2)
                },
                IdempotencyKey: "prt-rej"),
            Settings, actor: Storekeeper);
        Assert.Equal(PurchasingStatus.Created, created.Status);

        var noReason = await PurchaseReturnService.DecideAsync(
            _db, created.Return!.Id, approve: false, null, "prt-rej-1",
            actor: Finance);
        Assert.Equal(PurchasingStatus.BadRequest, noReason.Status);
        var rejected = await PurchaseReturnService.DecideAsync(
            _db, created.Return.Id, approve: false,
            "تأمین‌کننده نپذیرفت", "prt-rej-2", actor: Finance);
        Assert.Equal(PurchasingStatus.Ok, rejected.Status);
        Assert.Equal(0, rejected.Return!.CreditAmount);
        Assert.Equal(110000, (await PayableAsync(supplier.Id)).PayableBalance);
        Assert.Equal(8, await StockAsync("MAIN", product.Id));
    }

    [Fact]
    public async Task Statement_ReconcilesWithBalances()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 20);
        var receipt1 = await ReceiveAsync(order, 10, "B-1");
        var invoice1 = await InvoiceAsync(receipt1, 10); // 110,000
        var payment = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 60000,
                Allocations: new[]
                {
                    new SupplierPaymentAllocationRequest(invoice1.Id, 60000)
                },
                IdempotencyKey: "pay-st"),
            actor: Finance);
        Assert.Equal(PurchasingStatus.Created, payment.Status);
        var receipt2 = await ReceiveAsync(order, 10, "B-2");
        var invoice2 = await InvoiceAsync(receipt2, 10); // 110,000
        var purchaseReturn = await PurchaseReturnService.CreateAsync(_db,
            new PurchaseReturnRequest(supplier.Id, "خراب",
                new[]
                {
                    new PurchaseReturnLineRequest(receipt2.Lines[0].Id, 2)
                },
                IdempotencyKey: "prt-st"),
            Settings, actor: Storekeeper);
        await PurchaseReturnService.DecideAsync(
            _db, purchaseReturn.Return!.Id, approve: true, null, "prt-st-ok",
            actor: Finance);
        // برگشت پرداخت جزئی هم در صورت‌حساب دیده می‌شود.
        var extra = await SupplierFinanceService.CreatePaymentAsync(_db,
            new SupplierPaymentRequest(supplier.Id, 10000,
                IdempotencyKey: "pay-st-2"),
            actor: Finance);
        await SupplierFinanceService.ReversePaymentAsync(
            _db, extra.Payment!.Id, "اشتباه", "pay-st-2-undo",
            actor: Finance);

        var statement = await SupplierFinanceService.StatementAsync(
            _db, supplier.Id);
        Assert.NotNull(statement);
        // ۲۲۰٬۰۰۰ فاکتور − ۶۰٬۰۰۰ پرداخت − ۲۲٬۰۰۰ بستانکاری = ۱۳۸٬۰۰۰.
        Assert.Equal(138000, statement!.Summary.PayableBalance);
        Assert.Equal(138000, statement.Entries[^1].RunningBalance);
        Assert.Equal(statement.Summary.PayableBalance,
            statement.Summary.OpenInvoiceAmount
                - statement.Summary.PrepaymentBalance);
        Assert.Contains(statement.Entries, e => e.Type == "Invoice");
        Assert.Contains(statement.Entries, e => e.Type == "Payment");
        Assert.Contains(statement.Entries,
            e => e.Type == "PaymentReversal");
        Assert.Contains(statement.Entries,
            e => e.Type == "PurchaseReturn" && e.Credit == 22000);
        Assert.Equal(2, statement.Summary.OpenInvoiceCount);
        _ = invoice2;
    }

    [Fact]
    public async Task ReorderSuggestion_AvailableMinimumAndLastCost()
    {
        var supplier = await AddSupplierAsync();
        var product = await AddProductAsync();
        var other = await AddProductAsync();
        var order = await AddConfirmedOrderAsync(supplier, product, 10);
        await ReceiveAsync(order, 10);
        var main = await _db.Warehouses.SingleAsync(w => w.Code == "MAIN");
        _db.WarehouseProductSettings.AddRange(
            new WarehouseProductSetting
            {
                WarehouseId = main.Id, ProductId = product.Id,
                MinimumQuantity = 6
            },
            new WarehouseProductSetting
            {
                WarehouseId = main.Id, ProductId = other.Id,
                MinimumQuantity = 5
            });
        await _db.SaveChangesAsync();
        // ۵ واحد رزروشده: موجودی قابل فروش ۵ و زیر حداقل ۶.
        var balance = await _db.InventoryBalances
            .SingleAsync(b => b.ProductId == product.Id);
        balance.ReservedQuantity = 5;
        await _db.SaveChangesAsync();

        var (items, error) = await ReorderSuggestionService.ListAsync(
            _db, null, 2m);
        Assert.Null(error);
        Assert.Equal(2, items!.Count);
        var first = items.Single(i => i.ProductId == product.Id);
        Assert.Equal(10, first.PhysicalQuantity);
        Assert.Equal(5, first.ReservedQuantity);
        Assert.Equal(5, first.AvailableQuantity);
        Assert.Equal(6, first.MinimumQuantity);
        Assert.Equal(1, first.ShortageQuantity);
        Assert.Equal(7, first.SuggestedQuantity); // ۲×۶ − ۵
        Assert.Equal(supplier.Id, first.LastSupplierId);
        Assert.Equal(10000, first.LastBaseUnitCost);
        var second = items.Single(i => i.ProductId == other.Id);
        Assert.Equal(0, second.AvailableQuantity);
        Assert.Equal(10, second.SuggestedQuantity);
        Assert.Null(second.LastSupplierId);

        var (badItems, badError) = await ReorderSuggestionService.ListAsync(
            _db, null, 0.5m);
        Assert.Null(badItems);
        Assert.NotNull(badError);
    }

    [Fact]
    public void PermissionCatalog_PhaseC()
    {
        Assert.Equal(146, AuthSeed.PermissionCodes.Count);
        Assert.Contains("purchase-returns.view", AuthSeed.PermissionCodes);
        Assert.Contains("purchase-returns.create", AuthSeed.PermissionCodes);
        Assert.Contains("purchase-returns.approve", AuthSeed.PermissionCodes);
        Assert.Contains("supplier-payments.view", AuthSeed.PermissionCodes);
        Assert.Contains("supplier-payments.create", AuthSeed.PermissionCodes);
        Assert.Contains("supplier-payments.reverse", AuthSeed.PermissionCodes);

        var permissions = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        var roles = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var grants = AuthSeed.RolePermissions
            .GroupBy(rp => roles[rp.RoleId])
            .ToDictionary(g => g.Key,
                g => g.Select(rp => permissions[rp.PermissionId]).ToHashSet());
        Assert.Contains("supplier-payments.create", grants["finance-manager"]);
        Assert.Contains("supplier-payments.reverse", grants["finance-manager"]);
        Assert.DoesNotContain("supplier-payments.create",
            grants["purchasing-manager"]);
        Assert.Contains("purchase-returns.approve",
            grants["purchasing-manager"]);
        Assert.Contains("purchase-returns.create",
            grants["purchasing-specialist"]);
        Assert.DoesNotContain("purchase-returns.approve",
            grants["purchasing-specialist"]);
        Assert.Contains("purchase-returns.create", grants["storekeeper"]);
        Assert.DoesNotContain("supplier-payments.view", grants["storekeeper"]);
        Assert.Equal(142, grants["system-admin"].Count); // ۱۴۶ دسترسی منهای ۴ دسترسی درگاه مشتری
    }
}
