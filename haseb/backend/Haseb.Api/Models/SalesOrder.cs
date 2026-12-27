namespace Haseb.Api.Models;

// سفارش فروش (فاز B چرخه‌ی مشتری و سفارش؛ سند طراحی
// docs/design/customer-order-cycle-fa.md بخش ۳). قیمت، تخفیف و نرخ مالیات در
// ردیف عکس‌برداری می‌شوند تا تغییر بعدی لیست قیمت یا قانون، سفارش را عوض
// نکند. بارگیری/تحویل/فاکتور در فاز C روی همین وضعیت‌ها سوار می‌شوند.

public static class SalesOrderStatuses
{
    public const string Draft = "Draft";
    public const string Confirmed = "Confirmed";
    // رزروشده و آماده‌ی بارگیری.
    public const string Reserved = "Reserved";
    public const string Loaded = "Loaded";
    public const string PartiallyDelivered = "PartiallyDelivered";
    public const string Delivered = "Delivered";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    public static bool IsValid(string? status) => status is Draft or Confirmed
        or Reserved or Loaded or PartiallyDelivered or Delivered or Completed
        or Cancelled;

    public static string Label(string status) => status switch
    {
        Draft => "پیش‌نویس",
        Confirmed => "تأییدشده (بدون رزرو)",
        Reserved => "رزروشده / آماده‌ی بارگیری",
        Loaded => "بارگیری‌شده",
        PartiallyDelivered => "تحویل جزئی",
        Delivered => "تحویل‌شده",
        Completed => "تکمیل‌شده",
        Cancelled => "لغوشده",
        _ => status
    };

    // گذارهای مجاز هر وضعیت؛ پیام خطای گذار نامعتبر از همین ساخته می‌شود.
    public static string[] AllowedTransitions(string status) => status switch
    {
        Draft => new[] { Confirmed, Cancelled },
        Confirmed => new[] { Reserved, Cancelled },
        Reserved => new[] { Loaded, Cancelled },
        Loaded => new[] { PartiallyDelivered, Delivered, Completed },
        PartiallyDelivered => new[] { Loaded, Delivered, Completed },
        Delivered => new[] { Completed },
        _ => Array.Empty<string>()
    };
}

public class SalesOrder
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (SO-000001).
    public string OrderNumber { get; set; } = "";
    public int CustomerId { get; set; }
    // انبار مبدأ سفارش؛ رزرو روی همین انبار ثبت می‌شود.
    public int WarehouseId { get; set; }
    public string Status { get; set; } = SalesOrderStatuses.Draft;
    public string? Notes { get; set; }

    // تخفیف کل سفارش: درصد یا مبلغ (مبلغِ مثبت بر درصد مقدم است)؛ هر دو
    // عکس‌برداری می‌شوند و مبلغ نهایی در OrderDiscountTotal می‌نشیند.
    public decimal OrderDiscountPercent { get; set; }
    public decimal OrderDiscountAmount { get; set; }
    // نرخ مالیات اعمال‌شده (درصد) از تنظیمات Sales:TaxRatePercent در لحظه‌ی
    // ساخت/ویرایش پیش‌نویس عکس‌برداری می‌شود.
    public decimal TaxRatePercent { get; set; }

    // جمع‌ها همیشه سمت سرور از ردیف‌ها محاسبه می‌شوند (گردکردن نیم‌به‌بالا،
    // دو رقم اعشار در سطح ردیف؛ جمع سند = جمع ردیف‌ها).
    public decimal Subtotal { get; set; }
    public decimal LineDiscountTotal { get; set; }
    public decimal OrderDiscountTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }

    // تأیید عبور از سقف اعتبار یا سقف تخفیف (فاز B احراز هویت): هویت
    // تأییدکننده از توکن گرفته می‌شود، نه از بدنه‌ی درخواست؛ ApprovedBy
    // فقط عکس‌برداری نام نمایشی همان کاربر است.
    public bool CreditApproved { get; set; }
    public string? CreditApprovalReason { get; set; }
    public int? CreditApprovedByUserId { get; set; }
    public bool DiscountApproved { get; set; }
    public string? DiscountApprovalReason { get; set; }
    public int? DiscountApprovedByUserId { get; set; }
    public string? ApprovedBy { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    // سازنده و تأییدکننده‌ی سفارش برای تفکیک وظایف و ممیزی.
    public int? CreatedByUserId { get; set; }
    public int? ConfirmedByUserId { get; set; }

    // رزرو موجودی وصل به سفارش (همان StockReservation موجود، نه مدل موازی).
    public int? ReservationId { get; set; }
    // رزرو منقضی/آزاد شده یا کمبود موجودی: سفارش تأییدشده نیازمند رزرو مجدد است.
    public bool NeedsReReservation { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ConfirmedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    // تکمیل عملیاتی (فاز C): تحویل کامل، یا تحویل جزئی با لغو باقی‌مانده با دلیل.
    public DateTime? CompletedAt { get; set; }
    public string? CompletionReason { get; set; }
    public string? CompleteIdempotencyKey { get; set; }

    // ضد تکرار ساخت و عملیات؛ تکرار با همان کلید سند قبلی را برمی‌گرداند.
    public string? IdempotencyKey { get; set; }
    public string? ConfirmIdempotencyKey { get; set; }
    public string? CancelIdempotencyKey { get; set; }

    public Customer? Customer { get; set; }
    public Warehouse? Warehouse { get; set; }
    public StockReservation? Reservation { get; set; }
    public List<SalesOrderLine> Lines { get; set; } = new();
}

public class SalesOrderLine
{
    public int Id { get; set; }
    public int SalesOrderId { get; set; }
    public int ProductId { get; set; }
    // مقدار و واحد واردشده توسط کاربر؛ BaseQuantity همان مقدار در واحد پایه است
    // و قیمت واحد هم به‌ازای واحد پایه عکس‌برداری می‌شود.
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal BaseQuantity { get; set; }
    public decimal UnitPrice { get; set; }
    // قیمت مصوب (لیست قیمت مشتری/پیش‌فرض/پایه) در لحظه‌ی ساخت ردیف؛
    // قیمت دستی پایین‌تر از این، استثنای قیمتی است و تأیید تخفیف با
    // دلیل می‌خواهد. ردیف‌های قدیمی صفرند (نامعلوم).
    public decimal ApprovedUnitPrice { get; set; }
    // منبع قیمت: CustomerPriceList | DefaultPriceList | BasePrice | ManualOverride
    public string PriceSource { get; set; } = "";
    public int? PriceListId { get; set; }
    public bool IsPriceOverridden { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }

    // مبالغ ردیف (سرور محاسبه می‌کند): جمع خام، تخفیف ردیف، سهم تخفیف کل
    // سفارش، مالیات و جمع نهایی ردیف.
    public decimal LineSubtotal { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal OrderDiscountAllocated { get; set; }
    public decimal LineTaxAmount { get; set; }
    public decimal LineTotal { get; set; }

    // بارگیری/تحویل جزئی و مرجوعی (فاز C)؛ همه در واحد پایه‌اند.
    public decimal LoadedQuantity { get; set; }
    public decimal DeliveredQuantity { get; set; }
    public decimal ReturnedQuantity { get; set; }
    // باقی‌مانده‌ای که هنگام تکمیل سفارش با دلیل لغو شد تا ردیف تعیین‌تکلیف شود.
    public decimal RemainingCancelledQuantity { get; set; }
    public int SortOrder { get; set; }

    public SalesOrder? SalesOrder { get; set; }
    public Product? Product { get; set; }
}
