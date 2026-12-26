namespace Haseb.Api.Models;

// گزارش ممیزی فقط‌افزودنی (فاز B؛ سند طراحی auth-roles-audit-fa بخش ۹ که
// برای فاز C طراحی شده بود و زودتر پیاده شد): هیچ endpoint ویرایش/حذفی
// ندارد و در دیتابیس با trigger جلوی UPDATE/DELETE گرفته می‌شود. هر رکورد
// هش SHA-256 رکورد قبلی را در خود دارد (زنجیره‌ی هش) تا حذف یا ویرایش
// یک رکورد قابل کشف باشد. خواندن‌های عادی ثبت نمی‌شوند.
public class AuditLog
{
    public long Id { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    // شناسه‌ی کاربر اقدام‌کننده؛ برای ورود ناموفق با نام کاربری ناموجود خالی.
    public int? ActorUserId { get; set; }
    // عکس‌برداری نام کاربری و نام نمایشی در لحظه‌ی اقدام.
    public string ActorUsername { get; set; } = "";
    public string? ActorDisplayName { get; set; }
    // کد عملیات، هم‌سبک کد دسترسی‌ها: auth.login.success, orders.credit.approve
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string? EntityId { get; set; }
    // success | rejected
    public string Outcome { get; set; } = "success";
    // خلاصه‌ی مقادیر قبل/بعد به‌صورت JSON؛ هرگز رمز یا توکن در آن نیست.
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public string? Reason { get; set; }
    public string? IpAddress { get; set; }
    public string? CorrelationId { get; set; }
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}
