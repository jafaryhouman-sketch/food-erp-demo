namespace Haseb.Api.Models;

// بارگیری، تحویل، فاکتور، مرجوعی و دریافت مشتری (فاز C چرخه‌ی مشتری و
// سفارش؛ سند طراحی docs/design/customer-order-cycle-fa.md بخش‌های ۳، ۶ و ۷).
// هر سند شماره‌ی یکتا و کلید Idempotency دارد و سند نهایی حذف یا ویرایش
// نمی‌شود؛ اصلاح با سند برگشتی/مرجوعی است. به‌ازای هر تحویل یک فاکتور
// صادر می‌شود تا تحویل جزئی دقیق صورتحساب شود و مواجهه‌ی اعتباری از
// «سفارش تأییدشده‌ی فاکتورنشده» به «مانده‌ی فاکتور» تبدیل شود، نه هر دو.

public static class InvoiceStatuses
{
    public const string Unpaid = "Unpaid";
    public const string PartiallyPaid = "PartiallyPaid";
    public const string Paid = "Paid";
    public const string Overdue = "Overdue";

    public static string Label(string status) => status switch
    {
        Unpaid => "پرداخت‌نشده",
        PartiallyPaid => "پرداخت جزئی",
        Paid => "تسویه‌شده",
        Overdue => "سررسیدگذشته",
        _ => status
    };
}

public static class SalesReturnStatuses
{
    // مرجوعی روی مسیر گرفته شده و کالا هنوز روی خودروست (فاز B توزیع)؛
    // با برگشت خودرو به انبار، سند دریافت قرنطینه می‌شود و فقط آن‌وقت
    // بررسی و بستانکاری ممکن است.
    public const string OnVehicle = "OnVehicle";
    // دریافت فیزیکی در قرنطینه؛ بستانکاری هنوز ثبت نشده است.
    public const string Received = "Received";
    // بررسی تأیید شد و سند بستانکاری (Credit Note) صادر شد.
    public const string Approved = "Approved";
    // بررسی رد شد؛ بستانکاری صفر است و کالا در قرنطینه تعیین‌تکلیف می‌شود.
    public const string Rejected = "Rejected";

    public static string Label(string status) => status switch
    {
        OnVehicle => "روی خودرو (در انتظار برگشت به انبار)",
        Received => "دریافت‌شده در قرنطینه (در انتظار بررسی)",
        Approved => "تأییدشده (بستانکاری صادر شد)",
        Rejected => "ردشده در بررسی",
        _ => status
    };
}

public static class PaymentMethods
{
    public const string Cash = "Cash";
    public const string Card = "Card";
    public const string Cheque = "Cheque";
    public const string Transfer = "Transfer";
    public const string Other = "Other";

    public static bool IsValid(string? method) =>
        method is Cash or Card or Cheque or Transfer or Other;

    public static string Label(string method) => method switch
    {
        Cash => "نقد",
        Card => "کارت",
        Cheque => "چک",
        Transfer => "حواله/کارت‌به‌کارت",
        _ => "سایر"
    };
}

