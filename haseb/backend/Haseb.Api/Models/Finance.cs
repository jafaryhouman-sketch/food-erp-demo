namespace Haseb.Api.Models;

// خزانه‌داری و دفتر اسناد مالی (فاز A مالی و گزارش‌ها؛ سند طراحی
// docs/design/finance-reports-fa.md). حسابداری دوبل کامل عمداً ساخته
// نمی‌شود: هر جابه‌جایی واقعی پول یک سند و ردیف دفتر فقط‌افزودنی
// می‌سازد و مدل (نوع سند، ارجاع مبدأ، طرف حساب، دسته‌بندی) طوری است که
// ژورنال آینده روی همین اسناد سوار شود. مانده‌ی حساب هیچ ستون دستی
// ندارد؛ همیشه جمع ردیف‌های دفتر همان حساب است و اصلاح سند نهایی فقط
// با سند برگشتی است، نه ویرایش یا حذف.

public static class TreasuryAccountTypes
{
    public const string Cash = "Cash";
    public const string Bank = "Bank";

    public static bool IsValid(string? value) => value is Cash or Bank;

    public static string Label(string value) => value switch
    {
        Bank => "بانک",
        _ => "صندوق"
    };
}

// حساب صندوق یا بانک شرکت. شناسه‌های بانکی اختیاری‌اند و در پاسخ API و
// رابط کاربری ماسک‌شده نشان داده می‌شوند. دقیقاً یک حساب فعال پیش‌فرض
// است و دریافت/پرداخت بدون انتخاب حساب روی آن می‌نشیند. حذف فیزیکی
// ندارد؛ حساب بی‌استفاده غیرفعال می‌شود و مانده و سابقه‌اش می‌ماند.
public class TreasuryAccount
{
    public int Id { get; set; }
    // شعبه‌ی مالک حساب؛ کاربر شعبه‌دار فقط حساب شعبه‌ی خودش را می‌بیند.
    public int BranchId { get; set; }
    // کد یکتای حساب؛ پس از ساخت تغییر نمی‌کند.
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    // Cash | Bank؛ پس از ساخت تغییر نمی‌کند.
    public string Type { get; set; } = TreasuryAccountTypes.Cash;
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    public string? Iban { get; set; }
    public string? CardNumber { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; }
    // اجازه‌ی منفی‌شدن مانده (مثلاً اضافه‌برداشت بانکی)؛ پیش‌فرض خاموش
    // است و هزینه/انتقال/پرداختِ منفی‌کننده با ۴۰۹ رد می‌شود.
    public bool AllowNegativeBalance { get; set; }
    public string? Notes { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }
    public Branch? Branch { get; set; }
}

public static class FinanceCategoryKinds
{
    public const string Expense = "Expense";
    public const string Income = "Income";

    public static bool IsValid(string? value) => value is Expense or Income;

    public static string Label(string value) => value switch
    {
        Income => "درآمد",
        _ => "هزینه"
    };
}

// دسته‌بندی هزینه/درآمد؛ همان «حساب مقابل» آینده‌ی ژورنال است. نام در
// هر نوع یکتاست و دسته‌ی غیرفعال در سند تازه انتخاب نمی‌شود ولی روی
// اسناد قبلی می‌ماند.
public class FinanceCategory
{
    public int Id { get; set; }
    // Expense | Income
    public string Kind { get; set; } = FinanceCategoryKinds.Expense;
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    // دسته‌ی پایه‌ی ساخته‌شده با مهاجرت؛ غیرفعال می‌شود ولی حذف نمی‌شود.
    public bool IsSystem { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }
}

public static class FinancialDocumentTypes
{
    public const string Opening = "Opening";
    public const string Expense = "Expense";
    public const string Income = "Income";
    public const string Transfer = "Transfer";
    public const string Reversal = "Reversal";

    public static string Label(string value) => value switch
    {
        Opening => "افتتاحیه",
        Expense => "هزینه",
        Income => "درآمد متفرقه",
        Transfer => "انتقال بین حساب‌ها",
        Reversal => "سند برگشتی",
        _ => value
    };

    public static string NumberPrefix(string value) => value switch
    {
        Opening => "OPN",
        Expense => "EXP",
        Income => "INC",
        Transfer => "TRF",
        Reversal => "REV",
        _ => "FIN"
    };
}

public static class FinancialDocumentStatuses
{
    public const string Finalized = "Finalized";
    public const string Reversed = "Reversed";

    public static string Label(string value) => value switch
    {
        Reversed => "برگشت‌خورده",
        _ => "نهایی"
    };
}

