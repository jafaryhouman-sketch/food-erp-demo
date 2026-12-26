namespace Haseb.Api.Models;

// رسید خرید و فاکتور خرید (فاز B خرید و تأمین‌کنندگان؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md بخش‌های ۲٫۳، ۲٫۴ و ۴). در این فاز
// رسید و فاکتور هر دو هنگام ثبت نهایی می‌شوند؛ سند نهایی حذف و ویرایش
// نمی‌شود و اصلاح فاکتور فقط با سند برگشتی (بستانکاری) انجام می‌شود.
// پرداخت به تأمین‌کننده و برگشت کالا به تأمین‌کننده فاز C است.

public static class RejectedDispositions
{
    // مقداری رد نشده است.
    public const string None = "None";
    // مقدار ردشده اصلاً وارد انبار نشده و به تأمین‌کننده برگشته است.
    public const string NotReceived = "NotReceived";
    // مقدار ردشده با دلیل وارد قرنطینه شده تا تعیین‌تکلیف شود؛ هرگز
    // بی‌صدا وارد موجودی اصلی نمی‌شود و مقدار دریافتی سفارش را پر نمی‌کند.
    public const string Quarantine = "Quarantine";

    public static bool IsValid(string? value) =>
        value is None or NotReceived or Quarantine;

    public static string Label(string value) => value switch
    {
        NotReceived => "رد و تحویل گرفته نشد",
        Quarantine => "رد و به قرنطینه رفت",
        _ => "بدون رد"
    };
}

// سند رسید خرید: ورود واقعی کالا وصل به سفارش خرید تأییدشده، یا بدون
// سفارش فقط با دسترسی ویژه و دلیل. رسید جزئی پشتیبانی می‌شود و وضعیت
// سفارش از مقدار دریافتی ردیف‌ها بازمحاسبه می‌شود.
public class PurchaseReceipt
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (GR-000001).
    public string ReceiptNumber { get; set; } = "";
    // خالی یعنی رسید بدون سفارش (فقط با دسترسی purchase-receipts.without-order
    // و دلیل الزامی).
    public int? PurchaseOrderId { get; set; }
    public int SupplierId { get; set; }
    // انبار مقصد پیش‌فرض رسید (انبار اصلی سفارش)؛ هر ردیف می‌تواند مقصد
    // خودش را داشته باشد (مثلاً قرنطینه برای کالای منقضی).
    public int WarehouseId { get; set; }
    public DateOnly ReceiptDate { get; set; }
    public string? Notes { get; set; }
    // بیش‌دریافت (دریافت بیشتر از سفارش) فقط با دسترسی
    // purchase-orders.over-receive و دلیل ثبت می‌شود و ممیزی می‌شود.
    public bool IsOverReceipt { get; set; }
    public string? OverReceiptReason { get; set; }
    public string? WithoutOrderReason { get; set; }

    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    // ضد تکرار ساخت؛ تکرار با همان کلید همان رسید قبلی را برمی‌گرداند و
    // موجودی را دوباره زیاد نمی‌کند.
    public string? IdempotencyKey { get; set; }

    public PurchaseOrder? PurchaseOrder { get; set; }
    public Supplier? Supplier { get; set; }
    public Warehouse? Warehouse { get; set; }
    public List<PurchaseReceiptLine> Lines { get; set; } = new();
}

public class PurchaseReceiptLine
{
    public int Id { get; set; }
    public int PurchaseReceiptId { get; set; }
    // ردیف سفارش خرید؛ در رسید بدون سفارش خالی است.
    public int? PurchaseOrderLineId { get; set; }
    public int ProductId { get; set; }

    // مقدار پذیرفته‌شده با واحد واردشده و تبدیل عکس‌برداری‌شده به واحد
    // پایه؛ BaseQuantity همان مقداری است که وارد موجودی و مقدار دریافتی
    // ردیف سفارش می‌شود.
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal ConversionFactorToBase { get; set; } = 1;
    public decimal BaseQuantity { get; set; }