// سند بارگیری: مصرف رزرو سفارش (کامل یا جزئی به تفکیک ردیف) و انتقال کالا
// از انبار اصلی به انبار در راهِ خودرو تا لحظه‌ی تحویل معلوم باشد کجاست.
public class SalesLoading
{
    public int Id { get; set; }
    public string LoadingNumber { get; set; } = "";
    public int SalesOrderId { get; set; }
    public int FromWarehouseId { get; set; }
    public int TransitWarehouseId { get; set; }
    // بارگیری سفر توزیع (فاز B)؛ خالی یعنی بارگیری بدون سفر روی انبار
    // در راه عمومی. مقصد سفر، انبار در راه اختصاصی خودروست.
    public int? DistributionTripId { get; set; }
    public int? TripStopId { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public SalesOrder? SalesOrder { get; set; }
    public DistributionTrip? DistributionTrip { get; set; }
    public TripStop? TripStop { get; set; }
    public Warehouse? FromWarehouse { get; set; }
    public Warehouse? TransitWarehouse { get; set; }
    public List<SalesLoadingLine> Lines { get; set; } = new();
}

public class SalesLoadingLine
{
    public int Id { get; set; }
    public int SalesLoadingId { get; set; }
    public int SalesOrderLineId { get; set; }
    public int ProductId { get; set; }
    // بچ دقیق بارگیری‌شده از تخصیص FEFO رزرو؛ مرجوعی و تحویل به همین وصل‌اند.
    public int StockBatchId { get; set; }
    public int? ReservationAllocationId { get; set; }
    public decimal Quantity { get; set; }
    // مقدار تحویل‌شده از همین خط بارگیری؛ باقی‌مانده روی خودروست.
    public decimal DeliveredQuantity { get; set; }
    // مقدار برگشتی به انبار اصلی هنگام تکمیل سفارش با باقی‌مانده‌ی لغوشده.
    public decimal ReturnedToWarehouseQuantity { get; set; }

    public SalesLoading? SalesLoading { get; set; }
    public SalesOrderLine? SalesOrderLine { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }
}

// سند تحویل به مشتری؛ تحویل جزئی چند سند دارد و هر تحویل فاکتور خودش را
// همان لحظه صادر می‌کند (فاکتور فقط از تحویل، نه از سفارش تحویل‌نشده).
public class SalesDelivery
{
    public int Id { get; set; }
    public string DeliveryNumber { get; set; } = "";
    public int SalesOrderId { get; set; }
    public int CustomerId { get; set; }
    public string? ReceiverName { get; set; }
    // تحویل در توقف سفر توزیع (فاز B)؛ ثبت‌کننده راننده‌ی سفر یا
    // مدیر توزیع است و مالکیت سمت سرور بررسی می‌شود.
    public int? DistributionTripId { get; set; }
    public int? TripStopId { get; set; }
    public string? Notes { get; set; }
    public DateTime DeliveredAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public SalesOrder? SalesOrder { get; set; }
    public DistributionTrip? DistributionTrip { get; set; }
    public TripStop? TripStop { get; set; }
    public Customer? Customer { get; set; }
    public List<SalesDeliveryLine> Lines { get; set; } = new();
    public SalesInvoice? Invoice { get; set; }
}

public class SalesDeliveryLine
{
    public int Id { get; set; }
    public int SalesDeliveryId { get; set; }
    public int SalesOrderLineId { get; set; }
    public int? SalesLoadingLineId { get; set; }
    public int ProductId { get; set; }
    public int StockBatchId { get; set; }
    public decimal Quantity { get; set; }

    public SalesDelivery? SalesDelivery { get; set; }
    public SalesOrderLine? SalesOrderLine { get; set; }
    public SalesLoadingLine? SalesLoadingLine { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }
}

// فاکتور فروش نهایی؛ پس از صدور حذف و ویرایش ندارد. وضعیت پرداخت ذخیره
// نمی‌شود و از تخصیص دریافت‌ها و بستانکاری‌ها محاسبه می‌شود تا هیچ‌وقت
// با اسناد پرداخت ناهم‌خوان نشود.
public class SalesInvoice
{
    public int Id { get; set; }
    public string InvoiceNumber { get; set; } = "";
    public int CustomerId { get; set; }
    public int SalesOrderId { get; set; }
    public int SalesDeliveryId { get; set; }
    public DateTime IssuedAt { get; set; } = DateTime.UtcNow;
    // موعد پرداخت = تاریخ صدور + مهلت پرداخت مشتری (عکس‌برداری‌شده).
    public DateTime DueDate { get; set; }
    public int PaymentTermsDays { get; set; }

    public decimal Subtotal { get; set; }
    public decimal LineDiscountTotal { get; set; }
    public decimal OrderDiscountTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }

