using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Haseb.Api.Services;

// هسته‌ی هویت (سند طراحی docs/design/auth-roles-audit-fa.md):
// توکن دسترسی JWT کوتاه‌عمر + refresh token چرخان با هش در دیتابیس،
// تشخیص استفاده‌ی مجدد، قفل حساب و bootstrap مدیر اولیه از محیط.
// فاز B: رویدادهای ورود/قفل/تغییر رمز در گزارش ممیزی ثبت می‌شوند.

public sealed record AuthSettings(
    string SigningKey,
    string Issuer,
    string Audience,
    int AccessTokenMinutes,
    int RefreshTokenDays,
    int MaxFailedLogins,
    int LockoutMinutes,
    int MinPasswordLength);

public enum AuthStatus { Ok, BadRequest, Unauthorized, Locked }

public sealed record AuthResult<T>(AuthStatus Status, T? Value, string? Error, string? Code)
{
    public static AuthResult<T> Success(T value) => new(AuthStatus.Ok, value, null, null);
    public static AuthResult<T> Fail(AuthStatus status, string error, string code) =>
        new(status, default, error, code);
}

public sealed record RoleInfo(string Code, string NameFa);

public sealed record UserProfile(
    int Id, string Username, string DisplayName, bool MustChangePassword,
    IReadOnlyList<RoleInfo> Roles, IReadOnlyList<string> Permissions,
    // مشتریِ وصل به حساب درگاه؛ برای کاربر داخلی خالی است تا رابط
    // کاربری مشتری را به درگاه و کارمند را به سامانه‌ی داخلی ببرد.
    int? CustomerId = null,
    // شعبه‌ی کاربر داخلی (ایزولاسیون شعبه‌ای)؛ خالی یعنی همه‌ی شعبه‌ها.
    int? BranchId = null);

public sealed record TokenPair(
    string AccessToken, DateTime AccessTokenExpiresAtUtc,
    string RefreshToken, DateTime RefreshTokenExpiresAtUtc,
    UserProfile User);

public enum BootstrapStatus { Created, AlreadyHasUsers, NotConfigured, Invalid }

