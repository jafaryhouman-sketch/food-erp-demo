using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// مدیریت کاربران و نقش‌ها (فاز B؛ در سند طراحی برای فاز C بود و API آن
// زودتر آمد تا رابط کاربری فاز C روی آن سوار شود). همه‌ی عملیات با
// دسترسی users.manage / roles.manage در endpoint محافظت و در ممیزی
// ثبت می‌شوند. کاربر حذف فیزیکی نمی‌شود؛ غیرفعال‌سازی همه‌ی نشست‌هایش
// را باطل می‌کند.
public enum AdminStatus { Ok, Created, NotFound, BadRequest, Conflict }

public sealed record AdminResult<T>(
    AdminStatus Status, T? Value, string? Error, string? Code)
{
    public static AdminResult<T> Success(T value, bool created = false) =>
        new(created ? AdminStatus.Created : AdminStatus.Ok, value, null, null);
    public static AdminResult<T> Fail(AdminStatus status, string error,
        string code) => new(status, default, error, code);
}

public sealed record AdminUserView(
    int Id, string Username, string DisplayName, bool IsActive,
    bool MustChangePassword, DateTime? LastLoginAtUtc,
    DateTime CreatedAtUtc, IReadOnlyList<string> RoleCodes);

public sealed record AdminRoleView(
    int Id, string Code, string NameFa, string? DescriptionFa,
    bool IsSystem, IReadOnlyList<string> PermissionCodes, int UserCount);

