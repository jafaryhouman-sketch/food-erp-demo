using System.Security.Claims;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Haseb.Api.Tests;

// تست‌های فاز A ممیزی امنیتی: مشاهده‌گر مالی فقط‌خواندنی، قیمت دستی
// پایین‌تر از مصوب و تخفیف مؤثر ترکیبی سفارش، سقف تخفیف صندوق با تأیید
// و دلیل، برگشت جزئی ضدتکرار صندوق و ایزولاسیون شعبه‌ای.
public class AuditPhaseATests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HasebDbContext _db;
    private static readonly SalesSettings Settings = new(10m, 10m, 48);
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public AuditPhaseATests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new HasebDbContext(new DbContextOptionsBuilder<HasebDbContext>()
            .UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private async Task<Product> AddProductAsync(decimal price = 1000)
    {
        var product = new Product
        {
            Code = "P-1", Name = "روغن مایع", Category = "مواد غذایی",
            Unit = "عدد", Price = price, IsActive = true,
            TrackBatch = true, TrackExpiry = true
        };
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return product;
    }

    private async Task<Customer> AddCustomerAsync()
    {
        var result = await CustomerService.CreateAsync(_db, new CustomerRequest(
            "C-1", "فروشگاه نمونه", CreditLimit: 1000000));
        Assert.Equal(CustomerStatus.Created, result.Status);
        return result.Customer!;
    }

    private async Task ReceiptAsync(int productId, decimal quantity)
    {
        var result = await InventoryService.CreateReceiptAsync(_db,
            new ReceiptRequest(productId, null, quantity, null, "B-1", null,
                Today.AddDays(30), null, null, null, null));
        Assert.Equal(MovementStatus.Created, result.Status);
    }

    [Fact]
    public void FinanceViewer_IsStrictlyReadOnly()
    {
        var roleCodes = AuthSeed.Roles.ToDictionary(r => r.Id, r => r.Code);
        var permissionCodes = AuthSeed.Permissions
            .ToDictionary(p => p.Id, p => p.Code);
        var viewer = AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == "finance-viewer")
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();
        Assert.NotEmpty(viewer);
        Assert.All(viewer, code => Assert.EndsWith(".view", code));
        Assert.DoesNotContain("accounting.post", viewer);
        Assert.DoesNotContain("payroll.approve", viewer);
        Assert.DoesNotContain("tax.manage", viewer);
        // تأیید تخفیف صندوق با مدیر مغازه است، نه صندوق‌دار.
        var shopManager = AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == "shop-manager")
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();
        var cashier = AuthSeed.RolePermissions
            .Where(rp => roleCodes[rp.RoleId] == "pos-cashier")
            .Select(rp => permissionCodes[rp.PermissionId]).ToArray();
        Assert.Contains("pos.discount.approve", shopManager);
        Assert.DoesNotContain("pos.discount.approve", cashier);
    }

    [Fact]
    public async Task Order_ManualPriceBelowApprovedNeedsApproval()
    {
        var product = await AddProductAsync(price: 1000);
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 20);
        var creator = new ActorContext(3, "rep", "ویزیتور",
            ["sales-rep"], ["orders.create", "orders.confirm"]);

        // قیمت دستی صفر: پیش‌نویس ساخته می‌شود ولی تأیید بدون تأیید
        // تخفیف با دلیل ممکن نیست.
        var zeroDraft = await OrderService.CreateDraftAsync(_db,
            new OrderRequest(customer.Id, null,
                [new OrderLineRequest(product.Id, 2, null, 0m)]),
            Settings, actor: creator);
        Assert.Equal(OrderResultStatus.Created, zeroDraft.Status);
        Assert.Equal(1000, zeroDraft.Order!.Lines[0].ApprovedUnitPrice);
        var rejected = await OrderService.ConfirmAsync(
            _db, zeroDraft.Order.Id, new ConfirmOrderRequest(), Settings,
            actor: creator);
        Assert.Equal(OrderResultStatus.Conflict, rejected.Status);
        Assert.True(rejected.RequiresDiscountApproval);

        // قیمت دستی کمی پایین‌تر از مصوب (در سقف تخفیف) هم تأیید می‌خواهد.
        var belowDraft = await OrderService.CreateDraftAsync(_db,
            new OrderRequest(customer.Id, null,
                [new OrderLineRequest(product.Id, 2, null, 950m)]),
            Settings, actor: creator);
        var belowRejected = await OrderService.ConfirmAsync(
            _db, belowDraft.Order!.Id, new ConfirmOrderRequest(), Settings,
            actor: creator);
        Assert.Equal(OrderResultStatus.Conflict, belowRejected.Status);
        Assert.True(belowRejected.RequiresDiscountApproval);

        // مدیر فروش با دلیل تأیید می‌کند و در ممیزی ثبت می‌شود.
        var manager = new ActorContext(7, "salesmgr", "مدیر فروش",
            ["sales-manager"], ["orders.confirm", "orders.discount.approve"]);
        var approved = await OrderService.ConfirmAsync(_db, zeroDraft.Order.Id,
            new ConfirmOrderRequest(DiscountApproved: true,
                DiscountApprovalReason: "نمونه‌ی رایگان جشنواره"),
            Settings, actor: manager);
        Assert.Equal(OrderResultStatus.Ok, approved.Status);
        Assert.True(await _db.AuditLogs.AnyAsync(
            a => a.Action == "orders.price.override"));
        Assert.True(await _db.AuditLogs.AnyAsync(
            a => a.Action == "orders.discount.approve"));
    }

    [Fact]
    public async Task Order_CombinedDiscountAboveCapNeedsApproval()
    {
        var product = await AddProductAsync(price: 1000);
        var customer = await AddCustomerAsync();
        await ReceiptAsync(product.Id, 20);
        // تخفیف ردیف ۱۰٪ + کل ۵٪ = مؤثر ۱۴٫۵٪؛ جدا هر دو در سقف‌اند.
        var draft = await OrderService.CreateDraftAsync(_db,
            new OrderRequest(customer.Id, null,
                [new OrderLineRequest(product.Id, 10, null, null, 10m)],
                OrderDiscountPercent: 5m), Settings);
        Assert.Equal(OrderResultStatus.Created, draft.Status);
        var rejected = await OrderService.ConfirmAsync(
            _db, draft.Order!.Id, new ConfirmOrderRequest(), Settings);
        Assert.Equal(OrderResultStatus.Conflict, rejected.Status);
        Assert.True(rejected.RequiresDiscountApproval);

        // مبلغ تخفیف کل بیشتر از مبلغ قابل تخفیف خطای ورودی است.
        var badAmount = await OrderService.CreateDraftAsync(_db,
            new OrderRequest(customer.Id, null,
                [new OrderLineRequest(product.Id, 1)],
                OrderDiscountAmount: 999999m), Settings);
        Assert.Equal(OrderResultStatus.BadRequest, badAmount.Status);
    }

    private static ActorContext Cashier(int? branchId = null) => new(
        5, "cashier", "صندوق‌دار", ["pos-cashier"],
        ["pos.view", "pos.sell", "pos.return", "pos.shift.manage"],
        BranchId: branchId);

    private async Task<(PosShift Shift, Product Product)> PosSetupAsync(
        decimal stock = 20)
    {
        var product = await AddProductAsync(price: 1000);
        await ReceiptAsync(product.Id, stock);
        var shift = await RetailService.OpenShiftAsync(
            _db, 0, 0, Cashier());
        Assert.NotNull(shift.Value);
        return (shift.Value!, product);
    }

    [Fact]
    public async Task Pos_DiscountAboveCapNeedsApprovalAndReason()
    {
        var (shift, product) = await PosSetupAsync();
        // ۱۰ × ۱۰۰۰ + مالیات ۱۰٪ = ۱۱۰۰۰؛ تخفیف ۲۰۰۰ یعنی ۱۸٫۲٪.
        PosSaleInput Input(string? reason, bool approved) => new(
            shift.Id, [new PosLineInput(product.Id, 10)], 20000, 0,
            DiscountAmount: 2000, DiscountReason: reason,
            DiscountApproved: approved);

        var noReason = await RetailService.SellAsync(
            _db, Input(null, false), 10m, 10m, Cashier());
        Assert.Equal(400, noReason.Status);

        var noApproval = await RetailService.SellAsync(
            _db, Input("مشتری ثابت", false), 10m, 10m, Cashier());
        Assert.Equal(403, noApproval.Status);

        // پرچم تأیید بدون دسترسی تأیید هم کافی نیست.
        var flagOnly = await RetailService.SellAsync(
            _db, Input("مشتری ثابت", true), 10m, 10m, Cashier());
        Assert.Equal(403, flagOnly.Status);

        var manager = new ActorContext(9, "shopmgr", "مدیر مغازه",
            ["shop-manager"],
            ["pos.view", "pos.sell", "pos.shift.manage",
             "pos.report.view", "pos.discount.approve"]);
        var approved = await RetailService.SellAsync(
            _db, Input("جشنواره‌ی فروش", true), 10m, 10m, manager);
        Assert.NotNull(approved.Value);
        Assert.Equal(9000, approved.Value!.Total);
        Assert.Equal("جشنواره‌ی فروش", approved.Value.DiscountReason);
        Assert.Equal(9, approved.Value.DiscountApprovedByUserId);
        Assert.True(await _db.AuditLogs.AnyAsync(
            a => a.Action == "pos.sale.create"
                && a.Reason == "جشنواره‌ی فروش"));
    }

    [Fact]
    public async Task Pos_PartialReturnIsIdempotentAndCapped()
    {
        var (shift, product) = await PosSetupAsync();
        var sale = await RetailService.SellAsync(_db,
            new PosSaleInput(shift.Id, [new PosLineInput(product.Id, 10)],
                11000, 0, IdempotencyKey: "sale-1"),
            10m, 10m, Cashier());
        Assert.NotNull(sale.Value);
        Assert.Equal(11000, sale.Value!.Total);

        var partial = await RetailService.ReturnAsync(
            _db, sale.Value.Id, shift.Id, "خرابی کالا", Cashier(),
            lines: [new PosLineInput(product.Id, 4)],
            idempotencyKey: "ret-1");
        Assert.NotNull(partial.Value);
        Assert.Equal(4400, partial.Value!.Total);

        // تکرار همان کلید همان سند را برمی‌گرداند، برگشت دوم نمی‌سازد.
        var replay = await RetailService.ReturnAsync(
            _db, sale.Value.Id, shift.Id, "خرابی کالا", Cashier(),
            lines: [new PosLineInput(product.Id, 4)],
            idempotencyKey: "ret-1");
        Assert.Equal(partial.Value.Id, replay.Value!.Id);
        Assert.Equal(1, await _db.PosSales.CountAsync(s => s.Kind == "Return"));

        // بیش از باقی‌مانده (۶) رد می‌شود.
        var excess = await RetailService.ReturnAsync(
            _db, sale.Value.Id, shift.Id, "برگشت", Cashier(),
            lines: [new PosLineInput(product.Id, 7)],
            idempotencyKey: "ret-2");
        Assert.Equal(409, excess.Status);

        // برگشت باقی‌مانده بدون ردیف، سند را کامل می‌کند و جمع برگشت‌ها
        // دقیقاً جمع فروش اصلی است.
        var rest = await RetailService.ReturnAsync(
            _db, sale.Value.Id, shift.Id, "برگشت باقی‌مانده", Cashier(),
            idempotencyKey: "ret-3");
        Assert.NotNull(rest.Value);
        Assert.Equal(6600, rest.Value!.Total);
        Assert.Equal(11000, partial.Value.Total + rest.Value.Total);

        var again = await RetailService.ReturnAsync(
            _db, sale.Value.Id, shift.Id, "دوباره", Cashier(),
            idempotencyKey: "ret-4");
        Assert.Equal(409, again.Status);

        // موجودی به حالت اول برگشته است (۲۰).
        _db.ChangeTracker.Clear();
        var physical = await _db.InventoryBalances
            .Where(b => b.ProductId == product.Id)
            .SumAsync(b => b.Quantity);
        Assert.Equal(20, physical);
    }

    [Fact]
    public async Task BranchIsolation_PosShiftAndValuationReport()
    {
        var product = await AddProductAsync();
        await ReceiptAsync(product.Id, 5);
        var warehouse = await _db.Warehouses
            .OrderBy(w => w.Id).FirstAsync(w => w.Type == WarehouseTypes.Main);

        // کاربر شعبه‌ی دیگر نمی‌تواند روی انبار این شعبه شیفت باز کند.
        var otherBranchCashier = Cashier(branchId: warehouse.BranchId + 100);
        var denied = await RetailService.OpenShiftAsync(
            _db, warehouse.Id, 0, otherBranchCashier);
        Assert.Equal(403, denied.Status);

        var ownBranchCashier = Cashier(branchId: warehouse.BranchId);
        var allowed = await RetailService.OpenShiftAsync(
            _db, warehouse.Id, 0, ownBranchCashier);
        Assert.NotNull(allowed.Value);

        // گزارش ارزش انبار برای شعبه‌ی دیگر خالی و برای شعبه‌ی خود پر است.
        var otherReport = await ReportService.InventoryValuationAsync(
            _db, branchId: warehouse.BranchId + 100);
        Assert.Empty(otherReport.Rows);
        var ownReport = await ReportService.InventoryValuationAsync(
            _db, branchId: warehouse.BranchId);
        Assert.NotEmpty(ownReport.Rows);

        // claim شعبه از توکن خوانده می‌شود.
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "5"), new Claim("name", "cashier"),
            new Claim("branch_id", warehouse.BranchId.ToString())
        ]));
        var actor = ActorContext.FromPrincipal(principal);
        Assert.Equal(warehouse.BranchId, actor!.BranchId);
        Assert.True(actor.CanAccessBranch(warehouse.BranchId));
        Assert.False(actor.CanAccessBranch(warehouse.BranchId + 1));
    }
}