public sealed class AuthService(
    HasebDbContext db, AuthSettings settings, TimeProvider clock)
{
    private static readonly PasswordHasher<AppUser> Hasher = new();

    // هش ساختگی برای هم‌زمان‌سازی پاسخ وقتی نام کاربری وجود ندارد تا از
    // روی زمان پاسخ نتوان کاربران موجود را شمارش کرد.
    private static readonly string DummyHash =
        Hasher.HashPassword(new AppUser(), "dummy-password-for-timing");

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    // برای مدیریت کاربران (فاز B): هش رمز موقت با همان PasswordHasher.
    public static string HashPassword(AppUser user, string password) =>
        Hasher.HashPassword(user, password);

    public static string NormalizeUsername(string username) =>
        username.Trim().ToUpperInvariant();

    public static string? ValidateUsername(string? username)
    {
        var value = username?.Trim() ?? "";
        if (value.Length is < 3 or > 50)
            return "نام کاربری باید بین ۳ تا ۵۰ نویسه باشد.";
        if (value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return "نام کاربری فقط می‌تواند شامل حروف و ارقام انگلیسی و . _ - باشد.";
        return null;
    }

    public string? ValidatePassword(string? password, string? username)
    {
        var value = password ?? "";
        if (value.Length < settings.MinPasswordLength)
            return $"رمز عبور باید دست‌کم {settings.MinPasswordLength} نویسه باشد.";
        if (value.Length > 128)
            return "رمز عبور نباید بیشتر از ۱۲۸ نویسه باشد.";
        if (!value.Any(char.IsLetter) || !value.Any(char.IsDigit))
            return "رمز عبور باید دست‌کم یک حرف و یک رقم داشته باشد.";
        if (!string.IsNullOrEmpty(username)
            && string.Equals(value, username.Trim(), StringComparison.OrdinalIgnoreCase))
            return "رمز عبور نباید با نام کاربری یکی باشد.";
        return null;
    }

    public async Task<AuthResult<TokenPair>> LoginAsync(
        string? username, string? password, string? ip, string? userAgent)
    {
        var normalized = NormalizeUsername(username ?? "");
        var user = normalized.Length == 0
            ? null
            : await db.Users.SingleOrDefaultAsync(u => u.UsernameNormalized == normalized);

        if (user is not null && user.LockoutEndUtc is { } lockEnd && lockEnd > NowUtc)
            return LockedResult<TokenPair>(lockEnd);

        var verified = user is not null
            ? Hasher.VerifyHashedPassword(user, user.PasswordHash, password ?? "")
            : Hasher.VerifyHashedPassword(new AppUser(), DummyHash, password ?? "");

        if (user is null || verified == PasswordVerificationResult.Failed || !user.IsActive)
        {
            // پیام یکسان برای کاربر ناموجود، رمز غلط و کاربر غیرفعال.
            if (user is not null && user.IsActive)
            {
                user.FailedLoginCount++;
                user.UpdatedAtUtc = NowUtc;
                if (user.FailedLoginCount >= settings.MaxFailedLogins)
                {
                    user.LockoutEndUtc = NowUtc.AddMinutes(settings.LockoutMinutes);
                    user.FailedLoginCount = 0;
                    await db.SaveChangesAsync();
                    await AuditService.AppendAsync(db, user.Id, user.Username,
                        user.DisplayName, "auth.login.locked", "User",
                        user.Id.ToString(), outcome: "rejected",
                        afterJson: AuditService.Json(new
                        {
                            lockoutEndUtc = user.LockoutEndUtc,
                            maxFailedLogins = settings.MaxFailedLogins
                        }),
                        ipAddress: ip);
                    return LockedResult<TokenPair>(user.LockoutEndUtc.Value);
                }
                await db.SaveChangesAsync();
            }
            await AuditService.AppendAsync(db, user?.Id,
                user?.Username ?? (username?.Trim() ?? ""),
                user?.DisplayName, "auth.login.failed", "User",
                user?.Id.ToString(), outcome: "rejected",
                afterJson: AuditService.Json(new
                {
                    reason = user is null ? "unknown-user"
                        : !user.IsActive ? "inactive-user" : "wrong-password",
                    failedLoginCount = user?.FailedLoginCount
                }),
                ipAddress: ip);
            return AuthResult<TokenPair>.Fail(AuthStatus.Unauthorized,
                "نام کاربری یا رمز عبور نادرست است.", "invalid_credentials");
        }

        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = Hasher.HashPassword(user, password ?? "");
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.LastLoginAtUtc = NowUtc;
        user.UpdatedAtUtc = NowUtc;

        var pair = await IssueTokensAsync(user, Guid.NewGuid(), ip, userAgent);
        await db.SaveChangesAsync();
        await AuditService.AppendAsync(db, user.Id, user.Username,
            user.DisplayName, "auth.login.success", "User",
            user.Id.ToString(), ipAddress: ip);
        return AuthResult<TokenPair>.Success(pair);
    }

    public async Task<AuthResult<TokenPair>> RefreshAsync(
        string? refreshToken, string? ip, string? userAgent)
    {
        var stored = await FindRefreshTokenAsync(refreshToken);
        if (stored is null)
            return AuthResult<TokenPair>.Fail(AuthStatus.Unauthorized,
                "نشست معتبر نیست؛ دوباره وارد شوید.", "invalid_refresh_token");

        if (stored.RevokedAtUtc is not null)
        {
            // ارائه‌ی دوباره‌ی توکن چرخیده نشانه‌ی سرقت است: کل خانواده باطل.
            if (stored.ReplacedByTokenId is not null)
            {
                await RevokeFamilyAsync(stored.FamilyId, "reuse-detected");
                await db.SaveChangesAsync();
                await AuditService.AppendAsync(db, stored.UserId,
                    stored.User?.Username ?? "", stored.User?.DisplayName,
                    "auth.refresh.reuse-detected", "User",
                    stored.UserId.ToString(), outcome: "rejected",
                    afterJson: AuditService.Json(new
                    {
                        familyId = stored.FamilyId.ToString()
                    }),
                    ipAddress: ip);
                return AuthResult<TokenPair>.Fail(AuthStatus.Unauthorized,
                    "نشست به دلیل استفاده‌ی مشکوک باطل شد؛ دوباره وارد شوید.",
                    "refresh_reuse_detected");
            }
            return AuthResult<TokenPair>.Fail(AuthStatus.Unauthorized,
                "نشست معتبر نیست؛ دوباره وارد شوید.", "invalid_refresh_token");
        }

        if (stored.ExpiresAtUtc <= NowUtc)
            return AuthResult<TokenPair>.Fail(AuthStatus.Unauthorized,
                "نشست منقضی شده است؛ دوباره وارد شوید.", "refresh_expired");

        var user = stored.User!;
        if (!user.IsActive)
        {
            await RevokeFamilyAsync(stored.FamilyId, "user-inactive");
            await db.SaveChangesAsync();
            return AuthResult<TokenPair>.Fail(AuthStatus.Unauthorized,
                "نام کاربری یا رمز عبور نادرست است.", "invalid_credentials");
        }

        var pair = await IssueTokensCoreAsync(user, stored.FamilyId, ip, userAgent);
        stored.RevokedAtUtc = NowUtc;
        stored.RevocationReason = "rotated";
        stored.ReplacedBy = pair.StoredRefreshToken;
        await db.SaveChangesAsync();
        return AuthResult<TokenPair>.Success(pair.Pair);
    }

    // خروج همیشه موفق است و اطلاعاتی لو نمی‌دهد؛ خانواده‌ی توکن ارائه‌شده
    // باطل می‌شود. به توکن دسترسی نیاز ندارد تا بعد از انقضای آن هم بشود
    // نشست را بست.
    public async Task LogoutAsync(string? refreshToken)
    {
        var stored = await FindRefreshTokenAsync(refreshToken);
        if (stored is null) return;
        await RevokeFamilyAsync(stored.FamilyId, "logout");
        await db.SaveChangesAsync();
    }

    public async Task<AuthResult<TokenPair>> ChangePasswordAsync(
        int userId, string? currentPassword, string? newPassword,
        string? ip, string? userAgent)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId);
        if (user is null || !user.IsActive)
            return AuthResult<TokenPair>.Fail(AuthStatus.Unauthorized,
                "نشست معتبر نیست؛ دوباره وارد شوید.", "invalid_credentials");

        if (Hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword ?? "")
            == PasswordVerificationResult.Failed)
            return AuthResult<TokenPair>.Fail(AuthStatus.BadRequest,
                "رمز فعلی نادرست است.", "current_password_wrong");

        if (ValidatePassword(newPassword, user.Username) is { } policyError)
            return AuthResult<TokenPair>.Fail(AuthStatus.BadRequest,
                policyError, "weak_password");

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
            return AuthResult<TokenPair>.Fail(AuthStatus.BadRequest,
                "رمز تازه نباید با رمز فعلی یکی باشد.", "password_unchanged");

        user.PasswordHash = Hasher.HashPassword(user, newPassword!);
        user.MustChangePassword = false;
        user.PasswordChangedAtUtc = NowUtc;
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.UpdatedAtUtc = NowUtc;

        // همه‌ی نشست‌های قبلی باطل و برای همین دستگاه جفت تازه صادر می‌شود.
        var active = await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ToListAsync();
        foreach (var token in active)
        {
            token.RevokedAtUtc = NowUtc;
            token.RevocationReason = "password-change";
        }

        var pair = await IssueTokensAsync(user, Guid.NewGuid(), ip, userAgent);
        await db.SaveChangesAsync();
        await AuditService.AppendAsync(db, user.Id, user.Username,
            user.DisplayName, "auth.password.changed", "User",
            user.Id.ToString(), ipAddress: ip);
        return AuthResult<TokenPair>.Success(pair);
    }

    public async Task<UserProfile?> GetProfileAsync(int userId)
    {
        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId);
        return user is null ? null : await BuildProfileAsync(user);
    }

    // ساخت مدیر اولیه فقط وقتی هیچ کاربری نیست و متغیرهای محیطی تنظیم‌اند؛
    // هیچ رمز پیش‌فرضی در کد وجود ندارد.
    public async Task<(BootstrapStatus Status, string? Detail)> BootstrapAdminAsync(
        string? username, string? password, string? displayName,
        bool mustChangePassword = true)
    {
        if (await db.Users.AnyAsync())
            return (BootstrapStatus.AlreadyHasUsers, null);
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return (BootstrapStatus.NotConfigured, null);
        if (ValidateUsername(username) is { } usernameError)
            return (BootstrapStatus.Invalid, usernameError);
        if (ValidatePassword(password, username) is { } passwordError)
            return (BootstrapStatus.Invalid, passwordError);

        var adminRole = await db.Roles.SingleAsync(r => r.Code == "system-admin");
        var user = new AppUser
        {
            Username = username.Trim(),
            UsernameNormalized = NormalizeUsername(username),
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? "مدیر سیستم" : displayName.Trim(),
            IsActive = true,
            // رمز موقت ساخته‌شده توسط سیستم باید عوض شود؛ رمز انتخابی
            // خود کاربر از راز امن Codespaces نیازی به تغییر اجباری ندارد.
            MustChangePassword = mustChangePassword,
            CreatedAtUtc = NowUtc,
            UpdatedAtUtc = NowUtc,
        };
        user.PasswordHash = Hasher.HashPassword(user, password);
        db.Users.Add(user);
        db.UserRoles.Add(new UserRole
        {
            User = user,
            RoleId = adminRole.Id,
            AssignedAtUtc = NowUtc,
        });
        await db.SaveChangesAsync();
        await AuditService.AppendAsync(db, user.Id, user.Username,
            user.DisplayName, "auth.bootstrap.admin-created", "User",
            user.Id.ToString(),
            afterJson: AuditService.Json(new { role = "system-admin" }));
        return (BootstrapStatus.Created, user.Username);
    }

    private AuthResult<T> LockedResult<T>(DateTime lockEndUtc)
    {
        var minutes = Math.Max(1,
            (int)Math.Ceiling((lockEndUtc - NowUtc).TotalMinutes));
        return AuthResult<T>.Fail(AuthStatus.Locked,
            $"حساب به دلیل تلاش‌های ناموفق قفل شده است؛ {minutes} دقیقه دیگر دوباره تلاش کنید.",
            "account_locked");
    }

    private async Task<RefreshToken?> FindRefreshTokenAsync(string? refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return null;
        var hash = HashRefreshToken(refreshToken.Trim());
        return await db.RefreshTokens.Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == hash);
    }

    private async Task RevokeFamilyAsync(Guid familyId, string reason)
    {
        var tokens = await db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null)
            .ToListAsync();
        foreach (var token in tokens)
        {
            token.RevokedAtUtc = NowUtc;
            token.RevocationReason = reason;
        }
    }

    private sealed record IssuedTokens(TokenPair Pair, RefreshToken StoredRefreshToken);

    private async Task<TokenPair> IssueTokensAsync(
        AppUser user, Guid familyId, string? ip, string? userAgent) =>
        (await IssueTokensCoreAsync(user, familyId, ip, userAgent)).Pair;

    private async Task<IssuedTokens> IssueTokensCoreAsync(
        AppUser user, Guid familyId, string? ip, string? userAgent)
    {
        var profile = await BuildProfileAsync(user);
        var accessExpires = NowUtc.AddMinutes(settings.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new("name", user.Username),
            new("display_name", user.DisplayName),
        };
        claims.AddRange(profile.Roles.Select(r => new Claim("role", r.Code)));
        claims.AddRange(profile.Permissions.Select(p => new Claim("perm", p)));
        if (user.MustChangePassword)
            claims.Add(new Claim("pwd_change_required", "true"));
        if (user.BranchId is { } branchId)
            claims.Add(new Claim("branch_id", branchId.ToString()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SigningKey));
        var jwt = new JwtSecurityToken(
            issuer: settings.Issuer,
            audience: settings.Audience,
            claims: claims,
            notBefore: NowUtc,
            expires: accessExpires,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        var accessToken = new JwtSecurityTokenHandler().WriteToken(jwt);

        var refreshPlain = Base64Url(RandomNumberGenerator.GetBytes(32));
        var refreshExpires = NowUtc.AddDays(settings.RefreshTokenDays);
        var stored = new RefreshToken
        {
            User = user,
            TokenHash = HashRefreshToken(refreshPlain),
            FamilyId = familyId,
            CreatedAtUtc = NowUtc,
            ExpiresAtUtc = refreshExpires,
            CreatedByIp = ip,
            UserAgent = userAgent is { Length: > 300 } ? userAgent[..300] : userAgent,
        };
        db.RefreshTokens.Add(stored);

        return new IssuedTokens(
            new TokenPair(accessToken, accessExpires, refreshPlain, refreshExpires, profile),
            stored);
    }

    private async Task<UserProfile> BuildProfileAsync(AppUser user)
    {
        var roleRows = await db.UserRoles.AsNoTracking()
            .Where(ur => ur.UserId == user.Id)
            .Join(db.Roles.AsNoTracking(), ur => ur.RoleId, r => r.Id,
                (ur, r) => new { r.Code, r.NameFa })
            .OrderBy(r => r.Code)
            .ToListAsync();
        var roles = roleRows.Select(r => new RoleInfo(r.Code, r.NameFa)).ToList();
        var permissions = await db.UserRoles.AsNoTracking()
            .Where(ur => ur.UserId == user.Id)
            .Join(db.RolePermissions.AsNoTracking(),
                ur => ur.RoleId, rp => rp.RoleId, (ur, rp) => rp.PermissionId)
            .Join(db.Permissions.AsNoTracking(),
                permissionId => permissionId, p => p.Id, (_, p) => p.Code)
            .Distinct()
            .OrderBy(code => code)
            .ToListAsync();
        return new UserProfile(user.Id, user.Username, user.DisplayName,
            user.MustChangePassword, roles, permissions, user.CustomerId,
            user.BranchId);
    }

    private static string HashRefreshToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))
            .ToLowerInvariant();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=')
            .Replace('+', '-').Replace('/', '_');
}
