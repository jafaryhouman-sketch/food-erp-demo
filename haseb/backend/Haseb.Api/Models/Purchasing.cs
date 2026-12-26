namespace Haseb.Api.Models;

// تأمین‌کننده و سفارش خرید (فاز A خرید و تأمین‌کنندگان؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md). رسید خرید در فاز B و فاکتور/
// پرداخت/مانده در فاز C روی همین مدل سوار می‌شوند. قاعده‌ی قطعی: سفارش
// خرید به‌تنهایی هرگز موجودی را زیاد نمی‌کند؛ فقط رسید معتبر فاز B.

public class Supplier
{
    public int Id { get; set; }
    // چندشعبه‌پذیر از روز اول؛ رابط فعلاً شعبه‌ی پیش‌فرض را نشان می‌دهد.
    public int BranchId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ContactName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    // شناسه‌ی مالیاتی و کد اقتصادی؛ اختیاری تا تأمین‌کننده‌ی کوچک هم ثبت شود.
    public string? TaxId { get; set; }
    public string? EconomicCode { get; set; }
    // مهلت پرداخت پیش‌فرض (روز)؛ در سفارش خرید عکس‌برداری می‌شود.
    public int PaymentTermsDays { get; set; } = 30;
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    // ساخت تأمین‌کننده ضد تکرار است؛ تکرار با همان کلید، قبلی را برمی‌گرداند.
    public string? IdempotencyKey { get; set; }

    public Branch? Branch { get; set; }
}

public static class PurchaseOrderStatuses
{
    public const string Draft = "Draft";
    public const string Confirmed = "Confirmed";
    // رسید جزئی/کامل در فاز B این دو وضعیت را از مقدار دریافتی می‌سازد.
    public const string PartiallyReceived = "PartiallyReceived";
    public const string Received = "Received";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    public static bool IsValid(string? status) => status is Draft or Confirmed
        or PartiallyReceived or Received or Completed or Cancelled;

    public static string Label(string status) => status switch
    {
        Draft => "پیش‌نویس",
        Confirmed => "تأییدشده (در انتظار رسید)",
        PartiallyReceived => "رسید جزئی",
        Received => "رسید کامل",
        Completed => "تکمیل‌شده",
        Cancelled => "لغوشده",
        _ => status
    };

    // گذارهای مجاز هر وضعیت؛ پیام خطای گذار نامعتبر از همین ساخته می‌شود.
    // لغو فقط پیش از هر رسید است؛ پس از رسید جزئی، بستن باقی‌مانده با دلیل
    // سفارش را تکمیل می‌کند (سند طراحی بخش ۳).
    public static string[] AllowedTransitions(string status) => status switch
    {
        Draft => new[] { Confirmed, Cancelled },
        Confirmed => new[] { PartiallyReceived, Received, Cancelled },
        PartiallyReceived => new[] { Received, Completed },
        Received => new[] { Completed },
        _ => Array.Empty<string>()
    };
}

