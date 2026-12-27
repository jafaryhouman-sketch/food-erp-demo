using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// فاز B احراز هویت: اجبار دسترسی، اتصال تأییدها به هویت واقعی، تفکیک
// وظایف، گزارش ممیزی زنجیره‌هش و مدیریت کاربران/نقش‌ها.
// سند طراحی: docs/design/auth-roles-audit-fa.md بخش‌های ۷ تا ۹.
// اجبار روی endpointها (401/403) در بررسی HTTP با PostgreSQL واقعی
// سنجیده می‌شود؛ اینجا قواعد سرویس و ماتریس seed تست می‌شوند.
public class AuthPhaseBTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private readonly AuthService _auth;
    private readonly UserAdminService _admin;

    private static readonly AuthSettings Settings = new(
        SigningKey: "test-signing-key-at-least-32-characters-long",
        Issuer: "haseb-api", Audience: "haseb-clients",
        AccessTokenMinutes: 15, RefreshTokenDays: 14,
        MaxFailedLogins: 5, LockoutMinutes: 15, MinPasswordLength: 10);

    private static readonly SalesSettings Sales = new();

    public AuthPhaseBTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<HasebDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new HasebDbContext(options);
        _db.Database.EnsureCreated();
        _auth = new AuthService(_db, Settings, TimeProvider.System);
        _admin = new UserAdminService(_db, _auth, TimeProvider.System);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static ActorContext Actor(int id, string role,
        params string[] permissions) =>
        new(id, $"user{id}", $"کاربر {id}", [role], permissions);

    private async Task<(Product Product, Customer Customer)> SeedOrderDataAsync(
        decimal creditLimit = 5000)
    {
        var product = new Product
        {
            Code = "P-1", Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = 1000, IsActive = true,
            TrackBatch = true, TrackExpiry = true
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        var customer = await CustomerService.CreateAsync(_db,
            new CustomerRequest("C-1", "فروشگاه نمونه",
                CreditLimit: creditLimit));
        Assert.Equal(CustomerStatus.Created, customer.Status);
        var receipt = await InventoryService.CreateReceiptAsync(_db,
            new ReceiptRequest(product.Id, null, 20, null, "B-1", null,
                DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)),
                null, null, null, null));
        Assert.Equal(MovementStatus.Created, receipt.Status);
        return (product, customer.Customer!);
    }

    private async Task<SalesOrder> DraftAsync(
        int customerId, int productId, ActorContext creator)
    {
        var draft = await OrderService.CreateDraftAsync(_db,
            new OrderRequest(customerId, null,
                new[] { new OrderLineRequest(productId, 10) }),
            Sales, actor: creator);
        Assert.Equal(OrderResultStatus.Created, draft.Status);
        Assert.Equal(creator.UserId, draft.Order!.CreatedByUserId);
        return draft.Order;
    }

    [Fact]
    public async Task CreditApproval_WithoutPermission_IsForbidden()
    {
        var (product, customer) = await SeedOrderDataAsync();
        var rep = Actor(1, "sales-rep", "orders.create", "orders.confirm");
        var order = await DraftAsync(customer.Id, product.Id, rep);

        // کارشناس فروش دسترسی تأیید اعتبار ندارد؛ پرچم + نام آزاد کافی نیست.
        var result = await OrderService.ConfirmAsync(_db, order.Id,
            new ConfirmOrderRequest(CreditApproved: true,
                CreditApprovalReason: "خوش‌حساب", ApprovedBy: "مدیر"),
            Sales, actor: rep);
        Assert.Equal(OrderResultStatus.Forbidden, result.Status);

        // بدون کاربر واردشده هم تأیید ممکن نیست.
        var anonymous = await OrderService.ConfirmAsync(_db, order.Id,
            new ConfirmOrderRequest(CreditApproved: true,
                CreditApprovalReason: "خوش‌حساب"),
            Sales);
        Assert.Equal(OrderResultStatus.Forbidden, anonymous.Status);
    }

    [Fact]
    public async Task CreditApproval_SelfApprovalRejected_ManagerApprovesAndAudits()
    {
        var (product, customer) = await SeedOrderDataAsync();
        var manager = Actor(2, "sales-manager",
            "orders.create", "orders.confirm", "orders.credit.approve");
        var order = await DraftAsync(customer.Id, product.Id, manager);

        // تفکیک وظایف: سازنده نمی‌تواند استثنای خودش را تأیید کند.
        var self = await OrderService.ConfirmAsync(_db, order.Id,
            new ConfirmOrderRequest(CreditApproved: true,
                CreditApprovalReason: "خوش‌حساب"),
            Sales, actor: manager);
        Assert.Equal(OrderResultStatus.Forbidden, self.Status);

        // مدیر دیگری تأیید می‌کند؛ هویت واقعی ثبت و ممیزی نوشته می‌شود.
        var otherManager = Actor(3, "sales-manager",
            "orders.confirm", "orders.credit.approve");
        var approved = await OrderService.ConfirmAsync(_db, order.Id,
            new ConfirmOrderRequest(CreditApproved: true,
                CreditApprovalReason: "خوش‌حساب", ApprovedBy: "نام جعلی"),
            Sales, actor: otherManager);
        Assert.Equal(OrderResultStatus.Ok, approved.Status);
        Assert.Equal(3, approved.Order!.CreditApprovedByUserId);
        Assert.Equal("کاربر 3", approved.Order.ApprovedBy);

        var audit = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "orders.credit.approve")
            .SingleAsync();
        Assert.Equal(3, audit.ActorUserId);
        Assert.Equal(order.Id.ToString(), audit.EntityId);
        Assert.Equal("خوش‌حساب", audit.Reason);
        var (valid, count, _) = await AuditService.VerifyChainAsync(_db);
        Assert.True(valid);
        Assert.True(count >= 2); // تأیید اعتبار + تأیید سفارش
    }

    [Fact]
    public async Task CreditApproval_SystemAdminSelfApproval_AllowedAndFlagged()
    {
        var (product, customer) = await SeedOrderDataAsync();
        var admin = Actor(1, "system-admin",
            "orders.create", "orders.confirm", "orders.credit.approve");
        var order = await DraftAsync(customer.Id, product.Id, admin);

        var approved = await OrderService.ConfirmAsync(_db, order.Id,
            new ConfirmOrderRequest(CreditApproved: true,
                CreditApprovalReason: "تصمیم مدیر سیستم"),
            Sales, actor: admin);
        Assert.Equal(OrderResultStatus.Ok, approved.Status);

        var audit = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "orders.credit.approve")
            .SingleAsync();
        Assert.Contains("selfApprovalException\":true", audit.AfterJson);
    }

    [Fact]
    public async Task AuditChain_TamperingIsDetected()
    {
        var actor = Actor(1, "system-admin", "audit.view");
        await AuditService.AppendAsync(_db, actor,
            "auth.login.success", "User", "1");
        await AuditService.AppendAsync(_db, actor,
            "inventory.writeoff", "StockMovement", "5",
            reason: "ضایعات");
        await AuditService.AppendAsync(_db, actor,
            "users.create", "User", "2");

        var (valid, count, broken) = await AuditService.VerifyChainAsync(_db);
        Assert.True(valid);
        Assert.Equal(3, count);
        Assert.Null(broken);

        // دست‌کاری مستقیم رکورد میانی (در PostgreSQL trigger هم جلویش را
        // می‌گیرد) زنجیره را می‌شکند.
        var middle = await _db.AuditLogs.OrderBy(a => a.Id).Skip(1)
            .FirstAsync();
        middle.Reason = "دلیل جعلی";
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var (validAfter, _, brokenAfter) =
            await AuditService.VerifyChainAsync(_db);
        Assert.False(validAfter);
        Assert.Equal(middle.Id, brokenAfter);
    }

    [Fact]
    public async Task LoginEvents_AreAudited()
    {
        var admin = Actor(1, "system-admin", "users.manage");
        var created = await _admin.CreateUserAsync(admin,
            "seller1", "فروشنده یک", "TempPass123", ["sales-rep"]);
        Assert.Equal(AdminStatus.Created, created.Status);
        Assert.True(created.Value!.MustChangePassword);

        var failed = await _auth.LoginAsync("seller1", "WrongPass123",
            "127.0.0.1", null);
        Assert.Equal(AuthStatus.Unauthorized, failed.Status);
        var ok = await _auth.LoginAsync("seller1", "TempPass123",
            "127.0.0.1", null);
        Assert.Equal(AuthStatus.Ok, ok.Status);

        var actions = await _db.AuditLogs.AsNoTracking()
            .OrderBy(a => a.Id).Select(a => a.Action).ToListAsync();
        Assert.Contains("users.create", actions);
        Assert.Contains("auth.login.failed", actions);
        Assert.Contains("auth.login.success", actions);
    }

    [Fact]
    public async Task SeedMatrix_LeastPrivilege()
    {
        async Task<HashSet<string>> PermsOf(string roleCode) =>
            (await _db.Roles.AsNoTracking()
                .Where(r => r.Code == roleCode)
                .Join(_db.RolePermissions.AsNoTracking(),
                    r => r.Id, rp => rp.RoleId, (_, rp) => rp.PermissionId)
                .Join(_db.Permissions.AsNoTracking(),
                    id => id, p => p.Id, (_, p) => p.Code)
                .ToListAsync()).ToHashSet();

        var admin = await PermsOf("system-admin");
        Assert.Equal(AuthSeed.PermissionCodes.Count - 4, admin.Count);

        var driver = await PermsOf("driver");
        Assert.DoesNotContain("payments.view", driver);
        Assert.DoesNotContain("customers.balance.view", driver);
        Assert.DoesNotContain("reports.overdue.view", driver);
        // فاز B توزیع: راننده فقط سفرهای خودش را تحویل می‌دهد.
        Assert.Contains("distribution.my-trips.deliver", driver);
        Assert.DoesNotContain("orders.deliver", driver);

        var storekeeper = await PermsOf("storekeeper");
        Assert.DoesNotContain("inventory.writeoff", storekeeper);
        Assert.DoesNotContain("quarantine.release", storekeeper);
        Assert.DoesNotContain("orders.credit.approve", storekeeper);
        Assert.DoesNotContain("orders.discount.approve", storekeeper);

        var rep = await PermsOf("sales-rep");
        Assert.DoesNotContain("orders.credit.approve", rep);
        Assert.DoesNotContain("orders.discount.approve", rep);
        Assert.DoesNotContain("inventory.writeoff", rep);
        Assert.DoesNotContain("quarantine.release", rep);
        Assert.DoesNotContain("users.manage", rep);
        Assert.DoesNotContain("audit.view", rep);

        var operatorPerms = await PermsOf("operator");
        Assert.Contains("orders.create", operatorPerms);
        Assert.DoesNotContain("orders.confirm", operatorPerms);
        Assert.DoesNotContain("payments.create", operatorPerms);
    }

    [Fact]
    public async Task UserAdmin_CreateDeactivateResetAndRolePermissions()
    {
        var admin = Actor(1, "system-admin", "users.manage", "roles.manage");
        // مدیر سیستم واقعی برای قاعده‌ی آخرین مدیر لازم است.
        var bootstrap = await _auth.BootstrapAdminAsync(
            "admin", "AdminPass123", "مدیر سیستم");
        Assert.Equal(BootstrapStatus.Created, bootstrap.Status);

        var created = await _admin.CreateUserAsync(admin,
            "driver1", "راننده یک", "TempPass123", ["driver"]);
        Assert.Equal(AdminStatus.Created, created.Status);
        var duplicate = await _admin.CreateUserAsync(admin,
            "DRIVER1", "تکراری", "TempPass123", ["driver"]);
        Assert.Equal(AdminStatus.Conflict, duplicate.Status);
        var unknownRole = await _admin.CreateUserAsync(admin,
            "x1user", "کاربر", "TempPass123", ["no-such-role"]);
        Assert.Equal(AdminStatus.BadRequest, unknownRole.Status);

        // ورود و بعد غیرفعال‌سازی: نشست باطل و ورود مسدود می‌شود.
        var login = await _auth.LoginAsync("driver1", "TempPass123",
            null, null);
        Assert.Equal(AuthStatus.Ok, login.Status);
        var deactivated = await _admin.UpdateUserAsync(admin,
            created.Value!.Id, null, isActive: false, null);
        Assert.Equal(AdminStatus.Ok, deactivated.Status);
        var refresh = await _auth.RefreshAsync(
            login.Value!.RefreshToken, null, null);
        Assert.Equal(AuthStatus.Unauthorized, refresh.Status);
        var relogin = await _auth.LoginAsync("driver1", "TempPass123",
            null, null);
        Assert.Equal(AuthStatus.Unauthorized, relogin.Status);

        // بازنشانی رمز: اجبار تغییر رمز و امکان ورود با رمز موقت تازه.
        await _admin.UpdateUserAsync(admin, created.Value.Id,
            null, isActive: true, null);
        var reset = await _admin.ResetPasswordAsync(admin,
            created.Value.Id, "NewTemp123");
        Assert.Equal(AdminStatus.Ok, reset.Status);
        Assert.True(reset.Value!.MustChangePassword);

        // ماتریس مدیر سیستم ویرایش‌پذیر نیست؛ نقش دیگر هست و ممیزی دارد.
        var adminRole = await _admin.UpdateRolePermissionsAsync(admin,
            "system-admin", ["products.view"]);
        Assert.Equal(AdminStatus.BadRequest, adminRole.Status);
        var driverRole = await _admin.UpdateRolePermissionsAsync(admin,
            "driver", ["orders.view", "orders.deliver"]);
        Assert.Equal(AdminStatus.Ok, driverRole.Status);
        Assert.Equal(2, driverRole.Value!.PermissionCodes.Count);

        var actions = await _db.AuditLogs.AsNoTracking()
            .Select(a => a.Action).ToListAsync();
        Assert.Contains("users.create", actions);
        Assert.Contains("users.deactivate", actions);
        Assert.Contains("users.password.reset", actions);
        Assert.Contains("roles.permissions.update", actions);
        var (valid, _, _) = await AuditService.VerifyChainAsync(_db);
        Assert.True(valid);
    }
}