public sealed class UserAdminService(
    HasebDbContext db, AuthService auth, TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<List<AdminUserView>> ListUsersAsync() =>
        await BuildUserViewsAsync(await db.Users.AsNoTracking()
            .OrderBy(u => u.Id).ToListAsync());

    public async Task<AdminResult<AdminUserView>> CreateUserAsync(
        ActorContext actor, string? username, string? displayName,
        string? temporaryPassword, IReadOnlyList<string>? roleCodes)
    {
        if (AuthService.ValidateUsername(username) is { } usernameError)
            return AdminResult<AdminUserView>.Fail(
                AdminStatus.BadRequest, usernameError, "invalid_username");
        var name = displayName?.Trim() ?? "";
        if (name.Length is < 2 or > 200)
            return AdminResult<AdminUserView>.Fail(AdminStatus.BadRequest,
                "نام نمایشی باید بین ۲ تا ۲۰۰ نویسه باشد.", "invalid_display_name");
        if (auth.ValidatePassword(temporaryPassword, username) is { } pwError)
            return AdminResult<AdminUserView>.Fail(
                AdminStatus.BadRequest, pwError, "weak_password");
        var roles = await ResolveRolesAsync(roleCodes);
        if (roles is null)
            return AdminResult<AdminUserView>.Fail(AdminStatus.BadRequest,
                "یکی از نقش‌های انتخاب‌شده وجود ندارد.", "unknown_role");
        var normalized = AuthService.NormalizeUsername(username!);
        if (await db.Users.AnyAsync(u => u.UsernameNormalized == normalized))
            return AdminResult<AdminUserView>.Fail(AdminStatus.Conflict,
                "کاربری با این نام کاربری از قبل وجود دارد.", "username_taken");

        var user = new AppUser
        {
            Username = username!.Trim(),
            UsernameNormalized = normalized,
            DisplayName = name,
            IsActive = true,
            // رمز موقت را مدیر می‌گذارد؛ کاربر در اولین ورود عوضش می‌کند.
            MustChangePassword = true,
            CreatedAtUtc = NowUtc,
            UpdatedAtUtc = NowUtc,
        };
        user.PasswordHash = AuthService.HashPassword(user, temporaryPassword!);
        db.Users.Add(user);
        foreach (var role in roles)
            db.UserRoles.Add(new UserRole
            {
                User = user, RoleId = role.Id,
                AssignedAtUtc = NowUtc, AssignedByUserId = actor.UserId
            });
        await db.SaveChangesAsync();
        await AuditService.AppendAsync(db, actor,
            "users.create", "User", user.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                username = user.Username,
                displayName = user.DisplayName,
                roles = roles.Select(r => r.Code).ToArray()
            }));
        return AdminResult<AdminUserView>.Success(
            (await BuildUserViewsAsync([user]))[0], created: true);
    }

    public async Task<AdminResult<AdminUserView>> UpdateUserAsync(
        ActorContext actor, int userId, string? displayName,
        bool? isActive, IReadOnlyList<string>? roleCodes)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId);
        if (user is null)
            return AdminResult<AdminUserView>.Fail(AdminStatus.NotFound,
                "کاربر پیدا نشد.", "user_not_found");
        var before = (await BuildUserViewsAsync([user]))[0];

        if (displayName is not null)
        {
            var name = displayName.Trim();
            if (name.Length is < 2 or > 200)
                return AdminResult<AdminUserView>.Fail(AdminStatus.BadRequest,
                    "نام نمایشی باید بین ۲ تا ۲۰۰ نویسه باشد.",
                    "invalid_display_name");
            user.DisplayName = name;
        }

        List<Role>? roles = null;
        if (roleCodes is not null)
        {
            roles = await ResolveRolesAsync(roleCodes);
            if (roles is null)
                return AdminResult<AdminUserView>.Fail(AdminStatus.BadRequest,
                    "یکی از نقش‌های انتخاب‌شده وجود ندارد.", "unknown_role");
        }

        var deactivating = isActive == false && user.IsActive;
        if (deactivating && user.Id == actor.UserId)
            return AdminResult<AdminUserView>.Fail(AdminStatus.BadRequest,
                "نمی‌توانید حساب خودتان را غیرفعال کنید.", "cannot_deactivate_self");

        // آخرین مدیر سیستم فعال نباید نقش مدیریت یا فعال‌بودنش را از دست
        // بدهد، وگرنه سیستم بدون مدیر می‌ماند.
        var losesAdmin = (roles is not null
                && before.RoleCodes.Contains("system-admin")
                && roles.All(r => r.Code != "system-admin"))
            || (deactivating && before.RoleCodes.Contains("system-admin"));
        if (losesAdmin && await ActiveAdminCountAsync() <= 1)
            return AdminResult<AdminUserView>.Fail(AdminStatus.Conflict,
                "این آخرین مدیر سیستم فعال است؛ اول مدیر دیگری تعیین کنید.",
                "last_admin");

        if (isActive is not null)
            user.IsActive = isActive.Value;
        user.UpdatedAtUtc = NowUtc;

        if (roles is not null)
        {
            var current = await db.UserRoles
                .Where(ur => ur.UserId == user.Id).ToListAsync();
            db.UserRoles.RemoveRange(current);
            foreach (var role in roles)
                db.UserRoles.Add(new UserRole
                {
                    UserId = user.Id, RoleId = role.Id,
                    AssignedAtUtc = NowUtc, AssignedByUserId = actor.UserId
                });
        }
        await db.SaveChangesAsync();

        if (deactivating)
            await RevokeAllRefreshTokensAsync(user.Id, "user-inactive");

        var after = (await BuildUserViewsAsync([user]))[0];
        await AuditService.AppendAsync(db, actor,
            deactivating ? "users.deactivate" : "users.update",
            "User", user.Id.ToString(),
            beforeJson: AuditService.Json(new
            {
                displayName = before.DisplayName,
                isActive = before.IsActive,
                roles = before.RoleCodes
            }),
            afterJson: AuditService.Json(new
            {
                displayName = after.DisplayName,
                isActive = after.IsActive,
                roles = after.RoleCodes
            }));
        return AdminResult<AdminUserView>.Success(after);
    }

    public async Task<AdminResult<AdminUserView>> ResetPasswordAsync(
        ActorContext actor, int userId, string? temporaryPassword)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId);
        if (user is null)
            return AdminResult<AdminUserView>.Fail(AdminStatus.NotFound,
                "کاربر پیدا نشد.", "user_not_found");
        if (auth.ValidatePassword(temporaryPassword, user.Username)
            is { } pwError)
            return AdminResult<AdminUserView>.Fail(
                AdminStatus.BadRequest, pwError, "weak_password");

        user.PasswordHash = AuthService.HashPassword(user, temporaryPassword!);
        user.MustChangePassword = true;
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.UpdatedAtUtc = NowUtc;
        await db.SaveChangesAsync();
        await RevokeAllRefreshTokensAsync(user.Id, "password-reset");
        await AuditService.AppendAsync(db, actor,
            "users.password.reset", "User", user.Id.ToString(),
            afterJson: AuditService.Json(new { username = user.Username }));
        return AdminResult<AdminUserView>.Success(
            (await BuildUserViewsAsync([user]))[0]);
    }

    public async Task<List<AdminRoleView>> ListRolesAsync()
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Id)
            .ToListAsync();
        var perms = await db.RolePermissions.AsNoTracking()
            .Join(db.Permissions.AsNoTracking(),
                rp => rp.PermissionId, p => p.Id,
                (rp, p) => new { rp.RoleId, p.Code })
            .ToListAsync();
        var counts = await db.UserRoles.AsNoTracking()
            .GroupBy(ur => ur.RoleId)
            .Select(g => new { RoleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RoleId, x => x.Count);
        return roles.Select(r => new AdminRoleView(
            r.Id, r.Code, r.NameFa, r.DescriptionFa, r.IsSystem,
            perms.Where(p => p.RoleId == r.Id).Select(p => p.Code)
                .OrderBy(c => c).ToList(),
            counts.GetValueOrDefault(r.Id))).ToList();
    }

    public async Task<AdminResult<AdminRoleView>> CreateRoleAsync(
        ActorContext actor, string? code, string? nameFa,
        string? descriptionFa, IReadOnlyList<string>? permissionCodes)
    {
        var roleCode = code?.Trim().ToLowerInvariant() ?? "";
        if (roleCode.Length is < 3 or > 50
            || roleCode.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-')))
            return AdminResult<AdminRoleView>.Fail(AdminStatus.BadRequest,
                "کد نقش باید ۳ تا ۵۰ نویسه‌ی حروف/ارقام انگلیسی و خط تیره باشد.",
                "invalid_role_code");
        var name = nameFa?.Trim() ?? "";
        if (name.Length is < 2 or > 100)
            return AdminResult<AdminRoleView>.Fail(AdminStatus.BadRequest,
                "نام فارسی نقش باید بین ۲ تا ۱۰۰ نویسه باشد.", "invalid_role_name");
        if (await db.Roles.AnyAsync(r => r.Code == roleCode))
            return AdminResult<AdminRoleView>.Fail(AdminStatus.Conflict,
                "نقشی با این کد از قبل وجود دارد.", "role_code_taken");
        var permissions = await ResolvePermissionsAsync(permissionCodes);
        if (permissions is null)
            return AdminResult<AdminRoleView>.Fail(AdminStatus.BadRequest,
                "یکی از دسترسی‌های انتخاب‌شده در کاتالوگ نیست.",
                "unknown_permission");

        var role = new Role
        {
            Code = roleCode, NameFa = name,
            DescriptionFa = descriptionFa?.Trim(), IsSystem = false
        };
        db.Roles.Add(role);
        foreach (var permission in permissions)
            db.RolePermissions.Add(new RolePermission
            {
                Role = role, PermissionId = permission.Id
            });
        await db.SaveChangesAsync();
        await AuditService.AppendAsync(db, actor,
            "roles.create", "Role", role.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                code = role.Code, nameFa = role.NameFa,
                permissions = permissions.Select(p => p.Code).ToArray()
            }));
        return AdminResult<AdminRoleView>.Success(
            (await ListRolesAsync()).Single(r => r.Id == role.Id),
            created: true);
    }

    public async Task<AdminResult<AdminRoleView>> UpdateRolePermissionsAsync(
        ActorContext actor, string roleCode,
        IReadOnlyList<string>? permissionCodes)
    {
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Code == roleCode);
        if (role is null)
            return AdminResult<AdminRoleView>.Fail(AdminStatus.NotFound,
                "نقش پیدا نشد.", "role_not_found");
        // مدیر سیستم همیشه همه‌ی دسترسی‌ها را دارد؛ ماتریسش ویرایش نمی‌شود
        // تا سیستم تصادفاً بدون مدیر نماند.
        if (role.Code == "system-admin")
            return AdminResult<AdminRoleView>.Fail(AdminStatus.BadRequest,
                "دسترسی‌های نقش مدیر سیستم قابل ویرایش نیست؛ این نقش همیشه همه‌ی دسترسی‌ها را دارد.",
                "admin_role_immutable");
        var permissions = await ResolvePermissionsAsync(permissionCodes);
        if (permissions is null)
            return AdminResult<AdminRoleView>.Fail(AdminStatus.BadRequest,
                "یکی از دسترسی‌های انتخاب‌شده در کاتالوگ نیست.",
                "unknown_permission");

        var before = (await ListRolesAsync())
            .Single(r => r.Id == role.Id).PermissionCodes;
        var current = await db.RolePermissions
            .Where(rp => rp.RoleId == role.Id).ToListAsync();
        db.RolePermissions.RemoveRange(current);
        foreach (var permission in permissions)
            db.RolePermissions.Add(new RolePermission
            {
                RoleId = role.Id, PermissionId = permission.Id
            });
        await db.SaveChangesAsync();
        await AuditService.AppendAsync(db, actor,
            "roles.permissions.update", "Role", role.Id.ToString(),
            beforeJson: AuditService.Json(new { permissions = before }),
            afterJson: AuditService.Json(new
            {
                code = role.Code,
                permissions = permissions.Select(p => p.Code).ToArray()
            }));
        return AdminResult<AdminRoleView>.Success(
            (await ListRolesAsync()).Single(r => r.Id == role.Id));
    }

    private async Task<List<Role>?> ResolveRolesAsync(
        IReadOnlyList<string>? roleCodes)
    {
        var codes = (roleCodes ?? [])
            .Select(c => c.Trim().ToLowerInvariant())
            .Where(c => c.Length > 0).Distinct().ToList();
        var roles = await db.Roles.Where(r => codes.Contains(r.Code))
            .ToListAsync();
        return roles.Count == codes.Count ? roles : null;
    }

    private async Task<List<Permission>?> ResolvePermissionsAsync(
        IReadOnlyList<string>? permissionCodes)
    {
        var codes = (permissionCodes ?? [])
            .Select(c => c.Trim()).Where(c => c.Length > 0)
            .Distinct().ToList();
        var permissions = await db.Permissions
            .Where(p => codes.Contains(p.Code)).ToListAsync();
        return permissions.Count == codes.Count ? permissions : null;
    }

    private async Task<int> ActiveAdminCountAsync() =>
        await db.UserRoles
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur, r })
            .Join(db.Users, x => x.ur.UserId, u => u.Id, (x, u) => new { x.r, u })
            .CountAsync(x => x.r.Code == "system-admin" && x.u.IsActive);

    private async Task RevokeAllRefreshTokensAsync(int userId, string reason)
    {
        var active = await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ToListAsync();
        foreach (var token in active)
        {
            token.RevokedAtUtc = NowUtc;
            token.RevocationReason = reason;
        }
        await db.SaveChangesAsync();
    }

    private async Task<List<AdminUserView>> BuildUserViewsAsync(
        List<AppUser> users)
    {
        var ids = users.Select(u => u.Id).ToList();
        var roleRows = await db.UserRoles.AsNoTracking()
            .Where(ur => ids.Contains(ur.UserId))
            .Join(db.Roles.AsNoTracking(), ur => ur.RoleId, r => r.Id,
                (ur, r) => new { ur.UserId, r.Code })
            .ToListAsync();
        return users.Select(u => new AdminUserView(
            u.Id, u.Username, u.DisplayName, u.IsActive,
            u.MustChangePassword, u.LastLoginAtUtc, u.CreatedAtUtc,
            roleRows.Where(r => r.UserId == u.Id).Select(r => r.Code)
                .OrderBy(c => c).ToList())).ToList();
    }
}
