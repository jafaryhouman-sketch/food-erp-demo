using System.Security.Claims;

namespace Haseb.Api.Services;

// هویت کاربر واردشده از روی ادعاهای توکن دسترسی (فاز B). تأییدها و
// ممیزی همیشه به این هویت گره می‌خورند، نه به نام آزادی که در بدنه‌ی
// درخواست بیاید. دسترسی‌ها عکس‌برداری لحظه‌ی صدور توکن‌اند؛ تغییر نقش
// حداکثر با تازه‌سازی نشست (۱۵ دقیقه) اثر می‌کند.
public sealed record ActorContext(
    int UserId,
    string Username,
    string DisplayName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    string? IpAddress = null,
    string? CorrelationId = null,
    // شعبه‌ی کاربر از claim توکن؛ خالی یعنی دسترسی همه‌ی شعبه‌ها.
    int? BranchId = null)
{
    public bool HasPermission(string code) =>
        Permissions.Contains(code, StringComparer.Ordinal);

    public bool IsSystemAdmin =>
        Roles.Contains("system-admin", StringComparer.Ordinal);

    // ایزولاسیون شعبه‌ای: کاربر شعبه‌دار فقط شعبه‌ی خودش؛ بدون شعبه همه.
    public bool CanAccessBranch(int branchId) =>
        BranchId is null || BranchId.Value == branchId;

    public static ActorContext? FromPrincipal(
        ClaimsPrincipal principal, string? ipAddress = null,
        string? correlationId = null)
    {
        if (!int.TryParse(principal.FindFirstValue("sub"), out var userId)
            || userId <= 0)
            return null;
        return new ActorContext(
            userId,
            principal.FindFirstValue("name") ?? "",
            principal.FindFirstValue("display_name") ?? "",
            principal.FindAll("role").Select(c => c.Value).ToList(),
            principal.FindAll("perm").Select(c => c.Value).ToList(),
            ipAddress, correlationId,
            int.TryParse(principal.FindFirstValue("branch_id"),
                out var branchId) && branchId > 0 ? branchId : null);
    }
}
