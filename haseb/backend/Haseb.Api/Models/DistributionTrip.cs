namespace Haseb.Api.Models;

// سفر توزیع، توقف‌ها و وصول راننده (فاز B توزیع؛ سند طراحی
// docs/design/distribution-fleet-fa.md بخش‌های ۴ تا ۶). سفر فقط
// گروه‌بندی و مالکیت عملیاتی بارگیری/تحویل است: بارگیری همان سند
// SalesLoading موجود با مقصد انبار در راهِ خودروی سفر است، تحویل همان
// SalesDelivery + فاکتور موجود و وصول همان CustomerPayment موجود با
// پرچم «در انتظار تحویل به خزانه»؛ هیچ منطق موجودی/فاکتور موازی
// ساخته نمی‌شود. بستن سفر، تحویل وجه به خزانه و مغایرت‌گیری موجودی
// خودرو فاز C است.

public static class TripStatuses
{
    public const string Planned = "Planned";
    public const string Loading = "Loading";
    public const string Loaded = "Loaded";
    public const string Departed = "Departed";
    public const string InProgress = "InProgress";
    public const string Completed = "Completed";
    // بسته‌شده از نظر مالی/موجودی (فاز C): موجودی خودرو و وصول راننده
    // با سند تعیین‌تکلیف شده‌اند؛ فقط از مسیر بستن سفر می‌آید.
    public const string Closed = "Closed";
    public const string Cancelled = "Cancelled";

    public static bool IsValid(string? status) => status is Planned
        or Loading or Loaded or Departed or InProgress or Completed
        or Closed or Cancelled;

    public static string Label(string status) => status switch
    {
        Planned => "برنامه‌ریزی‌شده",
        Loading => "در حال بارگیری",
        Loaded => "بارگیری‌شده (آماده‌ی حرکت)",
        Departed => "حرکت‌کرده",
        InProgress => "در مسیر تحویل",
        Completed => "تکمیل‌شده (در انتظار تسویه)",
        Closed => "بسته‌شده (تسویه‌شده)",
        Cancelled => "لغوشده",
        _ => status
    };

    // گذارهای مجاز هر وضعیت؛ پیام خطای گذار نامعتبر از همین ساخته
    // می‌شود و گذار نامعتبر همیشه 409 فارسی است.
    public static string[] AllowedTransitions(string status) => status switch
    {
        Planned => new[] { Loading, Cancelled },
        Loading => new[] { Loaded, Cancelled },
        // برگشت به بارگیری برای بارگیری تکمیلی پیش از حرکت مجاز است.
        Loaded => new[] { Loading, Departed },
        Departed => new[] { InProgress },
        InProgress => new[] { Completed },
        // بستن فقط با چک‌لیست تسویه‌ی فاز C انجام می‌شود، نه گذار دستی.
        Completed => new[] { Closed },
        _ => Array.Empty<string>()
    };

    // سفر فعال: سفارش روی چنین سفری به سفر دیگری منتسب نمی‌شود.
    public static bool IsActive(string status) =>
        status is Planned or Loading or Loaded or Departed or InProgress;
}

public static class TripStopStatuses
{
    public const string Pending = "Pending";
    public const string PartiallyLoaded = "PartiallyLoaded";
    public const string Loaded = "Loaded";
    public const string Delivered = "Delivered";
    public const string PartiallyDelivered = "PartiallyDelivered";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";

    public static string Label(string status) => status switch
    {
        Pending => "در انتظار بارگیری",
        PartiallyLoaded => "بارگیری جزئی",
        Loaded => "بارگیری‌شده",
        Delivered => "تحویل‌شده",
        PartiallyDelivered => "تحویل جزئی",
        Failed => "تحویل ناموفق",
        Cancelled => "لغوشده",
        _ => status
    };

    // توقف تعیین‌تکلیف‌شده برای بستن سفر؛ باقی‌مانده‌ی تحویل جزئی یا
    // کالای توقف ناموفق روی خودرو می‌ماند و در فاز C تعیین‌تکلیف
    // می‌شود، ولی سفر را باز نگه نمی‌دارد.
    public static bool IsTerminal(string status) =>
        status is Delivered or PartiallyDelivered or Failed or Cancelled;
}

public static class DriverCollectionStatuses
{
    // وجه/چک نزد راننده است و هنوز به خزانه تحویل نشده (فاز C).
    public const string PendingHandover = "PendingHandover";
    public const string HandedOver = "HandedOver";
    // دریافت متناظر برگشت خورد؛ وصول هم از مانده‌ی راننده کنار می‌رود.
    public const string Reversed = "Reversed";

