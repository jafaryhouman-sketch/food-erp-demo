namespace Haseb.Api.Models;

// داده‌های پایه‌ی توزیع و ناوگان (فاز A؛ سند طراحی
// docs/design/distribution-fleet-fa.md). سفر توزیع، تأیید تحویل راننده
// و وصول نقدی در فازهای B و C روی همین مدل سوار می‌شوند. حذف فیزیکی
// فقط بدون سابقه مجاز است؛ در غیر این صورت غیرفعال‌سازی.

public static class VehicleTypes
{
    public const string Truck = "Truck";
    public const string Pickup = "Pickup";
    public const string Van = "Van";
    public const string Motorcycle = "Motorcycle";
    public const string Other = "Other";

    public static bool IsValid(string? type) =>
        type is Truck or Pickup or Van or Motorcycle or Other;

    public static string Label(string type) => type switch
    {
        Truck => "کامیون",
        Pickup => "وانت",
        Van => "ون",
        Motorcycle => "موتورسیکلت",
        _ => "سایر"
    };
}

public static class VehicleStatuses
{
    public const string Active = "Active";
    public const string Maintenance = "Maintenance";
    public const string Inactive = "Inactive";

    public static bool IsValid(string? status) =>
        status is Active or Maintenance or Inactive;

    public static string Label(string status) => status switch
    {
        Active => "فعال",
        Maintenance => "در تعمیر",
        _ => "غیرفعال"
    };
}

public class Vehicle
{
    public int Id { get; set; }
    // چندشعبه‌پذیر از روز اول؛ رابط فعلاً شعبه‌ی پیش‌فرض را نشان می‌دهد.
    public int BranchId { get; set; }
    // پلاک نمایشی همان‌طور که کاربر وارد کرده است.
    public string PlateNumber { get; set; } = "";
    // نسخه‌ی نرمال‌شده برای یکتایی (رقم لاتین، بدون فاصله/خط تیره).
    public string PlateNormalized { get; set; } = "";
    // Truck | Pickup | Van | Motorcycle | Other
    public string Type { get; set; } = VehicleTypes.Pickup;
    // ظرفیت وزن (کیلوگرم) و حجم (مترمکعب)؛ خالی یعنی نامشخص.
    public decimal? CapacityWeightKg { get; set; }
    public decimal? CapacityVolumeM3 { get; set; }
    public bool IsRefrigerated { get; set; }
    // Active | Maintenance | Inactive
    public string Status { get; set; } = VehicleStatuses.Active;
    // انبار در راه اختصاصی خودرو؛ موجودی خودرو فقط همین‌جا زندگی می‌کند
    // و قابل فروش نیست (سند طراحی بخش ۳).
    public int WarehouseId { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    // ساخت خودرو ضد تکرار است؛ تکرار با همان کلید، خودروی قبلی را برمی‌گرداند.
    public string? IdempotencyKey { get; set; }

    public Branch? Branch { get; set; }
    public Warehouse? Warehouse { get; set; }
}

public class Driver
{
    public int Id { get; set; }
    public int BranchId { get; set; }
    public string FullName { get; set; } = "";
    public string Phone { get; set; } = "";
    // اطلاعات گواهینامه اختیاری است؛ منقضی‌بودن فقط هشدار است.
    public string? LicenseNumber { get; set; }
    public string? LicenseType { get; set; }
    public DateOnly? LicenseExpiryDate { get; set; }
    public bool IsActive { get; set; } = true;
    // اتصال اختیاری به حساب کاربری؛ یکتا وقتی وصل است. «سفرهای من»
    // فاز B از همین اتصال خوانده می‌شود، نه از نام آزاد.
    public int? UserId { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public Branch? Branch { get; set; }
    public AppUser? User { get; set; }
}

// مسیر/ناحیه‌ی توزیع. انتساب مشتری با Customer.RouteId است (یک مسیر
// اصلی برای هر مشتری؛ دلیل و مسیر مهاجرت در سند طراحی بخش ۲٫۴).
public class DistributionRoute
{
    public int Id { get; set; }
    public int BranchId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? City { get; set; }
    public string? Area { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    // مرکز تقریبی مسیر؛ فقط ذخیره می‌شود و هیچ محاسبه‌ی مسیری روی آن
    // انجام نمی‌شود (GPS و بهینه‌سازی به تعویق افتاده‌اند).
    public decimal? CenterLatitude { get; set; }
    public decimal? CenterLongitude { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public Branch? Branch { get; set; }
}
