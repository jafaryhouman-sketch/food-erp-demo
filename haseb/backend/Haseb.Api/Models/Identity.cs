namespace Haseb.Api.Models;

// موجودیت‌های هویت و دسترسی (فاز A احراز هویت، سند طراحی
// docs/design/auth-roles-audit-fa.md). کاربر حذف فیزیکی نمی‌شود؛ غیرفعال
// می‌شود تا سابقه‌ی اسناد و ممیزی معتبر بماند. همه‌ی زمان‌ها UTC هستند.

public class AppUser
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    // نسخه‌ی نرمال‌شده (حروف بزرگ) برای یکتایی بدون حساسیت به بزرگی/کوچکی.
    public string UsernameNormalized { get; set; } = "";
    public string DisplayName { get; set; } = "";
    // فقط هش PBKDF2 (PasswordHasher رسمی ASP.NET Core Identity)؛ هرگز متن ساده.
    public string PasswordHash { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEndUtc { get; set; }
    public DateTime? LastLoginAtUtc { get; set; }
    public DateTime? PasswordChangedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    // اتصال حساب درگاه مشتری به مشتری خودش؛ فقط برای نقش «مشتری»
    // (customer-portal) پر می‌شود و کاربر داخلی همیشه خالی است.
    // درگاه در هر درخواست همین اتصال را از دیتابیس می‌خواند.
    public int? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    // شعبه‌ی کاربر داخلی برای ایزولاسیون شعبه‌ای (POS و گزارش‌ها)؛
    // خالی یعنی دسترسی همه‌ی شعبه‌ها (مدیر مرکزی). در توکن claim می‌شود.
    public int? BranchId { get; set; }
    public Branch? Branch { get; set; }
}

public class Role
{
    public int Id { get; set; }
    // کد پایدار انگلیسی مثل system-admin؛ در توکن و کد استفاده می‌شود.
    public string Code { get; set; } = "";
    public string NameFa { get; set; } = "";
    public string? DescriptionFa { get; set; }
    // نقش‌های سیستمی seed شده‌اند و حذف نمی‌شوند.
    public bool IsSystem { get; set; }
}

public class Permission
{
    public int Id { get; set; }
    // کد عملیات مثل orders.credit.approve؛ کاتالوگ ثابت و نسخه‌دار است.
    public string Code { get; set; } = "";
    public string NameFa { get; set; } = "";
    public string CategoryFa { get; set; } = "";
}

public class UserRole
{
    public int UserId { get; set; }
    public AppUser? User { get; set; }
    public int RoleId { get; set; }
    public Role? Role { get; set; }
    public DateTime AssignedAtUtc { get; set; }
    public int? AssignedByUserId { get; set; }
}

public class RolePermission
{
    public int RoleId { get; set; }
    public Role? Role { get; set; }
    public int PermissionId { get; set; }
    public Permission? Permission { get; set; }
}

// refresh token چرخان؛ در دیتابیس فقط هش SHA-256 توکن ذخیره می‌شود.
// هر ورود موفق یک خانواده (FamilyId) تازه می‌سازد؛ استفاده‌ی مجدد از توکن
// چرخیده نشانه‌ی سرقت است و کل خانواده باطل می‌شود.
public class RefreshToken
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public AppUser? User { get; set; }
    public string TokenHash { get; set; } = "";
    public Guid FamilyId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    // rotated | logout | reuse-detected | password-change | user-inactive
    public string? RevocationReason { get; set; }
    public long? ReplacedByTokenId { get; set; }
    public RefreshToken? ReplacedBy { get; set; }
    public string? CreatedByIp { get; set; }
    public string? UserAgent { get; set; }
}