    // تفکیک صریح پذیرفته/ردشده: مقدار ردشده یا تحویل گرفته نشده یا با
    // دلیل به قرنطینه رفته است؛ در هر دو حال مقدار دریافتی سفارش را پر
    // نمی‌کند تا تأمین‌کننده همچنان بدهکار تحویل سالم بماند.
    public decimal RejectedQuantity { get; set; }
    public decimal RejectedBaseQuantity { get; set; }
    public string RejectedDisposition { get; set; } = RejectedDispositions.None;
    public string? RejectionReason { get; set; }
    public int? QuarantineWarehouseId { get; set; }

    // انبار مقصد مقدار پذیرفته‌شده (اصلی یا قرنطینه برای کالای منقضی/
    // آسیب‌دیده با دلیل) و بچ ساخته‌شده/بازیابی‌شده.
    public int WarehouseId { get; set; }
    public int? StockBatchId { get; set; }
    public string? BatchCode { get; set; }
    public DateOnly? ProductionDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }

    // بهای واقعی هر واحد واردشده و واحد پایه؛ پیش‌فرض از سفارش می‌آید و
    // اصلاح آن مغایرت بهای ردیف را ثبت می‌کند تا بی‌صدا روی سفارش نوشته
    // نشود.
    public decimal UnitCost { get; set; }
    public decimal BaseUnitCost { get; set; }
    public decimal OrderedBaseUnitCost { get; set; }
    public decimal CostVarianceAmount { get; set; }

    // گردش دفتر انبار مقدار پذیرفته‌شده و (در صورت قرنطینه‌ی مقدار
    // ردشده) گردش آن؛ هر دو به همین سند ارجاع می‌دهند.
    public int? StockMovementId { get; set; }
    public int? RejectedStockMovementId { get; set; }
    public int SortOrder { get; set; }

    public PurchaseReceipt? PurchaseReceipt { get; set; }
    public PurchaseOrderLine? PurchaseOrderLine { get; set; }
    public Product? Product { get; set; }
    public Warehouse? Warehouse { get; set; }
    public StockBatch? StockBatch { get; set; }
}

public static class PurchaseInvoiceDocumentTypes
{
    public const string Invoice = "Invoice";
    // سند برگشتی/بستانکاری تأمین‌کننده؛ اصلاح فاکتور نهایی فقط با این سند
    // انجام می‌شود، نه حذف یا ویرایش فاکتور.
    public const string CreditNote = "CreditNote";

    public static string Label(string value) => value switch
    {
        CreditNote => "سند برگشتی (بستانکاری)",
        _ => "فاکتور خرید"
    };
}

public static class PurchaseInvoiceStatuses
{
    public const string Finalized = "Finalized";
    // فاکتوری که سند برگشتی برایش ثبت شده؛ سند اصلی می‌ماند و مانده‌ی
    // تأمین‌کننده از جمع علامت‌دار اسناد نهایی محاسبه می‌شود.
    public const string Reversed = "Reversed";

    public static string Label(string value) => value switch
    {
        Reversed => "برگشت‌خورده",
        _ => "نهایی"
    };
}

public static class PurchaseInvoiceMatchStatuses
{
    // مقدار و بهای فاکتور با سفارش و رسید در تلرانس می‌خواند.
    public const string Matched = "Matched";
    // بخشی از مقدار دریافتی هنوز فاکتور نشده ولی مغایرتی نیست.
    public const string Partial = "Partial";
    // مغایرت مقدار یا بهای بیرون از تلرانس؛ پرداخت (فاز C) تأیید می‌خواهد.
    public const string Variance = "Variance";

    public static string Label(string value) => value switch
    {
        Partial => "تطبیق جزئی",
        Variance => "دارای مغایرت",
        _ => "تطبیق‌شده"
    };
}

