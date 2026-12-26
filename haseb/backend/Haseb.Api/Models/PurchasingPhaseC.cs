namespace Haseb.Api.Models;

// پرداخت به تأمین‌کننده، برگشت کالا به تأمین‌کننده و بستانکاری
// (فاز C خرید و تأمین‌کنندگان؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md بخش‌های ۲٫۵، ۲٫۶ و ۷).
// سند نهایی حذف نمی‌شود: پرداخت اشتباه با برگشت پرداخت و با دلیل اصلاح
// می‌شود و برگشت کالا پس از خروج از انبار حذف نمی‌شود. مانده‌ی
// تأمین‌کننده همیشه محاسبه‌ای است و هیچ ستون «مانده»ای دستی نگه داشته
// نمی‌شود: فاکتورهای نهایی − سندهای برگشتی فاکتور − بستانکاری برگشت‌های
// تأییدشده − پرداخت‌های برگشت‌نخورده. پیش‌پرداخت مصرف‌نشده جدا نشان
// داده می‌شود و روی فاکتورهای بعدی اعمال می‌شود.

// پرداخت به تأمین‌کننده با تخصیص به یک یا چند فاکتور خرید؛ باقی‌مانده‌ی
// تخصیص‌نیافته پیش‌پرداخت است و روی فاکتورهای بعدی اعمال می‌شود. پرداخت
// فاکتور دارای مغایرت تطبیق سه‌جانبه تأیید مدیر خرید/مالی (دسترسی
// purchase-invoices.match.approve) و دلیل می‌خواهد (سند طراحی بخش ۴).
public class SupplierPayment
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (SPAY-000001).
    public string PaymentNumber { get; set; } = "";
    public int SupplierId { get; set; }
    public decimal Amount { get; set; }
    // Cash | Card | Cheque | Transfer | Other (همان روش‌های دریافت مشتری)
    public string Method { get; set; } = PaymentMethods.Cash;
    public DateTime PaymentDate { get; set; } = DateTime.UtcNow;
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    // دلیل تأیید پرداخت فاکتور دارای مغایرت؛ فقط وقتی دست‌کم یک فاکتور
    // تخصیص‌یافته وضعیت تطبیق «دارای مغایرت» داشته باشد پر می‌شود.
    public string? VarianceApprovalReason { get; set; }
    // حساب خزانه‌ی پرداخت (فاز A مالی)؛ پرداخت‌های پیش از خزانه‌داری
    // خالی‌اند و ردیف دفتر ندارند. پرداخت تازه بدون انتخاب حساب روی
    // حساب پیش‌فرض می‌نشیند و ردیف دفتر منفی می‌سازد.
    public int? TreasuryAccountId { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    // برگشت پرداخت سند جدا با دلیل است، نه حذف؛ پرداخت برگشت‌خورده از
    // همه‌ی محاسبه‌های مانده و وضعیت فاکتور کنار می‌رود ولی در سابقه و
    // صورت‌حساب می‌ماند.
    public bool IsReversed { get; set; }
    public DateTime? ReversedAt { get; set; }
    public int? ReversedByUserId { get; set; }
    public string? ReversalReason { get; set; }
    public string? ReverseIdempotencyKey { get; set; }

    public Supplier? Supplier { get; set; }
    public TreasuryAccount? TreasuryAccount { get; set; }
    public List<SupplierPaymentAllocation> Allocations { get; set; } = new();
}

public class SupplierPaymentAllocation
{
    public int Id { get; set; }
    public int SupplierPaymentId { get; set; }
    public int PurchaseInvoiceId { get; set; }
    public decimal Amount { get; set; }

    public SupplierPayment? SupplierPayment { get; set; }
    public PurchaseInvoice? PurchaseInvoice { get; set; }
}

// اعمال بستانکاری تأمین‌کننده روی یک فاکتور خرید: پیش‌پرداخت (پرداخت
// تخصیص‌نیافته) یا بستانکاری برگشت تأییدشده. این سند پول تازه نیست؛ فقط
// مشخص می‌کند کدام بستانکاری کدام فاکتور را تسویه کرده تا وضعیت فاکتور
// دقیق باشد و مانده دوبار کم نشود (مانده از جمع اسناد اصلی محاسبه
// می‌شود). اگر منبع پرداخت برگشت بخورد، اعمالش در محاسبه‌ها نادیده
// گرفته می‌شود و مانده‌ی فاکتور برمی‌گردد.
public static class SupplierCreditSourceTypes
{
    public const string Payment = "Payment";
    public const string PurchaseReturn = "PurchaseReturn";
}

public class SupplierCreditApplication
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    // Payment | PurchaseReturn
    public string SourceType { get; set; } = "";
    public int SourceId { get; set; }
    public int PurchaseInvoiceId { get; set; }
    public decimal Amount { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    // ضدتکرار اعمال دستی بستانکاری؛ اعمال خودکار کلید ندارد.
    public string? IdempotencyKey { get; set; }

    public Supplier? Supplier { get; set; }
    public PurchaseInvoice? PurchaseInvoice { get; set; }
}