// سند مالی داخلی خزانه: افتتاحیه، هزینه، درآمد متفرقه، انتقال بین
// حساب‌ها و سند برگشتی. دریافت مشتری و پرداخت تأمین‌کننده سند خودشان
// را دارند و فقط ردیف دفتر می‌سازند. سند نهایی ویرایش و حذف نمی‌شود؛
// اصلاح با سند برگشتیِ دارای دلیل است که ردیف‌های معکوس می‌سازد.
public class FinancialDocument
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (EXP-000001).
    public string DocumentNumber { get; set; } = "";
    // Opening | Expense | Income | Transfer | Reversal
    public string Type { get; set; } = FinancialDocumentTypes.Expense;
    // Finalized | Reversed
    public string Status { get; set; } = FinancialDocumentStatuses.Finalized;
    // حساب اصلی سند؛ در انتقال حساب مبدأ است.
    public int TreasuryAccountId { get; set; }
    // حساب مقصد انتقال؛ فقط برای Transfer پر است.
    public int? CounterTreasuryAccountId { get; set; }
    // دسته‌بندی هزینه/درآمد؛ برای Expense و Income الزامی است.
    public int? FinanceCategoryId { get; set; }
    // مبلغ سند: برای هزینه/درآمد/انتقال مثبت؛ افتتاحیه می‌تواند منفی
    // باشد (اضافه‌برداشت) ولی صفر نمی‌شود. سند برگشتی مبلغ سند اصلی را
    // نگه می‌دارد.
    public decimal Amount { get; set; }
    public DateTime DocumentDate { get; set; } = DateTime.UtcNow;
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    // برای سند برگشتی: سند اصلی و دلیل برگشت (الزامی).
    public int? ReversesDocumentId { get; set; }
    public string? ReversalReason { get; set; }
    // روی سند اصلیِ برگشت‌خورده: سند برگشتی و زمان برگشت.
    public int? ReversedByDocumentId { get; set; }
    public DateTime? ReversedAt { get; set; }

    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public TreasuryAccount? TreasuryAccount { get; set; }
    public TreasuryAccount? CounterTreasuryAccount { get; set; }
    public FinanceCategory? FinanceCategory { get; set; }
    public FinancialDocument? ReversesDocument { get; set; }
    public List<FinancialEntry> Entries { get; set; } = new();
}

public static class FinancialEntryTypes
{
    public const string Opening = "Opening";
    public const string Expense = "Expense";
    public const string Income = "Income";
    public const string TransferOut = "TransferOut";
    public const string TransferIn = "TransferIn";
    public const string CustomerReceipt = "CustomerReceipt";
    public const string SupplierPayment = "SupplierPayment";
    // معکوس‌های برگشت سند؛ هرکدام نوع ردیف اصلی را در نامش نگه می‌دارد
    // تا گزارش گردش نقدی برگشت را با اصلش خنثی کند.
    public const string OpeningReversal = "OpeningReversal";
    public const string ExpenseReversal = "ExpenseReversal";
    public const string IncomeReversal = "IncomeReversal";
    public const string TransferOutReversal = "TransferOutReversal";
    public const string TransferInReversal = "TransferInReversal";
    public const string CustomerReceiptReversal = "CustomerReceiptReversal";
    public const string SupplierPaymentReversal = "SupplierPaymentReversal";

    public static string ReversalOf(string entryType) => entryType switch
    {
        Opening => OpeningReversal,
        Expense => ExpenseReversal,
        Income => IncomeReversal,
        TransferOut => TransferOutReversal,
        TransferIn => TransferInReversal,
        CustomerReceipt => CustomerReceiptReversal,
        SupplierPayment => SupplierPaymentReversal,
        _ => entryType + "Reversal"
    };

    public static string Label(string value) => value switch
    {
        Opening => "افتتاحیه",
        Expense => "هزینه",
        Income => "درآمد متفرقه",
        TransferOut => "انتقال خروجی",
        TransferIn => "انتقال ورودی",
        CustomerReceipt => "دریافت از مشتری",
        SupplierPayment => "پرداخت به تأمین‌کننده",
        OpeningReversal => "برگشت افتتاحیه",
        ExpenseReversal => "برگشت هزینه",
        IncomeReversal => "برگشت درآمد",
        TransferOutReversal => "برگشت انتقال خروجی",
        TransferInReversal => "برگشت انتقال ورودی",
        CustomerReceiptReversal => "برگشت دریافت مشتری",
        SupplierPaymentReversal => "برگشت پرداخت تأمین‌کننده",
        _ => value
    };
}

public static class FinancialEntrySourceTypes
{
    public const string FinancialDocument = "FinancialDocument";
    public const string CustomerPayment = "CustomerPayment";
    public const string SupplierPayment = "SupplierPayment";
}

// ردیف دفتر اسناد مالی؛ فقط‌افزودنی و بدون ویرایش/حذف. مبلغ علامت‌دار
// است (مثبت ورود پول به حساب، منفی خروج) و مانده‌ی پس از ردیف زیر قفل
// همان حساب محاسبه می‌شود تا با جمع ردیف‌های حساب آشتی کند.
public class FinancialEntry
{
    public int Id { get; set; }
    public int TreasuryAccountId { get; set; }
    // نوع ردیف (FinancialEntryTypes).
    public string EntryType { get; set; } = "";
    // سند مبدأ: FinancialDocument | CustomerPayment | SupplierPayment
    // و شناسه و شماره‌ی عکس‌برداری‌شده‌ی آن.
    public string SourceType { get; set; } = "";
    public int SourceId { get; set; }
    public string SourceDocumentNumber { get; set; } = "";
    // سند مالی داخلی اگر ردیف از آن آمده باشد (ارجاع واقعی برای یکپارچگی).
    public int? FinancialDocumentId { get; set; }
    public int? FinanceCategoryId { get; set; }
    // طرف حساب دریافت/پرداخت.
    public int? CustomerId { get; set; }
    public int? SupplierId { get; set; }
    public decimal Amount { get; set; }
    public decimal BalanceAfter { get; set; }
    // تاریخ اثر مالی سند و شرح کوتاه فارسی ردیف.
    public DateTime EntryDate { get; set; } = DateTime.UtcNow;
    public string? Description { get; set; }
    // ردیف اصلی‌ای که این ردیف برگشت آن است.
    public int? ReversalOfEntryId { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public TreasuryAccount? TreasuryAccount { get; set; }
    public FinancialDocument? FinancialDocument { get; set; }
    public FinanceCategory? FinanceCategory { get; set; }
    public Customer? Customer { get; set; }
    public Supplier? Supplier { get; set; }
}