// فاکتور تأمین‌کننده وصل به ردیف‌های رسید (و از آن راه به سفارش خرید).
// هنگام ثبت نهایی می‌شود؛ شماره‌ی فاکتور نزد تأمین‌کننده برای هر
// تأمین‌کننده یکتاست و تکرارش رد می‌شود.
public class PurchaseInvoice
{
    public int Id { get; set; }
    // شماره‌ی داخلی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (PI-000001).
    public string InvoiceNumber { get; set; } = "";
    public string DocumentType { get; set; } = PurchaseInvoiceDocumentTypes.Invoice;
    public int SupplierId { get; set; }
    // سفارش خرید مرجع وقتی همه‌ی ردیف‌ها از یک سفارش‌اند؛ برای رسید بدون
    // سفارش خالی می‌ماند.
    public int? PurchaseOrderId { get; set; }
    // شماره‌ی فاکتور نزد تأمین‌کننده؛ در هر تأمین‌کننده یکتا (فقط اسناد
    // فاکتور؛ سند برگشتی همان شماره را نگه می‌دارد).
    public string SupplierInvoiceNumber { get; set; } = "";
    public DateOnly IssueDate { get; set; }
    // سررسید از مهلت پرداخت عکس‌برداری‌شده‌ی سفارش (یا تأمین‌کننده برای
    // رسید بدون سفارش) محاسبه و روی سند عکس‌برداری می‌شود.
    public DateOnly DueDate { get; set; }
    public int PaymentTermsDays { get; set; }
    public string Status { get; set; } = PurchaseInvoiceStatuses.Finalized;
    public string MatchStatus { get; set; } = PurchaseInvoiceMatchStatuses.Matched;
    // تلرانس مغایرت بهای اعمال‌شده (درصد) از تنظیمات
    // Purchasing:InvoicePriceTolerancePercent در لحظه‌ی ثبت عکس‌برداری
    // می‌شود تا تغییر بعدی تنظیمات، وضعیت تطبیق سند قبلی را عوض نکند.
    public decimal PriceTolerancePercent { get; set; }
    // استثنای مقدار فاکتور بیشتر از دریافتی فقط با دسترسی
    // purchase-invoices.match.approve و دلیل ثبت و ممیزی می‌شود.
    public string? MatchExceptionReason { get; set; }
    public string? Notes { get; set; }

    // جمع‌ها همیشه سمت سرور از ردیف‌ها محاسبه می‌شوند (همان قاعده‌ی
    // گردکردن سفارش خرید)؛ عدد ارسالی کلاینت برای جمع‌ها نادیده گرفته
    // می‌شود.
    public decimal Subtotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }

    // سند برگشتی به فاکتور اصلی ارجاع می‌دهد و دلیلش الزامی است.
    public int? ReversalOfInvoiceId { get; set; }
    public string? ReversalReason { get; set; }
    public string? ReverseIdempotencyKey { get; set; }

    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public Supplier? Supplier { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public PurchaseInvoice? ReversalOfInvoice { get; set; }
    public List<PurchaseInvoiceLine> Lines { get; set; } = new();
}

public class PurchaseInvoiceLine
{
    public int Id { get; set; }
    public int PurchaseInvoiceId { get; set; }
    // ردیف رسید مرجع تطبیق سه‌جانبه؛ ردیف سفارش از همان راه مشخص است.
    public int? PurchaseReceiptLineId { get; set; }
    public int? PurchaseOrderLineId { get; set; }
    public int ProductId { get; set; }

    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal ConversionFactorToBase { get; set; } = 1;
    public decimal BaseQuantity { get; set; }
    // بهای صورت‌حساب‌شده‌ی هر واحد واردشده و واحد پایه.
    public decimal UnitCost { get; set; }
    public decimal BaseUnitCost { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }

    public decimal LineSubtotal { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal LineTaxAmount { get; set; }
    public decimal LineTotal { get; set; }

    // عکس‌برداری تطبیق سه‌جانبه در لحظه‌ی نهایی‌شدن: مقدار سفارش، مقدار
    // دریافتی تجمعی ردیف سفارش، مقدار فاکتورشده‌ی تجمعی با احتساب همین
    // سند و مغایرت‌ها. نمایش زنده‌ی تطبیق از اسناد دوباره محاسبه می‌شود.
    public decimal OrderedBaseQuantity { get; set; }
    public decimal ReceivedBaseQuantity { get; set; }
    public decimal InvoicedBaseQuantity { get; set; }
    public decimal QuantityVariance { get; set; }
    public decimal OrderedBaseUnitCost { get; set; }
    public decimal UnitCostVariancePercent { get; set; }
    public bool HasVariance { get; set; }
    public int SortOrder { get; set; }

    public PurchaseInvoice? PurchaseInvoice { get; set; }
    public PurchaseReceiptLine? PurchaseReceiptLine { get; set; }
    public PurchaseOrderLine? PurchaseOrderLine { get; set; }
    public Product? Product { get; set; }
}
