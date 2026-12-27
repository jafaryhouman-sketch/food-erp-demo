using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// فاز A احراز هویت: هسته‌ی هویت، چرخش refresh token، قفل حساب و bootstrap.
// سند طراحی: docs/design/auth-roles-audit-fa.md
public class AuthPhaseATests : IDisposable
{
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } =
            new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private readonly TestClock _clock = new();
    private readonly AuthService _auth;

    private static readonly AuthSettings Settings = new(
        SigningKey: "test-signing-key-at-least-32-characters-long",
        Issuer: "haseb-api", Audience: "haseb-clients",
        AccessTokenMinutes: 15, RefreshTokenDays: 14,
        MaxFailedLogins: 5, LockoutMinutes: 15, MinPasswordLength: 10);

    public AuthPhaseATests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<HasebDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new HasebDbContext(options);
        _db.Database.EnsureCreated();
        _auth = new AuthService(_db, Settings, _clock);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private async Task<AppUser> AddUserAsync(
        string username = "seller1", string password = "Password123",
        string roleCode = "sales-rep", bool isActive = true)
    {
        var role = await _db.Roles.SingleAsync(r => r.Code == roleCode);
        var user = new AppUser
        {
            Username = username,
            UsernameNormalized = AuthService.NormalizeUsername(username),
            DisplayName = "کاربر آزمایشی",
            IsActive = isActive,
            CreatedAtUtc = _clock.Now.UtcDateTime,
            UpdatedAtUtc = _clock.Now.UtcDateTime,
        };
        user.PasswordHash = new PasswordHasher<AppUser>().HashPassword(user, password);
        _db.Users.Add(user);
        _db.UserRoles.Add(new UserRole
        {
            User = user, RoleId = role.Id, AssignedAtUtc = _clock.Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task Seed_HasElevenRoles_AndAdminHasEveryPermission()
    {
        // ۹ نقش اولیه + مدیر خرید و کارشناس خرید (فاز A خرید).
        Assert.Equal(16, await _db.Roles.CountAsync());
        var permissionCount = await _db.Permissions.CountAsync();
        Assert.True(permissionCount >= 50);
        var admin = await _db.Roles.SingleAsync(r => r.Code == "system-admin");
        // مدیر سیستم همه‌ی دسترسی‌های داخلی را دارد؛ چهار دسترسی درگاه
        // مشتری فقط برای نقش «مشتری» است.
        Assert.Equal(permissionCount - 4,
            await _db.RolePermissions.CountAsync(rp => rp.RoleId == admin.Id));
        // راننده نباید دسترسی تأیید اعتبار یا ضایعات داشته باشد.
        var driver = await _db.Roles.SingleAsync(r => r.Code == "driver");
        var driverCodes = await _db.RolePermissions
            .Where(rp => rp.RoleId == driver.Id)
            .Join(_db.Permissions, rp => rp.PermissionId, p => p.Id,
                (_, p) => p.Code)
            .ToListAsync();
        Assert.Contains("distribution.my-trips.deliver", driverCodes);
        Assert.DoesNotContain("orders.deliver", driverCodes);
        Assert.DoesNotContain("orders.credit.approve", driverCodes);
        Assert.DoesNotContain("inventory.writeoff", driverCodes);
    }

    [Fact]
    public async Task Bootstrap_CreatesAdminOnce_WithMustChangePassword()
    {
        var (status, _) = await _auth.BootstrapAdminAsync(
            "admin", "AdminPass123", null);
        Assert.Equal(BootstrapStatus.Created, status);

        var login = await _auth.LoginAsync("ADMIN", "AdminPass123", null, null);
        Assert.Equal(AuthStatus.Ok, login.Status);
        Assert.True(login.Value!.User.MustChangePassword);
        Assert.Contains(login.Value.User.Roles, r => r.Code == "system-admin");
        Assert.Contains("users.manage", login.Value.User.Permissions);

        // اجرای دوم مدیر دیگری نمی‌سازد.
        var (again, _) = await _auth.BootstrapAdminAsync(
            "admin2", "AdminPass123", null);
        Assert.Equal(BootstrapStatus.AlreadyHasUsers, again);
        Assert.Equal(1, await _db.Users.CountAsync());
    }

    [Fact]
    public async Task Bootstrap_WithoutEnvOrWeakPassword_CreatesNothing()
    {
        var (notConfigured, _) = await _auth.BootstrapAdminAsync(null, null, null);
        Assert.Equal(BootstrapStatus.NotConfigured, notConfigured);
        var (weak, _) = await _auth.BootstrapAdminAsync("admin", "short1", null);
        Assert.Equal(BootstrapStatus.Invalid, weak);
        Assert.Equal(0, await _db.Users.CountAsync());
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownUser_SameGenericError()
    {
        await AddUserAsync();
        var wrong = await _auth.LoginAsync("seller1", "WrongPass123", null, null);
        var unknown = await _auth.LoginAsync("nobody", "WrongPass123", null, null);
        Assert.Equal(AuthStatus.Unauthorized, wrong.Status);
        Assert.Equal(AuthStatus.Unauthorized, unknown.Status);
        Assert.Equal(wrong.Error, unknown.Error);
        Assert.Equal("invalid_credentials", wrong.Code);
    }

    [Fact]
    public async Task Login_LocksAfterMaxFailures_ThenUnlocksAfterLockout()
    {
        await AddUserAsync();
        for (var i = 0; i < Settings.MaxFailedLogins - 1; i++)
        {
            var attempt = await _auth.LoginAsync("seller1", "WrongPass123", null, null);
            Assert.Equal(AuthStatus.Unauthorized, attempt.Status);
        }
        var locking = await _auth.LoginAsync("seller1", "WrongPass123", null, null);
        Assert.Equal(AuthStatus.Locked, locking.Status);
        Assert.Equal("account_locked", locking.Code);

        // حتی رمز درست در مدت قفل پذیرفته نمی‌شود.
        var duringLock = await _auth.LoginAsync("seller1", "Password123", null, null);
        Assert.Equal(AuthStatus.Locked, duringLock.Status);

        _clock.Now = _clock.Now.AddMinutes(Settings.LockoutMinutes + 1);
        var afterLock = await _auth.LoginAsync("seller1", "Password123", null, null);
        Assert.Equal(AuthStatus.Ok, afterLock.Status);
    }

    [Fact]
    public async Task Login_InactiveUser_IsBlocked()
    {
        await AddUserAsync(isActive: false);
        var login = await _auth.LoginAsync("seller1", "Password123", null, null);
        Assert.Equal(AuthStatus.Unauthorized, login.Status);
        Assert.Equal("invalid_credentials", login.Code);
    }

    [Fact]
    public async Task Refresh_Rotates_AndReuseRevokesWholeFamily()
    {
        await AddUserAsync();
        var login = await _auth.LoginAsync("seller1", "Password123", null, null);
        var firstRefresh = login.Value!.RefreshToken;

        var refreshed = await _auth.RefreshAsync(firstRefresh, null, null);
        Assert.Equal(AuthStatus.Ok, refreshed.Status);
        var secondRefresh = refreshed.Value!.RefreshToken;
        Assert.NotEqual(firstRefresh, secondRefresh);

        // استفاده‌ی مجدد از توکن چرخیده: سرقت فرض می‌شود و خانواده باطل است.
        var reuse = await _auth.RefreshAsync(firstRefresh, null, null);
        Assert.Equal(AuthStatus.Unauthorized, reuse.Status);
        Assert.Equal("refresh_reuse_detected", reuse.Code);

        var familyRevoked = await _auth.RefreshAsync(secondRefresh, null, null);
        Assert.Equal(AuthStatus.Unauthorized, familyRevoked.Status);
    }

    [Fact]
    public async Task Logout_RevokesRefreshToken()
    {
        await AddUserAsync();
        var login = await _auth.LoginAsync("seller1", "Password123", null, null);
        await _auth.LogoutAsync(login.Value!.RefreshToken);
        var refreshed = await _auth.RefreshAsync(login.Value.RefreshToken, null, null);
        Assert.Equal(AuthStatus.Unauthorized, refreshed.Status);
        // خروج دوباره هم بی‌خطاست.
        await _auth.LogoutAsync(login.Value.RefreshToken);
    }

    [Fact]
    public async Task Refresh_ExpiredToken_IsRejected()
    {
        await AddUserAsync();
        var login = await _auth.LoginAsync("seller1", "Password123", null, null);
        _clock.Now = _clock.Now.AddDays(Settings.RefreshTokenDays + 1);
        var refreshed = await _auth.RefreshAsync(login.Value!.RefreshToken, null, null);
        Assert.Equal(AuthStatus.Unauthorized, refreshed.Status);
        Assert.Equal("refresh_expired", refreshed.Code);
    }

    [Fact]
    public async Task ChangePassword_OldFailsNewWorks_AndOldSessionsRevoked()
    {
        var user = await AddUserAsync();
        var login = await _auth.LoginAsync("seller1", "Password123", null, null);

        var wrongCurrent = await _auth.ChangePasswordAsync(
            user.Id, "WrongPass123", "NewPassword456", null, null);
        Assert.Equal(AuthStatus.BadRequest, wrongCurrent.Status);
        Assert.Equal("current_password_wrong", wrongCurrent.Code);

        var weak = await _auth.ChangePasswordAsync(
            user.Id, "Password123", "short1", null, null);
        Assert.Equal(AuthStatus.BadRequest, weak.Status);
        Assert.Equal("weak_password", weak.Code);

        var changed = await _auth.ChangePasswordAsync(
            user.Id, "Password123", "NewPassword456", null, null);
        Assert.Equal(AuthStatus.Ok, changed.Status);
        Assert.False(changed.Value!.User.MustChangePassword);

        var oldLogin = await _auth.LoginAsync("seller1", "Password123", null, null);
        Assert.Equal(AuthStatus.Unauthorized, oldLogin.Status);
        var newLogin = await _auth.LoginAsync("seller1", "NewPassword456", null, null);
        Assert.Equal(AuthStatus.Ok, newLogin.Status);

        // نشست قبلی با تغییر رمز باطل شده است.
        var oldSession = await _auth.RefreshAsync(login.Value!.RefreshToken, null, null);
        Assert.Equal(AuthStatus.Unauthorized, oldSession.Status);
    }

    [Fact]
    public async Task Profile_ReturnsRolesAndPermissions()
    {
        var user = await AddUserAsync(roleCode: "warehouse-manager");
        var profile = await _auth.GetProfileAsync(user.Id);
        Assert.NotNull(profile);
        Assert.Contains(profile!.Roles, r => r.Code == "warehouse-manager");
        Assert.Contains("inventory.writeoff", profile.Permissions);
        Assert.Contains("returns.approve", profile.Permissions);
        Assert.DoesNotContain("payments.reverse", profile.Permissions);
    }
}
