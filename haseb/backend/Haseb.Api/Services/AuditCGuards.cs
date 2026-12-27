namespace Haseb.Api.Services;

// نگهبان‌های مشترک ممیزی فاز C: صفحه‌بندی، مرجع تصویر و سیاست GPS.
// توابع خالص‌اند تا بدون دیتابیس تست شوند.
public static class Pagination
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 500;

    public static (int Page, int PageSize) Normalize(
        int? page, int? pageSize,
        int defaultPageSize = DefaultPageSize, int maxPageSize = MaxPageSize) =>
        (Math.Max(1, page ?? 1),
         Math.Clamp(pageSize ?? defaultPageSize, 1, maxPageSize));

    // صفحه‌بندی اختیاری و سازگار با گذشته: فقط وقتی کاربر page یا
    // pageSize فرستاده باشد شکل پاسخ عوض می‌شود؛ وگرنه همان آرایه/
    // فهرست قبلی برمی‌گردد تا رابط فعلی نشکند.
    public static bool Requested(int? page, int? pageSize) =>
        page is not null || pageSize is not null;

    public static List<T> Slice<T>(IReadOnlyList<T> items, int page, int pageSize) =>
        items.Skip((page - 1) * pageSize).Take(pageSize).ToList();
}

// مرجع تصویر/فیلم انبارگردانی: فایل روی سرور آپلود نمی‌شود و این فقط
// یک «مرجع» است؛ پس باید امن و قابل ردیابی باشد، نه مسیر دلخواه.
// پذیرفته: https بدون نام کاربری/رمز، کلید ذخیره‌ی نسبی media/ یا
// uploads/ و local-file:<نام فایل> (عکس فقط در مرورگر کاربر بوده و
// روی سرور ذخیره نشده است؛ در پاسخ با imageStored=false مشخص می‌شود).
public static class MediaReference
{
    public const int MaxLength = 512;
    private static readonly string[] Extensions =
        [".jpg", ".jpeg", ".png", ".webp", ".heic", ".mp4", ".mov", ".webm"];

    public static bool IsLocalFile(string? value) =>
        value?.TrimStart().StartsWith("local-file:", StringComparison.OrdinalIgnoreCase)
            ?? false;

    public static string? Validate(string? value, bool required)
    {
        if (string.IsNullOrWhiteSpace(value))
            return required ? "مرجع عکس/فیلم لازم است." : null;
        var v = value.Trim();
        if (v.Length > MaxLength)
            return "مرجع عکس/فیلم بیش از حد طولانی است.";
        if (v.Any(char.IsControl) || v.Contains('\\') || v.Contains(".."))
            return "مرجع عکس/فیلم نامعتبر است.";
        string path;
        if (IsLocalFile(v))
        {
            path = v["local-file:".Length..].Trim();
            if (path.Length == 0 || path.Contains('/') || path.Contains(':'))
                return "نام فایل محلی نامعتبر است.";
        }
        else if (v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(v, UriKind.Absolute, out var uri)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || string.IsNullOrEmpty(uri.Host))
                return "نشانی عکس/فیلم نامعتبر است؛ فقط https بدون نام کاربری و رمز پذیرفته می‌شود.";
            path = uri.AbsolutePath;
        }
        else if (v.StartsWith("media/", StringComparison.OrdinalIgnoreCase)
            || v.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase))
        {
            if (v.Contains(':') || v.Contains("//"))
                return "کلید ذخیره‌ی عکس/فیلم نامعتبر است.";
            path = v.Split('?', '#')[0];
        }
        else
        {
            return "مرجع عکس/فیلم باید نشانی https، کلید media/ یا uploads/ یا local-file:<نام فایل> باشد؛ مسیر مطلق و scheme دیگر پذیرفته نمی‌شود.";
        }
        return Extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase))
            ? null
            : "پسوند مرجع باید عکس یا فیلم باشد (jpg, png, webp, heic, mp4, mov, webm).";
    }
}

// سیاست حریم خصوصی GPS: موقعیت فقط برای سفر باز، فقط راننده‌ی همان
// سفر و فقط شعبه‌های مجاز پیکربندی‌شده ثبت/دیده می‌شود و پس از دوره‌ی
// نگهداری با endpoint پاک‌سازی حذف می‌شود.
public static class GpsPolicy
{
    public const int DefaultRetentionDays = 90;

    public static bool IsClosedTrip(string? status) => status is
        "Completed" or "Closed" or "Cancelled";

    public static int RetentionDays(string? configured)
    {
        return int.TryParse(configured, out var days)
            ? Math.Clamp(days, 1, 3650)
            : DefaultRetentionDays;
    }

    // فهرست خالی یعنی همه‌ی شعبه‌ها (حالت تک‌شعبه‌ی پیش‌فرض). در
    // استقرار چندشعبه‌ای HASEB_GPS_ALLOWED_BRANCH_IDS را تنظیم کنید؛
    // محدوده‌ی شعبه‌ی کاربر هنوز مدل نشده و این جای آن را نمی‌گیرد.
    public static IReadOnlyList<int> AllowedBranchIds(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return [];
        return configured.Split(',', StringSplitOptions.RemoveEmptyEntries
                | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var id) ? id : 0)
            .Where(id => id > 0).Distinct().ToList();
    }

    public static bool BranchAllowed(int branchId, string? configured)
    {
        var allowed = AllowedBranchIds(configured);
        return allowed.Count == 0 || allowed.Contains(branchId);
    }
}