    public Customer? Customer { get; set; }
    public SalesOrder? SalesOrder { get; set; }
    public SalesDelivery? SalesDelivery { get; set; }
    public List<SalesInvoiceLine> Lines { get; set; } = new();
}

// ردیف فاکتور عکس‌برداری از ردیف سفارش است: قیمت، تخفیف‌ها و نرخ مالیات
// همان لحظه‌ی سفارش؛ سهم تخفیف‌ها متناسب با مقدار تحویل‌شده تقسیم می‌شود
// و در تحویل آخر باقی‌مانده‌ی گردکردن جمع می‌شود تا جمع فاکتورها دقیقاً
// جمع سفارش شود.
public class SalesInvoiceLine
{
    public int Id { get; set; }
    public int SalesInvoiceId { get; set; }
    public int SalesOrderLineId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }
    public decimal LineSubtotal { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal OrderDiscountAllocated { get; set; }
    public decimal LineTaxAmount { get; set; }
    public decimal LineTotal { get; set; }

    public SalesInvoice? SalesInvoice { get; set; }
    public SalesOrderLine? SalesOrderLine { get; set; }
    public Product? Product { get; set; }
}

// مرجوعی مشتری: ورود فیزیکی فقط به قرنطینه و بستانکاری فقط پس از تأیید
// بررسی و به مقدار پذیرفته‌شده (سند طراحی بخش ۶). کالا تا تعیین‌تکلیف با
// سندهای موجود قرنطینه (برگشت به انبار اصلی/حذف) همان‌جا می‌ماند.
public class SalesReturn
{
    public int Id { get; set; }
    public string ReturnNumber { get; set; } = "";
    public int CustomerId { get; set; }
    public int SalesOrderId { get; set; }
    public int? SalesInvoiceId { get; set; }
    public int QuarantineWarehouseId { get; set; }
    // مرجوعی روی مسیر (فاز B): تا برگشت خودرو کالا در انبار خودروست
    // (وضعیت OnVehicle) و QuarantineWarehouseId مقصد نهایی است.
    public int? DistributionTripId { get; set; }
    public int? TripStopId { get; set; }
    public int? VehicleWarehouseId { get; set; }
    public string Status { get; set; } = SalesReturnStatuses.Received;
    public string Reason { get; set; } = "";
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    // سند بستانکاری پس از تأیید بررسی؛ مبلغ از ردیف‌های پذیرفته‌شده محاسبه
    // و اینجا عکس‌برداری می‌شود تا مانده‌ی مشتری از سند خوانده شود.
    public string? CreditNoteNumber { get; set; }
    public decimal CreditAmount { get; set; }
    public DateTime? InspectedAt { get; set; }
    // عکس‌برداری نام نمایشی بازرس؛ هویت واقعی در InspectedByUserId است و
    // از توکن می‌آید (فاز B). ثبت‌کننده‌ی مرجوعی در CreatedByUserId.
    public string? InspectedBy { get; set; }
    public int? InspectedByUserId { get; set; }
    public int? CreatedByUserId { get; set; }
    public string? InspectionNotes { get; set; }
    public string? ApproveIdempotencyKey { get; set; }

    public Customer? Customer { get; set; }
    public SalesOrder? SalesOrder { get; set; }
    public SalesInvoice? SalesInvoice { get; set; }
    public Warehouse? QuarantineWarehouse { get; set; }
    public DistributionTrip? DistributionTrip { get; set; }
    public TripStop? TripStop { get; set; }
    public Warehouse? VehicleWarehouse { get; set; }
    public List<SalesReturnLine> Lines { get; set; } = new();
}

