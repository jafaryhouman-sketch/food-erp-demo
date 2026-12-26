namespace Haseb.Api.Models;

// مشتری و لیست قیمت (فاز A چرخه‌ی مشتری و سفارش؛ سند طراحی
// docs/design/customer-order-cycle-fa.md). سفارش/فاکتور/دریافت در فازهای
// B و C روی همین مدل سوار می‌شوند.

public static class CustomerTypes
{
    public const string Retail = "Retail";
    public const string Wholesale = "Wholesale";
    public const string Distributor = "Distributor";
    public const string Other = "Other";

    public static bool IsValid(string? type) =>
        type is Retail or Wholesale or Distributor or Other;

    public static string Label(string type) => type switch
    {
        Retail => "خرده‌فروش",
        Wholesale => "عمده‌فروش",
        Distributor => "پخش‌کننده",
        _ => "سایر"
    };
}

public class Customer
{
    public int Id { get; set; }
    // چندشعبه‌پذیر از روز اول؛ رابط فعلاً شعبه‌ی پیش‌فرض را نشان می‌دهد.
    public int BranchId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    // Retail | Wholesale | Distributor | Other
    public string Type { get; set; } = CustomerTypes.Retail;
    public string? ContactName { get; set; }
    public string? Phone { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    // شناسه‌ی مالیاتی/اقتصادی؛ اختیاری تا مشتری خرده بدون آن هم ثبت شود.
    public string? TaxId { get; set; }
    // سقف اعتبار (تومان)؛ صفر یعنی فروش نقدی و سفارش اعتباری تأیید مدیر می‌خواهد.
    public decimal CreditLimit { get; set; }
    // مهلت پرداخت فاکتور (روز)؛ موعد فاکتور از همین ساخته می‌شود (فاز C).
    public int PaymentTermsDays { get; set; } = 30;
    // لیست قیمت منتسب؛ خالی یعنی لیست پیش‌فرض و بعد قیمت پایه‌ی کالا.
    public int? PriceListId { get; set; }
    // مسیر توزیع اصلی مشتری (فاز A ناوگان؛ سند طراحی
    // distribution-fleet-fa بخش ۲٫۴). خالی یعنی هنوز مسیری منتسب نشده.
    public int? RouteId { get; set; }
    // ترتیب ویزیت در مسیر؛ خالی یعنی ترتیب دستی تعیین نشده است.
    public int? RouteSequence { get; set; }
    // مختصات محل مشتری؛ فقط ذخیره می‌شود و محاسبه‌ی مسیری روی آن
    // انجام نمی‌شود (GPS و بهینه‌سازی به تعویق افتاده‌اند).
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    // ساخت مشتری ضد تکرار است؛ تکرار با همان کلید، مشتری قبلی را برمی‌گرداند.
    public string? IdempotencyKey { get; set; }

    public Branch? Branch { get; set; }
    public PriceList? PriceList { get; set; }
    public DistributionRoute? Route { get; set; }
}

public class PriceList
{
    public int Id { get; set; }
    // خالی یعنی لیست سراسری برای همه‌ی شعبه‌ها.
    public int? BranchId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    // حداکثر یک لیست پیش‌فرض؛ برای مشتری بدون لیست منتسب به کار می‌رود.
    public bool IsDefault { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public Branch? Branch { get; set; }
    public List<PriceListItem> Items { get; set; } = new();
}

public class PriceListItem
{
    public int Id { get; set; }
    public int PriceListId { get; set; }
    public int ProductId { get; set; }
    // قیمت فروش هر واحد پایه‌ی کالا (تومان).
    public decimal UnitPrice { get; set; }
    // بازه‌ی اثر اختیاری؛ خالی یعنی بی‌نهایت در آن سمت. بازه‌های هم‌پوشان
    // یک کالا در یک لیست در سرویس رد می‌شوند تا قیمت مبهم نماند.
    public DateOnly? EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public PriceList? PriceList { get; set; }
    public Product? Product { get; set; }
}
