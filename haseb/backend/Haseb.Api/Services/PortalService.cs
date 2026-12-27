using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// درگاه مشتری (حساب کاربری خودِ مشتری): کاربر نقش «مشتری»
// (customer-portal) فقط داده‌ی همان مشتری‌ای را می‌بیند که حسابش به آن
// وصل است (AppUser.CustomerId). اتصال در هر درخواست از دیتابیس خوانده
// می‌شود، نه از ادعای توکن، تا قطع اتصال یا غیرفعال‌سازی مشتری بی‌درنگ
// اثر کند. هیچ پارامتر مشتری از کلاینت پذیرفته نمی‌شود؛ پس دیدن داده‌ی
// مشتری دیگر از نظر ساختاری ممکن نیست. همه‌ی خروجی‌ها فقط خواندنی‌اند.
public enum PortalStatus { Ok, Forbidden, NotFound }

public sealed record PortalResult<T>(
    PortalStatus Status, T? Value, string? Error, string? Code)
{
    public static PortalResult<T> Success(T value) =>
        new(PortalStatus.Ok, value, null, null);
    public static PortalResult<T> Fail(
        PortalStatus status, string error, string code) =>
        new(status, default, error, code);
}

public sealed record PortalProfile(
    int UserId, string Username, string DisplayName,
    int CustomerId, string CustomerCode, string CustomerName,
    string CustomerType, string CustomerTypeLabel,
    string? ContactName, string? Phone, string? City, string? Address,
    decimal CreditLimit, int PaymentTermsDays, bool CustomerIsActive);

public sealed record PortalOrderLine(
    int Id, int ProductId, string? ProductCode, string? ProductName,
    string? BaseUnit, decimal Quantity, string Unit, decimal BaseQuantity,
    decimal UnitPrice, decimal DiscountPercent, decimal LineTotal,
    decimal DeliveredQuantity, decimal ReturnedQuantity);

public sealed record PortalOrder(
    int Id, string OrderNumber, string Status, string StatusLabel,
    decimal Subtotal, decimal DiscountTotal, decimal TaxTotal,
    decimal GrandTotal, DateTime CreatedAt, DateTime? ConfirmedAt,
    DateTime? CompletedAt, DateTime? CancelledAt,
    IReadOnlyList<PortalOrderLine> Lines);

public sealed record PortalInvoiceLine(
    int Id, int ProductId, string? ProductCode, string? ProductName,
    string? BaseUnit, decimal Quantity, decimal UnitPrice,
    decimal DiscountPercent, decimal LineTotal);

public sealed record PortalInvoice(
    int Id, string InvoiceNumber, int SalesOrderId, string? OrderNumber,
    DateTime IssuedAt, DateTime DueDate, int PaymentTermsDays,
    decimal Subtotal, decimal DiscountTotal, decimal TaxTotal,
    decimal GrandTotal, decimal AmountPaid, decimal AmountRemaining,
    string Status, string StatusLabel,
    IReadOnlyList<PortalInvoiceLine> Lines);

public static class PortalService
{
    public const string CustomerRoleCode = "customer-portal";

    private const string NotLinkedError =
        "حساب شما به هیچ مشتری‌ای وصل نیست؛ با شرکت تماس بگیرید.";
    private const string InactiveCustomerError =
        "حساب مشتری شما غیرفعال است؛ با شرکت تماس بگیرید.";