public class SalesReturnLine
{
    public int Id { get; set; }
    public int SalesReturnId { get; set; }
    public int SalesOrderLineId { get; set; }
    public int ProductId { get; set; }
    // بچ برگشتی از بچ‌های تحویل‌شده‌ی همان ردیف (FEFO معکوسِ تحویل).
    public int StockBatchId { get; set; }
    public decimal Quantity { get; set; }
    // مقدار پذیرفته‌شده در بررسی؛ پیش از بررسی خالی است.
    public decimal? AcceptedQuantity { get; set; }
    // قیمت و سهم تخفیف/مالیات عکس‌برداری‌شده از ردیف سفارش برای بستانکاری.
    public decimal UnitPrice { get; set; }
    public decimal CreditAmount { get; set; }

    public SalesReturn? SalesReturn { get; set; }
    public SalesOrderLine? SalesOrderLine { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }
}

// دریافت وجه از مشتری؛ می‌تواند جزئی باشد و میان چند فاکتور تخصیص یابد.
// باقی‌مانده‌ی تخصیص‌نیافته پیش‌دریافت مشتری است و روی فاکتورهای بعدی
// اعمال می‌شود. سند برگشتی (Reversal) به‌جای حذف: دریافت اشتباه با دلیل
// برگشت می‌خورد و از همه‌ی محاسبه‌ها کنار می‌رود ولی در سابقه می‌ماند.
public class CustomerPayment
{
    public int Id { get; set; }
    public string PaymentNumber { get; set; } = "";
    public int CustomerId { get; set; }
    public decimal Amount { get; set; }
    // Cash | Card | Cheque | Transfer | Other
    public string Method { get; set; } = PaymentMethods.Cash;
    public DateTime PaymentDate { get; set; } = DateTime.UtcNow;
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    // حساب خزانه‌ی دریافت (فاز A مالی)؛ دریافت‌های پیش از خزانه‌داری
    // خالی‌اند و ردیف دفتر ندارند. دریافت تازه بدون انتخاب حساب روی
    // حساب پیش‌فرض می‌نشیند و ردیف دفتر مثبت می‌سازد.
    public int? TreasuryAccountId { get; set; }
    // وصول راننده در سفر توزیع (فاز B): مانده‌ی مشتری کم شده ولی وجه
    // نزد راننده است؛ تا تحویل به خزانه (فاز C) حساب و ردیف دفتر
    // ندارد و IsPendingTreasuryHandover روشن است.
    public int? DistributionTripId { get; set; }
    public int? DriverId { get; set; }
    public bool IsPendingTreasuryHandover { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public bool IsReversed { get; set; }
    public DateTime? ReversedAt { get; set; }
    public int? ReversedByUserId { get; set; }
    public string? ReversalReason { get; set; }
    public string? ReverseIdempotencyKey { get; set; }

    public Customer? Customer { get; set; }
    public TreasuryAccount? TreasuryAccount { get; set; }
    public DistributionTrip? DistributionTrip { get; set; }
    public Driver? Driver { get; set; }
    public List<PaymentAllocation> Allocations { get; set; } = new();
}

public class PaymentAllocation
{
    public int Id { get; set; }
    public int CustomerPaymentId { get; set; }
    public int SalesInvoiceId { get; set; }
    public decimal Amount { get; set; }

    public CustomerPayment? CustomerPayment { get; set; }
    public SalesInvoice? SalesInvoice { get; set; }
}

// اعمال بستانکاری مشتری روی یک فاکتور: پیش‌دریافت (دریافت تخصیص‌نیافته) یا
// بستانکاری مرجوعی تأییدشده. این سند پول تازه نیست؛ فقط مشخص می‌کند کدام
// بستانکاری کدام فاکتور را تسویه کرده تا وضعیت فاکتور دقیق باشد و مانده‌ی
// مشتری دوبار کم نشود (مانده از جمع اسناد اصلی محاسبه می‌شود).
public class CustomerCreditApplication
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    // Payment | SalesReturn
    public string SourceType { get; set; } = "";
    public int SourceId { get; set; }
    public int SalesInvoiceId { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Customer? Customer { get; set; }
    public SalesInvoice? SalesInvoice { get; set; }
}
