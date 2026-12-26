namespace Haseb.Api.Models;

// چک دریافتی و پرداختی (فاز B مالی؛ سند طراحی
// docs/design/finance-reports-fa.md بخش ۴). چک سند جدا از دفتر نقدی
// است: ثبت چک با دریافت/پرداخت، تخصیص آن سند روی فاکتورها را نگه
// می‌دارد (طلب/بدهی کم می‌شود) ولی هیچ ردیف دفتر نقدی ساخته نمی‌شود،
// چون پولی هنوز جابه‌جا نشده است. ردیف دفتر فقط هنگام وصول/پاس‌شدن
// چک روی حساب بانکی ساخته می‌شود و برگشت چک (Bounced) سند دریافت/
// پرداخت پیوست را برگشت می‌زند تا طلب/بدهی و تخصیص‌ها برگردند، بدون
// ردیف دفتر (پولی نیامده/نرفته بود). چک‌های پیش از فاز B موجودیت چک
// ندارند و رفتار فاز A آن‌ها (ردیف دفتر همان لحظه) دست نمی‌خورد.

public static class ChequeDirections
{
    // چک دریافتی از مشتری.
    public const string Received = "Received";
    // چک پرداختی صادرشده برای تأمین‌کننده.
    public const string Issued = "Issued";

    public static string Label(string value) => value switch
    {
        Issued => "پرداختی",
        _ => "دریافتی"
    };
}

public static class ChequeStatuses
{
    // دریافتی: نزد شرکت است و هنوز به بانک واگذار نشده.
    public const string Received = "Received";
    // دریافتی: به بانک واگذار شده و در جریان وصول است.
    public const string Deposited = "Deposited";
    // پرداختی: صادر و تحویل تأمین‌کننده شده، هنوز پاس نشده.
    public const string Issued = "Issued";
    // وصول/پاس‌شده: پول واقعاً جابه‌جا و ردیف دفتر ساخته شده است.
    public const string Cleared = "Cleared";
    // برگشتی: بانک پرداخت نکرد؛ سند پیوست برگشت خورده و طلب/بدهی
    // برگشته است.
    public const string Bounced = "Bounced";
    // چک وصول‌شده‌ای که سند دریافت/پرداختش بعداً با دلیل برگشت خورده
    // است (ردیف معکوس دفتر ساخته شده)؛ خود چک دیگر فعال نیست.
    public const string Reversed = "Reversed";

    public static string Label(string value) => value switch
    {
        Deposited => "واگذار به بانک (در جریان وصول)",
        Issued => "صادرشده",
        Cleared => "وصول/پاس‌شده",
        Bounced => "برگشتی",
        Reversed => "برگشت‌خورده",
        _ => "دریافت‌شده"
    };

    // چک فعال هنوز تکلیفش روشن نیست و در فهرست سررسید چک‌ها می‌آید.
    public static bool IsOpen(string value) =>
        value is Received or Deposited or Issued;
}

// یک برگ چک وصل به سند دریافت مشتری یا پرداخت تأمین‌کننده. مبلغ از
// سند پیوست عکس‌برداری می‌شود و همیشه برابر مبلغ همان سند است؛ چک
// جزئیِ بخشی از یک سند در این فاز ساخته نمی‌شود (یک سند = یک چک).
public class Cheque
{
    public int Id { get; set; }
    // Received | Issued
    public string Direction { get; set; } = ChequeDirections.Received;
    // Received | Deposited | Issued | Cleared | Bounced | Reversed
    public string Status { get; set; } = ChequeStatuses.Received;
    public string ChequeNumber { get; set; } = "";
    // بانک صادرکننده‌ی چک دریافتی / بانک حساب چک پرداختی.
    public string BankName { get; set; } = "";
    // سررسید چک (تاریخ، بدون ساعت؛ نمایش جلالی در رابط کاربری).
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public string? Notes { get; set; }

    // طرف حساب و سند پیوست؛ دقیقاً یکی از دو سمت پر است.
    public int? CustomerId { get; set; }
    public int? SupplierId { get; set; }
    public int? CustomerPaymentId { get; set; }
    public int? SupplierPaymentId { get; set; }

    // حساب خزانه‌ای که چک به آن واگذار/از آن پاس می‌شود؛ هنگام
    // واگذاری یا وصول تعیین و روی چک عکس‌برداری می‌شود.
    public int? TreasuryAccountId { get; set; }
    // ردیف دفتر ساخته‌شده هنگام وصول/پاس‌شدن.
    public int? FinancialEntryId { get; set; }

    public DateTime? DepositedAt { get; set; }
    public int? DepositedByUserId { get; set; }
    public DateTime? ClearedAt { get; set; }
    public int? ClearedByUserId { get; set; }
    public DateTime? BouncedAt { get; set; }
    public int? BouncedByUserId { get; set; }
    public string? BounceReason { get; set; }

    // ضدتکرار هر گذار جدا نگه داشته می‌شود تا ارسال دوباره‌ی همان
    // درخواست همان نتیجه را برگرداند و گذار دوم ساخته نشود.
    public string? DepositIdempotencyKey { get; set; }
    public string? ClearIdempotencyKey { get; set; }
    public string? BounceIdempotencyKey { get; set; }

    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Customer? Customer { get; set; }
    public Supplier? Supplier { get; set; }
    public CustomerPayment? CustomerPayment { get; set; }
    public SupplierPayment? SupplierPayment { get; set; }
    public TreasuryAccount? TreasuryAccount { get; set; }
}