public class PurchaseOrder
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (PO-000001).
    public string OrderNumber { get; set; } = "";
    public int SupplierId { get; set; }
    // انبار مقصد رسید آینده؛ فقط انبار اصلی فعال.
    public int WarehouseId { get; set; }
    public string Status { get; set; } = PurchaseOrderStatuses.Draft;
    public DateOnly? ExpectedDeliveryDate { get; set; }
    public string? Notes { get; set; }

    // تخفیف کل سفارش: درصد یا مبلغ (مبلغِ مثبت بر درصد مقدم است)؛ هر دو
    // عکس‌برداری می‌شوند و مبلغ نهایی در OrderDiscountTotal می‌نشیند.
    public decimal OrderDiscountPercent { get; set; }
    public decimal OrderDiscountAmount { get; set; }
    // نرخ مالیات اعمال‌شده (درصد) از تنظیمات Purchasing:TaxRatePercent در
    // لحظه‌ی ساخت/ویرایش پیش‌نویس عکس‌برداری می‌شود.
    public decimal TaxRatePercent { get; set; }
    // مهلت پرداخت تأمین‌کننده در لحظه‌ی ساخت/ویرایش پیش‌نویس عکس‌برداری
    // می‌شود تا سررسید فاکتور خرید (فاز C) از سند خوانده شود، نه از
    // اطلاعات روز تأمین‌کننده.
    public int PaymentTermsDays { get; set; }

    // جمع‌ها همیشه سمت سرور از ردیف‌ها محاسبه می‌شوند (گردکردن نیم‌به‌بالا،
    // دو رقم اعشار در سطح ردیف؛ جمع سند = جمع ردیف‌ها).
    public decimal Subtotal { get; set; }
    public decimal LineDiscountTotal { get; set; }
    public decimal OrderDiscountTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }

    // سازنده و اقدام‌کننده‌های چرخه‌ی عمر برای تفکیک وظایف و ممیزی؛ هویت
    // از توکن گرفته می‌شود، نه از بدنه‌ی درخواست.
    public int? CreatedByUserId { get; set; }
    public int? ConfirmedByUserId { get; set; }
    public int? CancelledByUserId { get; set; }
    public int? CompletedByUserId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ConfirmedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    // تکمیل: رسید کامل، یا بستن باقی‌مانده‌ی سفارش نیمه‌دریافت با دلیل.
    public DateTime? CompletedAt { get; set; }
    public string? CompletionReason { get; set; }

    // ضد تکرار ساخت و عملیات؛ تکرار با همان کلید سند قبلی را برمی‌گرداند.
    public string? IdempotencyKey { get; set; }
    public string? ConfirmIdempotencyKey { get; set; }
    public string? CancelIdempotencyKey { get; set; }
    public string? CompleteIdempotencyKey { get; set; }

    public Supplier? Supplier { get; set; }
    public Warehouse? Warehouse { get; set; }
    public List<PurchaseOrderLine> Lines { get; set; } = new();
}

public class PurchaseOrderLine
{
    public int Id { get; set; }
    public int PurchaseOrderId { get; set; }
    public int ProductId { get; set; }
    // مقدار و واحد واردشده توسط کاربر (مثلاً ۱۰ کارتن)؛ BaseQuantity همان
    // مقدار در واحد پایه است و ضریب تبدیل هم عکس‌برداری می‌شود تا تغییر
    // بعدی تبدیل واحد، سند را عوض نکند.
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal ConversionFactorToBase { get; set; } = 1;
    public decimal BaseQuantity { get; set; }
    // بهای خرید هر واحد واردشده (مثلاً بهای هر کارتن)؛ جمع خام ردیف
    // Quantity × UnitCost است. BaseUnitCost بهای هر واحد پایه برای بچ و
    // ارزش‌گذاری فاز B است.
    public decimal UnitCost { get; set; }
    public decimal BaseUnitCost { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }

    // مبالغ ردیف (سرور محاسبه می‌کند): جمع خام، تخفیف ردیف، سهم تخفیف کل
    // سفارش، مالیات و جمع نهایی ردیف.
    public decimal LineSubtotal { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal OrderDiscountAllocated { get; set; }
    public decimal LineTaxAmount { get; set; }
    public decimal LineTotal { get; set; }

    // مقدار دریافتی در واحد پایه؛ فاز B با هر رسید پر می‌کند و وضعیت سفارش
    // از روی آن ساخته می‌شود.
    public decimal ReceivedQuantity { get; set; }
    // باقی‌مانده‌ای که هنگام بستن سفارش نیمه‌دریافت با دلیل لغو شد تا ردیف
    // تعیین‌تکلیف شود.
    public decimal RemainingCancelledQuantity { get; set; }
    public int SortOrder { get; set; }

    public PurchaseOrder? PurchaseOrder { get; set; }
    public Product? Product { get; set; }
}