    // مشتریِ وصل به کاربر واردشده؛ خالی یعنی دسترسی درگاه ندارد.
    // کاربر غیرفعال یا مشتری حذف‌شده/غیرفعال هم درگاه ندارد.
    private static async Task<(AppUser? User, Customer? Customer)>
        ResolveAsync(HasebDbContext db, int userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || !user.IsActive || user.CustomerId is null)
            return (user, null);
        var customer = await db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == user.CustomerId.Value, ct);
        return (user, customer);
    }

    private static PortalResult<T> Denied<T>(Customer? customer) =>
        customer is { IsActive: false }
            ? PortalResult<T>.Fail(PortalStatus.Forbidden,
                InactiveCustomerError, "portal_customer_inactive")
            : PortalResult<T>.Fail(PortalStatus.Forbidden,
                NotLinkedError, "portal_not_linked");

    public static async Task<PortalResult<PortalProfile>> GetMeAsync(
        HasebDbContext db, int userId, CancellationToken ct = default)
    {
        var (user, customer) = await ResolveAsync(db, userId, ct);
        if (user is null || customer is null || !customer.IsActive)
            return Denied<PortalProfile>(customer);
        return PortalResult<PortalProfile>.Success(new PortalProfile(
            user.Id, user.Username, user.DisplayName,
            customer.Id, customer.Code, customer.Name,
            customer.Type, CustomerTypes.Label(customer.Type),
            customer.ContactName, customer.Phone, customer.City,
            customer.Address, customer.CreditLimit,
            customer.PaymentTermsDays, customer.IsActive));
    }

    public static async Task<PortalResult<List<PortalOrder>>> GetOrdersAsync(
        HasebDbContext db, int userId, int page = 1, int pageSize = 100,
        CancellationToken ct = default)
    {
        var (_, customer) = await ResolveAsync(db, userId, ct);
        if (customer is null || !customer.IsActive)
            return Denied<List<PortalOrder>>(customer);
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 500);
        var orders = await db.SalesOrders.AsNoTracking()
            .Include(o => o.Lines).ThenInclude(l => l.Product)
            // فقط سفارش‌های خودِ مشتری؛ شناسه از اتصال حساب می‌آید.
            .Where(o => o.CustomerId == customer.Id)
            .OrderByDescending(o => o.Id)
            .Skip((safePage - 1) * safePageSize).Take(safePageSize)
            .ToListAsync(ct);
        return PortalResult<List<PortalOrder>>.Success(orders.Select(o =>
            new PortalOrder(
                o.Id, o.OrderNumber, o.Status,
                SalesOrderStatuses.Label(o.Status),
                o.Subtotal, o.LineDiscountTotal + o.OrderDiscountTotal,
                o.TaxTotal, o.GrandTotal, o.CreatedAt, o.ConfirmedAt,
                o.CompletedAt, o.CancelledAt,
                o.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id)
                    .Select(l => new PortalOrderLine(
                        l.Id, l.ProductId, l.Product?.Code, l.Product?.Name,
                        l.Product?.Unit, l.Quantity, l.Unit, l.BaseQuantity,
                        l.UnitPrice, l.DiscountPercent, l.LineTotal,
                        l.DeliveredQuantity, l.ReturnedQuantity))
                    .ToList())).ToList());
    }

    public static async Task<PortalResult<List<PortalInvoice>>>
        GetInvoicesAsync(
            HasebDbContext db, int userId, int page = 1, int pageSize = 100,
            CancellationToken ct = default)
    {
        var (_, customer) = await ResolveAsync(db, userId, ct);
        if (customer is null || !customer.IsActive)
            return Denied<List<PortalInvoice>>(customer);
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 500);
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Include(i => i.SalesOrder)
            .Include(i => i.Lines).ThenInclude(l => l.Product)
            .Where(i => i.CustomerId == customer.Id)
            .OrderByDescending(i => i.Id)
            .Skip((safePage - 1) * safePageSize).Take(safePageSize)
            .ToListAsync(ct);
        // وضعیت و مانده‌ی فاکتور از همان محاسبه‌ی فاکتورهای داخلی می‌آید
        // تا عدد درگاه با عدد شرکت یکی باشد.
        var summaries = await FulfillmentService.SummarizeInvoicesAsync(
            db, invoices, ct);
        return PortalResult<List<PortalInvoice>>.Success(summaries.Select(s =>
            new PortalInvoice(
                s.Invoice.Id, s.Invoice.InvoiceNumber,
                s.Invoice.SalesOrderId, s.Invoice.SalesOrder?.OrderNumber,
                s.Invoice.IssuedAt, s.Invoice.DueDate,
                s.Invoice.PaymentTermsDays, s.Invoice.Subtotal,
                s.Invoice.LineDiscountTotal + s.Invoice.OrderDiscountTotal,
                s.Invoice.TaxTotal, s.Invoice.GrandTotal,
                s.AmountPaid, s.AmountRemaining, s.Status, s.StatusLabel,
                s.Invoice.Lines.OrderBy(l => l.Id)
                    .Select(l => new PortalInvoiceLine(
                        l.Id, l.ProductId, l.Product?.Code, l.Product?.Name,
                        l.Product?.Unit, l.Quantity, l.UnitPrice,
                        l.DiscountPercent, l.LineTotal))
                    .ToList())).ToList());
    }

    public static async Task<PortalResult<CustomerBalance>> GetBalanceAsync(
        HasebDbContext db, int userId, CancellationToken ct = default)
    {
        var (_, customer) = await ResolveAsync(db, userId, ct);
        if (customer is null || !customer.IsActive)
            return Denied<CustomerBalance>(customer);
        var balance = await CustomerService.GetBalanceAsync(
            db, customer.Id, ct);
        return balance is null
            ? Denied<CustomerBalance>(null)
            : PortalResult<CustomerBalance>.Success(balance);
    }
}