// وضعیت پرداخت فاکتور خرید؛ محاسبه‌ای از تخصیص پرداخت‌ها و اعمال
// بستانکاری‌ها، روی سند ذخیره نمی‌شود.
public static class PurchaseInvoicePaymentStatuses
{
    public const string Unpaid = "Unpaid";
    public const string PartiallyPaid = "PartiallyPaid";
    public const string Paid = "Paid";

    public static string Label(string value) => value switch
    {
        Paid => "تسویه‌شده",
        PartiallyPaid => "پرداخت جزئی",
        _ => "پرداخت‌نشده"
    };
}

public static class PurchaseReturnStatuses
{
    // کالا از انبار خارج شده ولی اثر مالی (بستانکاری) هنوز تأیید نشده است.
    public const string PendingApproval = "PendingApproval";
    // بستانکاری تأیید و روی مانده‌ی تأمین‌کننده اعمال شده است.
    public const string Approved = "Approved";
    // تأمین‌کننده/بازرسی بستانکاری را نپذیرفته؛ خروج انبار سر جایش است و
    // مانده تغییری نکرده است.
    public const string Rejected = "Rejected";

    public static string Label(string value) => value switch
    {
        Approved => "تأییدشده",
        Rejected => "ردشده",
        _ => "در انتظار تأیید"
    };
}

// منشأ مقدار برگشتی روی ردیف رسید: مقدار پذیرفته‌شده‌ی انبار اصلی/
// قرنطینه، یا مقدار ردشده‌ای که در رسید به قرنطینه رفته بود.
public static class PurchaseReturnSourceKinds
{
    public const string Accepted = "Accepted";
    public const string RejectedQuarantine = "RejectedQuarantine";

    public static bool IsValid(string? value) =>
        value is Accepted or RejectedQuarantine;

    public static string Label(string value) => value switch
    {
        RejectedQuarantine => "ردشده‌ی قرنطینه",
        _ => "پذیرفته‌شده"
    };
}

// برگشت کالا به تأمین‌کننده وصل به ردیف رسید و بچ اصلی، با دلیل الزامی.
// هنگام ثبت، کالا با گردش دفتر از انبار اصلی یا قرنطینه خارج می‌شود؛
// اثر مالی (بستانکاری) فقط پس از تأیید روی مانده می‌نشیند (سند طراحی
// بخش ۲٫۶). کالای منقضی از قرنطینه خارج می‌شود و هرگز به موجودی قابل
// فروش برنمی‌گردد.
public class PurchaseReturn
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (PRT-000001).
    public string ReturnNumber { get; set; } = "";
    public int SupplierId { get; set; }
    public string Status { get; set; } =
        PurchaseReturnStatuses.PendingApproval;
    public string Reason { get; set; } = "";
    public string? Notes { get; set; }
    // جمع بستانکاری ردیف‌ها با بهای عکس‌برداری‌شده‌ی رسید و نرخ مالیات
    // ردیف سفارش/فاکتور؛ هنگام ثبت محاسبه و عکس‌برداری می‌شود.
    public decimal TotalCreditAmount { get; set; }
    // بستانکاری تأییدشده؛ پیش از تأیید صفر است و فقط همین مقدار روی
    // مانده‌ی تأمین‌کننده اثر می‌گذارد.
    public decimal CreditAmount { get; set; }

    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public int? DecidedByUserId { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNotes { get; set; }
    public string? DecideIdempotencyKey { get; set; }

    public Supplier? Supplier { get; set; }
    public List<PurchaseReturnLine> Lines { get; set; } = new();
}

public class PurchaseReturnLine
{
    public int Id { get; set; }
    public int PurchaseReturnId { get; set; }
    // ردیف رسید مرجع؛ بچ، انبار و بهای برگشت از همان ردیف عکس‌برداری
    // می‌شود تا ردیابی بچ تا تأمین‌کننده کامل بماند.
    public int PurchaseReceiptLineId { get; set; }
    public int? PurchaseOrderLineId { get; set; }
    // ردیف فاکتور خرید اگر کالا قبلاً فاکتور شده باشد (اختیاری).
    public int? PurchaseInvoiceLineId { get; set; }
    public int ProductId { get; set; }
    // انبار مبدأ خروج (اصلی یا قرنطینه) و بچ خارج‌شده.
    public int WarehouseId { get; set; }
    public int? StockBatchId { get; set; }
    public string SourceKind { get; set; } =
        PurchaseReturnSourceKinds.Accepted;

    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal ConversionFactorToBase { get; set; } = 1;
    public decimal BaseQuantity { get; set; }
    // بهای واحد پایه و نرخ مالیات عکس‌برداری‌شده و بستانکاری همین ردیف.
    public decimal BaseUnitCost { get; set; }
    public decimal TaxRatePercent { get; set; }
    public decimal CreditAmount { get; set; }
    // گردش دفتر خروج کالا؛ به همین سند برگشت ارجاع می‌دهد.
    public int? StockMovementId { get; set; }
    public int SortOrder { get; set; }

    public PurchaseReturn? PurchaseReturn { get; set; }
    public PurchaseReceiptLine? PurchaseReceiptLine { get; set; }
    public PurchaseOrderLine? PurchaseOrderLine { get; set; }
    public PurchaseInvoiceLine? PurchaseInvoiceLine { get; set; }
    public Product? Product { get; set; }
    public Warehouse? Warehouse { get; set; }
    public StockBatch? StockBatch { get; set; }
}