    public static string Label(string status) => status switch
    {
        PendingHandover => "در انتظار تحویل به خزانه",
        HandedOver => "تحویل‌شده به خزانه",
        Reversed => "برگشت‌خورده",
        _ => status
    };
}

public class DistributionTrip
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (TRIP-000001).
    public string TripNumber { get; set; } = "";
    public int BranchId { get; set; }
    public DateOnly TripDate { get; set; }
    public int VehicleId { get; set; }
    public int DriverId { get; set; }
    // مسیر اختیاری است؛ سفر می‌تواند بدون مسیر رسمی هم ساخته شود.
    public int? RouteId { get; set; }
    public string Status { get; set; } = TripStatuses.Planned;
    public string? Notes { get; set; }

    public DateTime? DepartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    // بستن مالی سفر (فاز C): زمان/بستن‌کننده، کیلومتر دستی سفر و سند
    // هزینه‌ی سوخت پیوست (دسته‌ی «سوخت و حمل» خزانه).
    public DateTime? ClosedAt { get; set; }
    public int? ClosedByUserId { get; set; }
    public decimal? DistanceKm { get; set; }
    public int? FuelExpenseDocumentId { get; set; }
    public string? ClosingNotes { get; set; }
    public string? CloseIdempotencyKey { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    // تأیید عبور از ظرفیت/زنجیره‌ی سرد در حالت Block (دسترسی جدا)؛
    // هویت تأییدکننده از توکن می‌آید و در ممیزی هم ثبت می‌شود.
    public int? CapacityOverrideByUserId { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public Branch? Branch { get; set; }
    public Vehicle? Vehicle { get; set; }
    public Driver? Driver { get; set; }
    public DistributionRoute? Route { get; set; }
    public List<TripStop> Stops { get; set; } = new();
}

public class TripStop
{
    public int Id { get; set; }
    public int DistributionTripId { get; set; }
    public int SalesOrderId { get; set; }
    // عکس‌برداری مشتری سفارش برای نمایش و گزارش؛ مرجع سفارش است.
    public int CustomerId { get; set; }
    // ترتیب دستی توقف؛ پیش‌فرض از Customer.RouteSequence می‌آید.
    public int Sequence { get; set; }
    public string Status { get; set; } = TripStopStatuses.Pending;
    // دلیل تحویل ناموفق (الزامی برای Failed) و نام گیرنده‌ی آخرین تحویل.
    public string? FailureReason { get; set; }
    public string? ReceiverName { get; set; }
    public string? DeliveryNotes { get; set; }
    public string? Notes { get; set; }
    public DateTime? FirstLoadedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? FailedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public DistributionTrip? DistributionTrip { get; set; }
    public SalesOrder? SalesOrder { get; set; }
    public Customer? Customer { get; set; }
}

// سند وصول راننده: وجه نقد/کارت/چکی که راننده در توقف از مشتری گرفته
// و هنوز به خزانه تحویل نداده است. سند دریافت مشتری همان
// CustomerPayment موجود است (مانده‌ی مشتری همان لحظه کم می‌شود) ولی
// تا تحویل به خزانه در فاز C هیچ ردیف دفتر خزانه‌ای ندارد؛ مانده‌ی
// راننده جمع وصول‌های PendingHandover برگشت‌نخورده است.
public class DriverCollection
{
    public int Id { get; set; }
    public string CollectionNumber { get; set; } = "";
    public int DistributionTripId { get; set; }
    public int? TripStopId { get; set; }
    public int DriverId { get; set; }
    public int CustomerId { get; set; }
    public int CustomerPaymentId { get; set; }
    public decimal Amount { get; set; }
    // Cash | Card | Cheque (حواله/سایر وصول راننده نیست).
    public string Method { get; set; } = PaymentMethods.Cash;
    public string Status { get; set; } =
        DriverCollectionStatuses.PendingHandover;
    public DateTime CollectedAt { get; set; } = DateTime.UtcNow;
    // تحویل به خزانه در فاز C پر می‌شود.
    public DateTime? HandedOverAt { get; set; }
    public int? HandedOverByUserId { get; set; }
    public int? TreasuryAccountId { get; set; }
    public string? Notes { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public DistributionTrip? DistributionTrip { get; set; }
    public TripStop? TripStop { get; set; }
    public Driver? Driver { get; set; }
    public Customer? Customer { get; set; }
    public CustomerPayment? CustomerPayment { get; set; }
    public TreasuryAccount? TreasuryAccount { get; set; }
}
