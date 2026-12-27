using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// درگاه مشتری: حساب نقش «مشتری» فقط داده‌ی مشتریِ وصل به خودش را
// می‌بیند. اجبار 403 روی endpointهای داخلی از همان سیاست perm توکن
// می‌آید (RequirePermission در Program.cs)؛ اینجا ماتریس دسترسی،
// پروفایل ورود و جداسازی داده در سرویس درگاه ثابت می‌شود.
public class CustomerPortalTests : IDisposable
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

    // شناسه‌ی مدیر با کاربر ساخته‌شده (نخستین کاربر، شناسه ۱) یکی نیست
    // تا قاعده‌ی «خودت را غیرفعال نکن» جلوی غیرفعال‌سازی کاربر درگاه را نگیرد.
    private static readonly ActorContext AdminActor = new(
        999, "admin", "مدیر سیستم", ["system-admin"], ["users.manage", "roles.manage"]);

    public CustomerPortalTests()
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

    // دو مشتری با سفارش و فاکتور جدا؛ مبالغ متفاوت تا نشت داده معلوم شود.
    private async Task<(Customer A, Customer B)> SeedCustomersAsync()
    {
        var company = new Company { Name = "شرکت نمونه" };
        _db.Companies.Add(company);
        await _db.SaveChangesAsync();
        var branch = new Branch { CompanyId = company.Id, Name = "شعبه اصلی" };
        _db.Branches.Add(branch);
        await _db.SaveChangesAsync();
        var warehouse = new Warehouse
        {
            BranchId = branch.Id, Code = "MAIN", Name = "انبار اصلی",
            Type = WarehouseTypes.Main, IsActive = true
        };
        var product = new Product
        {
            Code = "P-1", Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = 100000, IsActive = true
        };
        _db.Warehouses.Add(warehouse);
        _db.Products.Add(product);
        await _db.SaveChangesAsync();

        async Task<Customer> MakeCustomer(
            string code, string name, decimal invoiceTotal, decimal paid)
        {
            var customer = new Customer
            {
                BranchId = branch.Id, Code = code, Name = name,
                Type = CustomerTypes.Retail, City = "تهران",
                CreditLimit = 1000000, PaymentTermsDays = 30,
                IsActive = true
            };
            _db.Customers.Add(customer);
            await _db.SaveChangesAsync();

            var order = new SalesOrder
            {
                OrderNumber = $"SO-{code}", CustomerId = customer.Id,
                WarehouseId = warehouse.Id,
                Status = SalesOrderStatuses.Delivered,
                Subtotal = invoiceTotal, GrandTotal = invoiceTotal
            };
            _db.SalesOrders.Add(order);
            await _db.SaveChangesAsync();
            var line = new SalesOrderLine
            {
                SalesOrderId = order.Id, ProductId = product.Id,
                Quantity = 1, Unit = "عدد", BaseQuantity = 1,
                UnitPrice = invoiceTotal, PriceSource = "BasePrice",
                LineSubtotal = invoiceTotal, LineTotal = invoiceTotal,
                DeliveredQuantity = 1
            };
            _db.SalesOrderLines.Add(line);
            var delivery = new SalesDelivery
            {
                DeliveryNumber = $"DL-{code}", SalesOrderId = order.Id,
                CustomerId = customer.Id, DeliveredAt = DateTime.UtcNow
            };
            _db.SalesDeliveries.Add(delivery);
            await _db.SaveChangesAsync();

            var invoice = new SalesInvoice
            {
                InvoiceNumber = $"INV-{code}", CustomerId = customer.Id,
                SalesOrderId = order.Id, SalesDeliveryId = delivery.Id,
                IssuedAt = DateTime.UtcNow,
                DueDate = DateTime.UtcNow.AddDays(30),
                PaymentTermsDays = 30,
                Subtotal = invoiceTotal, GrandTotal = invoiceTotal
            };
            _db.SalesInvoices.Add(invoice);
            await _db.SaveChangesAsync();
            _db.SalesInvoiceLines.Add(new SalesInvoiceLine
            {
                SalesInvoiceId = invoice.Id, SalesOrderLineId = line.Id,
                ProductId = product.Id, Quantity = 1,
                UnitPrice = invoiceTotal, LineSubtotal = invoiceTotal,
                LineTotal = invoiceTotal
            });
            if (paid > 0)
            {
                var payment = new CustomerPayment
                {
                    PaymentNumber = $"PAY-{code}", CustomerId = customer.Id,
                    Amount = paid, Method = PaymentMethods.Cash,
                    PaymentDate = DateTime.UtcNow
                };
                _db.CustomerPayments.Add(payment);
                await _db.SaveChangesAsync();
                _db.PaymentAllocations.Add(new PaymentAllocation
                {
                    CustomerPaymentId = payment.Id,
                    SalesInvoiceId = invoice.Id, Amount = paid
                });
            }
            await _db.SaveChangesAsync();
            return customer;
        }

        var a = await MakeCustomer("C-A", "فروشگاه الف", 110000, 10000);
        var b = await MakeCustomer("C-B", "فروشگاه ب", 220000, 0);
        return (a, b);
    }

    private async Task<AdminUserView> CreatePortalUserAsync(
        string username, int customerId)
    {
        var result = await _admin.CreateUserAsync(AdminActor, username,
            "کاربر درگاه", "PortalPass123", ["customer-portal"], customerId);
        Assert.Equal(AdminStatus.Created, result.Status);
        return result.Value!;
    }

    [Fact]
    public async Task Seed_PortalRoleHasOnlyPortalPermissions()
    {
        var roles = await _db.Roles.AsNoTracking().ToListAsync();
        var perms = await _db.Permissions.AsNoTracking()
            .ToDictionaryAsync(p => p.Id, p => p.Code);
        var grants = (await _db.RolePermissions.AsNoTracking().ToListAsync())
            .GroupBy(rp => roles.Single(r => r.Id == rp.RoleId).Code)
            .ToDictionary(g => g.Key,
                g => g.Select(rp => perms[rp.PermissionId]).ToHashSet());

        Assert.Equal(
            new HashSet<string>
            {
                "portal.me.view", "portal.orders.view",
                "portal.invoices.view", "portal.balance.view"
            },
            grants["customer-portal"]);
        // هیچ نقش دیگری (مدیر سیستم هم) دسترسی درگاه ندارد و نقش مشتری
        // هیچ دسترسی داخلی ندارد.
        foreach (var (role, codes) in grants)
        {
            if (role == "customer-portal") continue;
            Assert.DoesNotContain(codes,
                c => c.StartsWith("portal.", StringComparison.Ordinal));
        }
        Assert.DoesNotContain("orders.view", grants["customer-portal"]);
        Assert.DoesNotContain("customers.view", grants["customer-portal"]);
        Assert.DoesNotContain("invoices.view", grants["customer-portal"]);
        Assert.DoesNotContain("users.manage", grants["customer-portal"]);
    }

    [Fact]
    public async Task PortalUser_SeesOnlyOwnCustomerData()
    {
        var (a, b) = await SeedCustomersAsync();
        var userA = await CreatePortalUserAsync("customer.a", a.Id);
        var userB = await CreatePortalUserAsync("customer.b", b.Id);
        Assert.Equal(a.Id, userA.CustomerId);
        Assert.Equal("C-A", userA.CustomerCode);

        var me = await PortalService.GetMeAsync(_db, userA.Id);
        Assert.Equal(PortalStatus.Ok, me.Status);
        Assert.Equal(a.Id, me.Value!.CustomerId);
        Assert.Equal("فروشگاه الف", me.Value.CustomerName);

        var orders = await PortalService.GetOrdersAsync(_db, userA.Id);
        Assert.Equal(PortalStatus.Ok, orders.Status);
        var order = Assert.Single(orders.Value!);
        Assert.Equal("SO-C-A", order.OrderNumber);
        Assert.Equal(110000, order.GrandTotal);

        var invoices = await PortalService.GetInvoicesAsync(_db, userA.Id);
        var invoice = Assert.Single(invoices.Value!);
        Assert.Equal("INV-C-A", invoice.InvoiceNumber);
        Assert.Equal(10000, invoice.AmountPaid);
        Assert.Equal(100000, invoice.AmountRemaining);
        Assert.Equal(InvoiceStatuses.PartiallyPaid, invoice.Status);

        var balance = await PortalService.GetBalanceAsync(_db, userA.Id);
        Assert.Equal(PortalStatus.Ok, balance.Status);
        Assert.Equal(a.Id, balance.Value!.CustomerId);
        Assert.Equal(100000, balance.Value.Balance);

        // مشتری ب فقط سندهای خودش را می‌بیند؛ هیچ ردی از الف نیست.
        var ordersB = await PortalService.GetOrdersAsync(_db, userB.Id);
        Assert.Equal("SO-C-B", Assert.Single(ordersB.Value!).OrderNumber);
        var invoicesB = await PortalService.GetInvoicesAsync(_db, userB.Id);
        Assert.Equal("INV-C-B",
            Assert.Single(invoicesB.Value!).InvoiceNumber);
        var balanceB = await PortalService.GetBalanceAsync(_db, userB.Id);
        Assert.Equal(220000, balanceB.Value!.Balance);
    }

    [Fact]
    public async Task StaffAndAdmin_WithoutCustomerLink_AreForbiddenInPortal()
    {
        var (a, _) = await SeedCustomersAsync();
        var staff = await _admin.CreateUserAsync(AdminActor, "sales.one",
            "کارشناس فروش", "SalesPass123", ["sales-rep"]);
        Assert.Equal(AdminStatus.Created, staff.Status);
        var admin = await _admin.CreateUserAsync(AdminActor, "admin.one",
            "مدیر", "AdminPass123", ["system-admin"]);
        Assert.Equal(AdminStatus.Created, admin.Status);
        Assert.Null(staff.Value!.CustomerId);

        foreach (var userId in new[] { staff.Value!.Id, admin.Value!.Id })
        {
            var me = await PortalService.GetMeAsync(_db, userId);
            Assert.Equal(PortalStatus.Forbidden, me.Status);
            Assert.Equal("portal_not_linked", me.Code);
            Assert.Equal(PortalStatus.Forbidden,
                (await PortalService.GetOrdersAsync(_db, userId)).Status);
            Assert.Equal(PortalStatus.Forbidden,
                (await PortalService.GetInvoicesAsync(_db, userId)).Status);
            Assert.Equal(PortalStatus.Forbidden,
                (await PortalService.GetBalanceAsync(_db, userId)).Status);
        }
        _ = a;
    }

    [Fact]
    public async Task PortalLoginProfile_HasOnlyPortalPermissionsAndCustomerId()
    {
        var (a, _) = await SeedCustomersAsync();
        await CreatePortalUserAsync("customer.a", a.Id);

        var login = await _auth.LoginAsync(
            "customer.a", "PortalPass123", null, null);
        Assert.Equal(AuthStatus.Ok, login.Status);
        var profile = login.Value!.User;
        Assert.Equal(a.Id, profile.CustomerId);
        Assert.Contains(profile.Roles, r => r.Code == "customer-portal");
        Assert.Equal(4, profile.Permissions.Count);
        Assert.All(profile.Permissions,
            p => Assert.StartsWith("portal.", p));
        // endpointهای داخلی با RequirePermission روی همین دسترسی‌ها
        // محافظت می‌شوند؛ نبودنشان یعنی 403 برای مشتری.
        foreach (var staffPermission in new[]
                 {
                     "orders.view", "customers.view", "invoices.view",
                     "customers.balance.view", "products.view",
                     "inventory.view", "users.manage", "payments.view"
                 })
            Assert.DoesNotContain(staffPermission, profile.Permissions);
    }

    [Fact]
    public async Task CreateUser_PortalLinkRulesEnforced()
    {
        var (a, _) = await SeedCustomersAsync();

        var noCustomer = await _admin.CreateUserAsync(AdminActor,
            "portal.none", "بدون مشتری", "PortalPass123",
            ["customer-portal"]);
        Assert.Equal(AdminStatus.BadRequest, noCustomer.Status);
        Assert.Equal("portal_customer_required", noCustomer.Code);

        var mixed = await _admin.CreateUserAsync(AdminActor,
            "portal.mixed", "ترکیبی", "PortalPass123",
            ["customer-portal", "sales-rep"], a.Id);
        Assert.Equal(AdminStatus.BadRequest, mixed.Status);
        Assert.Equal("portal_role_exclusive", mixed.Code);

        var staffLinked = await _admin.CreateUserAsync(AdminActor,
            "staff.linked", "کارمند وصل", "SalesPass123",
            ["sales-rep"], a.Id);
        Assert.Equal(AdminStatus.BadRequest, staffLinked.Status);
        Assert.Equal("portal_customer_not_allowed", staffLinked.Code);

        var missing = await _admin.CreateUserAsync(AdminActor,
            "portal.missing", "مشتری ناموجود", "PortalPass123",
            ["customer-portal"], 999999);
        Assert.Equal(AdminStatus.BadRequest, missing.Status);
        Assert.Equal("customer_not_found", missing.Code);

        var inactive = await CustomerService.SetActiveAsync(
            _db, a.Id, isActive: false);
        Assert.Equal(CustomerStatus.Ok, inactive.Status);
        var inactiveLink = await _admin.CreateUserAsync(AdminActor,
            "portal.inactive", "مشتری غیرفعال", "PortalPass123",
            ["customer-portal"], a.Id);
        Assert.Equal(AdminStatus.BadRequest, inactiveLink.Status);
        Assert.Equal("customer_inactive", inactiveLink.Code);
    }

    [Fact]
    public async Task UpdateUser_RoleChangeClearsLink_AndPortalRoleImmutable()
    {
        var (a, b) = await SeedCustomersAsync();
        var user = await CreatePortalUserAsync("customer.a", a.Id);

        // عوض‌کردن مشتریِ وصل بدون تغییر نقش.
        var relinked = await _admin.UpdateUserAsync(AdminActor, user.Id,
            null, null, null, b.Id);
        Assert.Equal(AdminStatus.Ok, relinked.Status);
        Assert.Equal(b.Id, relinked.Value!.CustomerId);
        var me = await PortalService.GetMeAsync(_db, user.Id);
        Assert.Equal(b.Id, me.Value!.CustomerId);

        // نقش داخلی تازه یعنی قطع اتصال درگاه.
        var staff = await _admin.UpdateUserAsync(AdminActor, user.Id,
            null, null, ["operator"]);
        Assert.Equal(AdminStatus.Ok, staff.Status);
        Assert.Null(staff.Value!.CustomerId);
        Assert.Equal(PortalStatus.Forbidden,
            (await PortalService.GetMeAsync(_db, user.Id)).Status);

        // نقش مشتری و دسترسی‌های درگاه قابل واگذاری/ویرایش نیستند.
        var editPortal = await _admin.UpdateRolePermissionsAsync(
            AdminActor, "customer-portal", ["portal.me.view", "orders.view"]);
        Assert.Equal(AdminStatus.BadRequest, editPortal.Status);
        Assert.Equal("portal_role_immutable", editPortal.Code);

        var grantPortal = await _admin.UpdateRolePermissionsAsync(
            AdminActor, "sales-rep", ["orders.view", "portal.orders.view"]);
        Assert.Equal(AdminStatus.BadRequest, grantPortal.Status);
        Assert.Equal("portal_permission_reserved", grantPortal.Code);

        var customRole = await _admin.CreateRoleAsync(AdminActor,
            "portal-clone", "بدل درگاه", null, ["portal.orders.view"]);
        Assert.Equal(AdminStatus.BadRequest, customRole.Status);
        Assert.Equal("portal_permission_reserved", customRole.Code);
    }

    [Fact]
    public async Task InactiveCustomerOrUser_LosesPortalAccess()
    {
        var (a, _) = await SeedCustomersAsync();
        var user = await CreatePortalUserAsync("customer.a", a.Id);
        Assert.Equal(PortalStatus.Ok,
            (await PortalService.GetMeAsync(_db, user.Id)).Status);

        await CustomerService.SetActiveAsync(_db, a.Id, isActive: false);
        var denied = await PortalService.GetOrdersAsync(_db, user.Id);
        Assert.Equal(PortalStatus.Forbidden, denied.Status);
        Assert.Equal("portal_customer_inactive", denied.Code);

        await CustomerService.SetActiveAsync(_db, a.Id, isActive: true);
        var deactivated = await _admin.UpdateUserAsync(AdminActor, user.Id,
            null, false, null);
        Assert.Equal(AdminStatus.Ok, deactivated.Status);
        Assert.Equal(PortalStatus.Forbidden,
            (await PortalService.GetMeAsync(_db, user.Id)).Status);
    }

    [Fact]
    public async Task CustomerWithPortalUser_CannotBeDeleted()
    {
        var (a, _) = await SeedCustomersAsync();
        await CreatePortalUserAsync("customer.a", a.Id);
        var result = await CustomerService.DeleteAsync(_db, a.Id);
        Assert.Equal(CustomerStatus.Conflict, result.Status);
    }
}
