using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز C چرخه‌ی مشتری و سفارش: بارگیری کامل/جزئی از رزرو به انبار
// در راه، تحویل جزئی و فاکتور به‌ازای هر تحویل با موعد، پرداخت جزئی و
// چندفاکتوری، اضافه‌پرداخت و اعمال پیش‌دریافت، مرجوعی به قرنطینه و
// بستانکاری پس از بررسی، مانده‌ی محاسبه‌ای و مواجهه بدون دوبارشماری،
// لغو پس از بارگیری، برگشت دریافت و تکمیل با لغو باقی‌مانده.
public class CustomerOrderPhaseCTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly SalesSettings Settings = new(10m, 10m, 48);

    public CustomerOrderPhaseCTests()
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
        string code = "P-1", decimal price = 1000, decimal? taxRate = null)
    {
        var product = new Product
        {
            Code = code, Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = price, IsActive = true,
            TrackBatch = true, TrackExpiry = true, TaxRatePercent = taxRate
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task<Customer> AddCustomerAsync(
        string code = "C-1", decimal creditLimit = 1000000, int termsDays = 30)
    {
        var result = await CustomerService.CreateAsync(_db, new CustomerRequest(
            code, "فروشگاه نمونه", CreditLimit: creditLimit,
            PaymentTermsDays: termsDays));
        Assert.Equal(CustomerStatus.Created, result.Status);
        return result.Customer!;
    }

    private async Task ReceiptAsync(
        int productId, decimal quantity, string batchCode, int expiryDays)
    {
        var result = await InventoryService.CreateReceiptAsync(_db,
            new ReceiptRequest(productId, null, quantity, null, batchCode,
                null, Today.AddDays(expiryDays), null, null, null, null));
        Assert.Equal(MovementStatus.Created, result.Status);
    }

    private async Task<SalesOrder> ReservedOrderAsync(
        int customerId, int productId, decimal quantity,
        decimal lineDiscount = 0, decimal orderDiscount = 0)
    {
        var draft = await OrderService.CreateDraftAsync(_db, new OrderRequest(
            customerId, null,
            new[] { new OrderLineRequest(productId, quantity, null, null, lineDiscount) },
            orderDiscount), Settings);
        Assert.Equal(OrderResultStatus.Created, draft.Status);
        var confirmed = await OrderService.ConfirmAsync(_db, draft.Order!.Id,
            new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Ok, confirmed.Status);
        Assert.Equal(SalesOrderStatuses.Reserved, confirmed.Order!.Status);
        return confirmed.Order;
    }

    private async Task<decimal> BalanceInAsync(string warehouseType, int productId)
    {
        _db.ChangeTracker.Clear();
        return await _db.InventoryBalances.AsNoTracking()
            .Where(b => b.ProductId == productId
                && b.Warehouse!.Type == warehouseType)
            .SumAsync(b => (decimal?)b.Quantity) ?? 0m;
    }

    private async Task<decimal> ReservedInMainAsync(int productId)
    {
        _db.ChangeTracker.Clear();
        return await _db.InventoryBalances.AsNoTracking()
            .Where(b => b.ProductId == productId
                && b.Warehouse!.Type == WarehouseTypes.Main)
            .SumAsync(b => (decimal?)b.ReservedQuantity) ?? 0m;
    }

    [Fact]
    public async Task PartialLoadDeliverInvoicePaymentReturn_FullCycleNumbers()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "EARLY", 10);
        await ReceiptAsync(product.Id, 10, "LATE", 90);
        var customer = await AddCustomerAsync(termsDays: 30);
        // ۱۰ × ۱۰۰۰ با تخفیف ردیف ۱۰٪ و مالیات ۱۰٪ = ۹۹۰۰
        var order = await ReservedOrderAsync(customer.Id, product.Id, 10, 10);
        Assert.Equal(9900m, order.GrandTotal);
        var lineId = order.Lines[0].Id;

        // بارگیری جزئی ۴ عدد: از بچ نزدیک‌تر به انقضا، به انبار در راه.
        var load = await FulfillmentService.LoadOrderAsync(_db, order.Id,
            new LoadOrderRequest(
                new[] { new FulfillmentLineRequest(lineId, 4) },
                IdempotencyKey: "load-1"));
        Assert.Equal(FulfillmentStatus.Created, load.Status);
        Assert.Equal(SalesOrderStatuses.Loaded, load.Order!.Status);
        Assert.Equal(4m, load.Order.Lines[0].LoadedQuantity);
        Assert.Equal(16m, await BalanceInAsync(WarehouseTypes.Main, product.Id));
        Assert.Equal(4m, await BalanceInAsync(WarehouseTypes.Transit, product.Id));
        Assert.Equal(6m, await ReservedInMainAsync(product.Id));
        Assert.Equal("EARLY", load.Loading!.Lines[0].StockBatch!.BatchCode);

        // تکرار بارگیری با همان کلید سند دوم نمی‌سازد.
        var loadReplay = await FulfillmentService.LoadOrderAsync(_db, order.Id,
            new LoadOrderRequest(
                new[] { new FulfillmentLineRequest(lineId, 4) },
                IdempotencyKey: "load-1"));
        Assert.Equal(FulfillmentStatus.Replayed, loadReplay.Status);
        Assert.Equal(load.Loading.Id, loadReplay.Loading!.Id);
        Assert.Equal(4m, await BalanceInAsync(WarehouseTypes.Transit, product.Id));

        // لغو پس از بارگیری رد می‌شود.
        var cancel = await OrderService.CancelAsync(_db, order.Id,
            new CancelOrderRequest("اشتباه"));
        Assert.Equal(OrderResultStatus.Conflict, cancel.Status);

        // تحویل ۴ عدد و فاکتور همان تحویل: ۴/۱۰ از ۹۹۰۰ = ۳۹۶۰، موعد +۳۰ روز.
        var deliver = await FulfillmentService.DeliverOrderAsync(_db, order.Id,
            new DeliverOrderRequest(ReceiverName: "گیرنده",
                IdempotencyKey: "deliver-1"));
        Assert.Equal(FulfillmentStatus.Created, deliver.Status);
        Assert.Equal(SalesOrderStatuses.PartiallyDelivered, deliver.Order!.Status);
        Assert.Equal(4m, deliver.Order.Lines[0].DeliveredQuantity);
        var invoice1 = deliver.Invoice!;
        Assert.StartsWith("INV-", invoice1.InvoiceNumber);
        Assert.Equal(3960m, invoice1.GrandTotal);
        Assert.Equal(30, (invoice1.DueDate - invoice1.IssuedAt).Days);
        Assert.Equal(0m, await BalanceInAsync(WarehouseTypes.Transit, product.Id));

        // مواجهه دوبار شمرده نمی‌شود: مانده ۳۹۶۰ + فاکتورنشده ۵۹۴۰ = ۹۹۰۰.
        var balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(3960m, balance!.Balance);
        Assert.Equal(5940m, balance.ConfirmedOrderExposure);
        Assert.Equal(9900m, balance.CreditExposure);

        // پرداخت جزئی ۱۰۰۰ روی فاکتور اول.
        var payment1 = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 1000, PaymentMethods.Card,
                Allocations: new[] { new PaymentAllocationRequest(invoice1.Id, 1000) },
                IdempotencyKey: "pay-1"));
        Assert.Equal(FulfillmentStatus.Created, payment1.Status);
        var summary1 = await FulfillmentService.SummarizeInvoiceAsync(
            _db, await FulfillmentService.LoadInvoiceAsync(_db, invoice1.Id)
                ?? invoice1);
        Assert.Equal(InvoiceStatuses.PartiallyPaid, summary1.Status);
        Assert.Equal(2960m, summary1.AmountRemaining);

        // بارگیری و تحویل باقی‌مانده ۶ عدد؛ فاکتور دوم ۵۹۴۰.
        var load2 = await FulfillmentService.LoadOrderAsync(_db, order.Id,
            new LoadOrderRequest(IdempotencyKey: "load-2"));
        Assert.Equal(FulfillmentStatus.Created, load2.Status);
        var deliver2 = await FulfillmentService.DeliverOrderAsync(_db, order.Id,
            new DeliverOrderRequest(IdempotencyKey: "deliver-2"));
        Assert.Equal(SalesOrderStatuses.Delivered, deliver2.Order!.Status);
        var invoice2 = deliver2.Invoice!;
        Assert.Equal(5940m, invoice2.GrandTotal);
        Assert.Equal(9900m, invoice1.GrandTotal + invoice2.GrandTotal);
        Assert.Equal(10m, await BalanceInAsync(WarehouseTypes.Main, product.Id));
        Assert.Equal(0m, await ReservedInMainAsync(product.Id));

        // مرجوعی ۲ عدد به قرنطینه؛ پیش از بررسی بستانکاری نیست.
        var salesReturn = await FulfillmentService.CreateReturnAsync(_db, order.Id,
            new CreateReturnRequest(
                new[] { new FulfillmentLineRequest(lineId, 2) },
                invoice2.Id, "آسیب بسته‌بندی", IdempotencyKey: "ret-1"));
        Assert.Equal(FulfillmentStatus.Created, salesReturn.Status);
        Assert.Equal(SalesReturnStatuses.Received, salesReturn.Return!.Status);
        Assert.Equal(2m, await BalanceInAsync(WarehouseTypes.Quarantine, product.Id));
        balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(0m, balance!.ReturnCreditTotal);
        Assert.Equal(8900m, balance.Balance);

        // مرجوعی بیش از تحویل‌شده‌ی مرجوع‌نشده رد می‌شود (۸ باقی مانده).
        var excess = await FulfillmentService.CreateReturnAsync(_db, order.Id,
            new CreateReturnRequest(
                new[] { new FulfillmentLineRequest(lineId, 9) },
                Reason: "زیاد"));
        Assert.Equal(FulfillmentStatus.BadRequest, excess.Status);

        // تأیید بررسی با پذیرش ۱ از ۲: بستانکاری ۱/۱۰ از ۹۹۰۰ = ۹۹۰.
        var returnLineId = salesReturn.Return.Lines[0].Id;
        var inspector = new ActorContext(9, "whmgr", "بازرس انبار",
            ["warehouse-manager"], ["returns.approve"]);
        var approve = await FulfillmentService.ApproveReturnAsync(
            _db, salesReturn.Return.Id, new ApproveReturnRequest(
                new[] { new ApproveReturnLineRequest(returnLineId, 1) },
                InspectedBy: "نام جعلی", IdempotencyKey: "approve-1"),
            actor: inspector);
        Assert.Equal("بازرس انبار", approve.Return!.InspectedBy);
        Assert.Equal(9, approve.Return.InspectedByUserId);
        Assert.Equal(FulfillmentStatus.Ok, approve.Status);
        Assert.Equal(SalesReturnStatuses.Approved, approve.Return!.Status);
        Assert.Equal(990m, approve.Return.CreditAmount);
        Assert.StartsWith("CN-", approve.Return.CreditNoteNumber);
        // کالا در قرنطینه می‌ماند و قابل فروش نیست.
        Assert.Equal(2m, await BalanceInAsync(WarehouseTypes.Quarantine, product.Id));

        // پرداخت چندفاکتوری: بستانکاری مرجوعی اول روی فاکتور وصل به
        // مرجوعی (فاکتور۲) می‌نشیند؛ مانده فاکتور۱ ۲۹۶۰ و فاکتور۲
        // ۵۹۴۰−۹۹۰=۴۹۵۰ است و جمع تخصیص همان ۷۹۱۰ می‌شود.
        summary1 = await FulfillmentService.SummarizeInvoiceAsync(_db,
            (await FulfillmentService.LoadInvoiceAsync(_db, invoice1.Id))!);
        Assert.Equal(2960m, summary1.AmountRemaining);
        var summaryBeforePay2 = await FulfillmentService
            .SummarizeInvoiceAsync(_db,
                (await FulfillmentService.LoadInvoiceAsync(_db, invoice2.Id))!);
        Assert.Equal(4950m, summaryBeforePay2.AmountRemaining);
        var payment2 = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 8000, PaymentMethods.Transfer,
                Allocations: new[]
                {
                    new PaymentAllocationRequest(invoice1.Id, 2960),
                    new PaymentAllocationRequest(invoice2.Id, 4950)
                },
                IdempotencyKey: "pay-2"));
        Assert.Equal(FulfillmentStatus.Created, payment2.Status);
        // تکرار پرداخت با همان کلید سند دوم نمی‌سازد.
        var paymentReplay = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 8000, PaymentMethods.Transfer,
                IdempotencyKey: "pay-2"));
        Assert.Equal(FulfillmentStatus.Replayed, paymentReplay.Status);
        Assert.Equal(payment2.Payment!.Id, paymentReplay.Payment!.Id);

        // مانده: فاکتورها ۹۹۰۰ − بستانکاری مرجوعی ۹۹۰ − دریافت‌ها
        // (۱۰۰۰+۸۰۰۰) = ۹۰-؛ همان ۹۰ تخصیص‌نیافته‌ی پرداخت دوم
        // پیش‌دریافت مشتری می‌ماند.
        balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(-90m, balance!.Balance);
        Assert.Equal(90m, balance.UnappliedCredit);
        Assert.Equal(1000000m + 90m, balance.AvailableCredit);

        var summary2 = await FulfillmentService.SummarizeInvoiceAsync(_db,
            (await FulfillmentService.LoadInvoiceAsync(_db, invoice2.Id))!);
        Assert.Equal(InvoiceStatuses.Paid, summary2.Status);

        // صورتحساب با مانده‌ی جاری به همان عدد می‌رسد.
        var statement = await FulfillmentService.StatementAsync(_db, customer.Id);
        Assert.Equal(-90m, statement[^1].RunningBalance);

        // تکمیل سفارش تحویل‌شده.
        var complete = await FulfillmentService.CompleteOrderAsync(_db, order.Id,
            new CompleteOrderRequest(IdempotencyKey: "complete-1"));
        Assert.Equal(FulfillmentStatus.Ok, complete.Status);
        Assert.Equal(SalesOrderStatuses.Completed, complete.Order!.Status);
    }

    [Fact]
    public async Task OverpaymentCredit_AppliesToNextInvoice()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 20, "B1", 60);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 5);
        await FulfillmentService.LoadOrderAsync(_db, order.Id, new LoadOrderRequest());
        var deliver = await FulfillmentService.DeliverOrderAsync(
            _db, order.Id, new DeliverOrderRequest());
        var invoice = deliver.Invoice!;
        Assert.Equal(5500m, invoice.GrandTotal);

        // اضافه‌پرداخت: ۷۰۰۰ پرداخت، ۵۵۰۰ تخصیص، ۱۵۰۰ پیش‌دریافت.
        var payment = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 7000, PaymentMethods.Cash,
                Allocations: new[]
                {
                    new PaymentAllocationRequest(invoice.Id, 5500)
                }));
        Assert.Equal(FulfillmentStatus.Created, payment.Status);
        var balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(-1500m, balance!.Balance);
        Assert.Equal(1500m, balance.UnappliedCredit);

        // فاکتور بعدی ۲۲۰۰: پیش‌دریافت ۱۵۰۰ خودکار اعمال می‌شود.
        var order2 = await ReservedOrderAsync(customer.Id, product.Id, 2);
        await FulfillmentService.LoadOrderAsync(_db, order2.Id, new LoadOrderRequest());
        var deliver2 = await FulfillmentService.DeliverOrderAsync(
            _db, order2.Id, new DeliverOrderRequest());
        var summary = await FulfillmentService.SummarizeInvoiceAsync(_db,
            (await FulfillmentService.LoadInvoiceAsync(_db, deliver2.Invoice!.Id))!);
        Assert.Equal(1500m, summary.AmountPaid);
        Assert.Equal(700m, summary.AmountRemaining);
        Assert.Equal(InvoiceStatuses.PartiallyPaid, summary.Status);
        balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(700m, balance!.Balance);
        Assert.Equal(0m, balance.UnappliedCredit);
    }

    [Fact]
    public async Task AllocationOverRemaining_AndPaymentReversal()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 60);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 2);
        await FulfillmentService.LoadOrderAsync(_db, order.Id, new LoadOrderRequest());
        var deliver = await FulfillmentService.DeliverOrderAsync(
            _db, order.Id, new DeliverOrderRequest());
        var invoice = deliver.Invoice!;

        var overAllocate = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 3000, PaymentMethods.Cash,
                Allocations: new[]
                {
                    new PaymentAllocationRequest(invoice.Id, 2201)
                }));
        Assert.Equal(FulfillmentStatus.BadRequest, overAllocate.Status);

        var payment = await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 2200, PaymentMethods.Cash,
                Allocations: new[]
                {
                    new PaymentAllocationRequest(invoice.Id, 2200)
                },
                IdempotencyKey: "pay-x"));
        var summary = await FulfillmentService.SummarizeInvoiceAsync(_db,
            (await FulfillmentService.LoadInvoiceAsync(_db, invoice.Id))!);
        Assert.Equal(InvoiceStatuses.Paid, summary.Status);

        var reverse = await FulfillmentService.ReversePaymentAsync(
            _db, payment.Payment!.Id,
            new ReversePaymentRequest("ثبت اشتباه", "rev-1"));
        Assert.Equal(FulfillmentStatus.Ok, reverse.Status);
        Assert.True(reverse.Payment!.IsReversed);
        summary = await FulfillmentService.SummarizeInvoiceAsync(_db,
            (await FulfillmentService.LoadInvoiceAsync(_db, invoice.Id))!);
        Assert.Equal(InvoiceStatuses.Unpaid, summary.Status);
        var balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(2200m, balance!.Balance);
        Assert.Equal(0m, balance.PaymentTotal);

        var reverseAgain = await FulfillmentService.ReversePaymentAsync(
            _db, payment.Payment.Id, new ReversePaymentRequest("دوباره"));
        Assert.Equal(FulfillmentStatus.Conflict, reverseAgain.Status);
    }

    [Fact]
    public async Task CompletePartial_CancelsRemainingAndReturnsVehicleStock()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 60);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 10);
        var lineId = order.Lines[0].Id;
        await FulfillmentService.LoadOrderAsync(_db, order.Id,
            new LoadOrderRequest(new[] { new FulfillmentLineRequest(lineId, 6) }));
        await FulfillmentService.DeliverOrderAsync(_db, order.Id,
            new DeliverOrderRequest(new[] { new FulfillmentLineRequest(lineId, 4) }));
        Assert.Equal(2m, await BalanceInAsync(WarehouseTypes.Transit, product.Id));
        Assert.Equal(4m, await ReservedInMainAsync(product.Id));

        var noReason = await FulfillmentService.CompleteOrderAsync(
            _db, order.Id, new CompleteOrderRequest());
        Assert.Equal(FulfillmentStatus.BadRequest, noReason.Status);

        var complete = await FulfillmentService.CompleteOrderAsync(_db, order.Id,
            new CompleteOrderRequest("مشتری باقی‌مانده را نخواست", "comp-1"));
        Assert.Equal(FulfillmentStatus.Ok, complete.Status);
        Assert.Equal(SalesOrderStatuses.Completed, complete.Order!.Status);
        Assert.Equal(6m, complete.Order.Lines[0].RemainingCancelledQuantity);
        // ۲ عدد روی خودرو به انبار اصلی برگشت و رزرو ۴ عدد آزاد شد.
        Assert.Equal(6m, await BalanceInAsync(WarehouseTypes.Main, product.Id));
        Assert.Equal(0m, await BalanceInAsync(WarehouseTypes.Transit, product.Id));
        Assert.Equal(0m, await ReservedInMainAsync(product.Id));
        // مواجهه‌ی فاکتورنشده‌ی سفارش تکمیل‌شده صفر است.
        var balance = await CustomerService.GetBalanceAsync(_db, customer.Id);
        Assert.Equal(0m, balance!.ConfirmedOrderExposure);
        Assert.Equal(4400m, balance.Balance);
    }

    [Fact]
    public async Task DeliverBeforeLoad_AndLoadCancelled_AreConflicts()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 60);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 3);
        var deliver = await FulfillmentService.DeliverOrderAsync(
            _db, order.Id, new DeliverOrderRequest());
        Assert.Equal(FulfillmentStatus.Conflict, deliver.Status);

        var order2 = await ReservedOrderAsync(customer.Id, product.Id, 2);
        await OrderService.CancelAsync(_db, order2.Id,
            new CancelOrderRequest("لغو مشتری"));
        var load = await FulfillmentService.LoadOrderAsync(
            _db, order2.Id, new LoadOrderRequest());
        Assert.Equal(FulfillmentStatus.Conflict, load.Status);
    }

    [Fact]
    public async Task OverdueInvoice_BlocksNewCreditOrderWithoutApproval()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 20, "B1", 60);
        var customer = await AddCustomerAsync(termsDays: 0);
        var order = await ReservedOrderAsync(customer.Id, product.Id, 2);
        await FulfillmentService.LoadOrderAsync(_db, order.Id, new LoadOrderRequest());
        var deliver = await FulfillmentService.DeliverOrderAsync(
            _db, order.Id, new DeliverOrderRequest());
        // موعد را به گذشته می‌بریم تا سررسیدگذشته شود.
        _db.ChangeTracker.Clear();
        var invoice = await _db.SalesInvoices.SingleAsync(
            i => i.Id == deliver.Invoice!.Id);
        invoice.DueDate = DateTime.UtcNow.AddDays(-1);
        await _db.SaveChangesAsync();
        var summary = await FulfillmentService.SummarizeInvoiceAsync(_db,
            (await FulfillmentService.LoadInvoiceAsync(_db, invoice.Id))!);
        Assert.Equal(InvoiceStatuses.Overdue, summary.Status);

        var draft = await OrderService.CreateDraftAsync(_db, new OrderRequest(
            customer.Id, null,
            new[] { new OrderLineRequest(product.Id, 1) }), Settings);
        var confirm = await OrderService.ConfirmAsync(_db, draft.Order!.Id,
            new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, confirm.Status);
        Assert.True(confirm.RequiresCreditApproval);

        var manager = new ActorContext(7, "salesmgr", "مدیر فروش",
            ["sales-manager"], ["orders.confirm", "orders.credit.approve"]);
        var approved = await OrderService.ConfirmAsync(_db, draft.Order.Id,
            new ConfirmOrderRequest(CreditApproved: true,
                CreditApprovalReason: "مشتری خوش‌حساب است",
                ApprovedBy: "نام جعلی"), Settings, actor: manager);
        Assert.Equal(OrderResultStatus.Ok, approved.Status);
    }

    [Fact]
    public async Task TaxExemptProduct_UsesProductTaxRate()
    {
        var product = await AddProductAsync(taxRate: 0m);
        await ReceiptAsync(product.Id, 10, "B1", 60);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 3);
        Assert.Equal(0m, order.TaxTotal);
        Assert.Equal(3000m, order.GrandTotal);
        await FulfillmentService.LoadOrderAsync(_db, order.Id, new LoadOrderRequest());
        var deliver = await FulfillmentService.DeliverOrderAsync(
            _db, order.Id, new DeliverOrderRequest());
        Assert.Equal(0m, deliver.Invoice!.TaxTotal);
        Assert.Equal(3000m, deliver.Invoice.GrandTotal);
    }

    [Fact]
    public async Task Timeline_ContainsFullCycleEvents()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 10, "B1", 60);
        var customer = await AddCustomerAsync();
        var order = await ReservedOrderAsync(customer.Id, product.Id, 2);
        await FulfillmentService.LoadOrderAsync(_db, order.Id, new LoadOrderRequest());
        var deliver = await FulfillmentService.DeliverOrderAsync(
            _db, order.Id, new DeliverOrderRequest());
        await FulfillmentService.CreatePaymentAsync(_db,
            new CreatePaymentRequest(customer.Id, 2200, PaymentMethods.Cash,
                Allocations: new[]
                {
                    new PaymentAllocationRequest(deliver.Invoice!.Id, 2200)
                }));
        _db.ChangeTracker.Clear();
        var loaded = await OrderService.LoadOrderAsync(_db, order.Id);
        var events = await FulfillmentService.TimelineAsync(_db, loaded!);
        var types = events.Select(e => e.Type).ToList();
        Assert.Contains("Created", types);
        Assert.Contains("Confirmed", types);
        Assert.Contains("Reserved", types);
        Assert.Contains("Loaded", types);
        Assert.Contains("Delivered", types);
        Assert.Contains("Invoiced", types);
        Assert.Contains("Paid", types);
    }
}
