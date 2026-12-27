using System.Security.Claims;
using Haseb.Api.Data;
using Haseb.Api.Services;

namespace Haseb.Api;

// درگاه مشتری: چهار endpoint فقط خواندنی زیر /api/v1/portal که فقط
// داده‌ی مشتریِ وصل به حساب واردشده را برمی‌گردانند. دو لایه محافظت:
// ۱) دسترسی عملیاتی portal.* روی هر endpoint (نقش «مشتری» تنها نقش
//    دارای این دسترسی‌هاست و به هیچ endpoint داخلی دسترسی ندارد)؛
// ۲) PortalService مشتری را از اتصال حساب در دیتابیس می‌خواند و هیچ
//    شناسه‌ی مشتری از کلاینت نمی‌گیرد، پس داده‌ی مشتری دیگر قابل
//    درخواست نیست. کاربر داخلیِ بدون اتصال مشتری 403 می‌گیرد.
public static class PortalEndpoints
{
    private static int CurrentUserId(ClaimsPrincipal principal) =>
        int.TryParse(principal.FindFirstValue("sub"), out var id) ? id : 0;

    private static IResult PortalError<T>(PortalResult<T> result) =>
        Results.Json(
            new { error = result.Error, code = result.Code },
            statusCode: result.Status == PortalStatus.NotFound
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status403Forbidden);

    public static void MapPortalEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/portal/me", async (
            HasebDbContext db, ClaimsPrincipal principal,
            CancellationToken cancellationToken) =>
        {
            var result = await PortalService.GetMeAsync(
                db, CurrentUserId(principal), cancellationToken);
            return result.Value is null
                ? PortalError(result)
                : Results.Ok(result.Value);
        }).RequireAuthorization("perm:portal.me.view");

        app.MapGet("/api/v1/portal/orders", async (
            int? page, int? pageSize, HasebDbContext db,
            ClaimsPrincipal principal,
            CancellationToken cancellationToken) =>
        {
            var result = await PortalService.GetOrdersAsync(
                db, CurrentUserId(principal), page ?? 1, pageSize ?? 100,
                cancellationToken);
            return result.Value is null
                ? PortalError(result)
                : Results.Ok(new
                {
                    items = result.Value,
                    total = result.Value.Count,
                    page = Math.Max(1, page ?? 1),
                    pageSize = Math.Clamp(pageSize ?? 100, 1, 500)
                });
        }).RequireAuthorization("perm:portal.orders.view");

        app.MapGet("/api/v1/portal/invoices", async (
            int? page, int? pageSize, HasebDbContext db,
            ClaimsPrincipal principal,
            CancellationToken cancellationToken) =>
        {
            var result = await PortalService.GetInvoicesAsync(
                db, CurrentUserId(principal), page ?? 1, pageSize ?? 100,
                cancellationToken);
            return result.Value is null
                ? PortalError(result)
                : Results.Ok(new
                {
                    items = result.Value,
                    total = result.Value.Count,
                    page = Math.Max(1, page ?? 1),
                    pageSize = Math.Clamp(pageSize ?? 100, 1, 500),
                    openTotal = result.Value.Sum(i => i.AmountRemaining),
                    overdueTotal = result.Value
                        .Where(i => i.Status == "Overdue")
                        .Sum(i => i.AmountRemaining),
                    overdueCount = result.Value
                        .Count(i => i.Status == "Overdue")
                });
        }).RequireAuthorization("perm:portal.invoices.view");

        app.MapGet("/api/v1/portal/balance", async (
            HasebDbContext db, ClaimsPrincipal principal,
            CancellationToken cancellationToken) =>
        {
            var result = await PortalService.GetBalanceAsync(
                db, CurrentUserId(principal), cancellationToken);
            return result.Value is null
                ? PortalError(result)
                : Results.Ok(result.Value);
        }).RequireAuthorization("perm:portal.balance.view");
    }
}
