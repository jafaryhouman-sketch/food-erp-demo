using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// آستانه‌های هشدار انبار (فاز ۵ سند طراحی، بخش ۶). مقدار پیش‌فرض از تنظیمات
// خوانده می‌شود و در هر درخواست قابل بازنویسی است:
//   Inventory:NearExpiryAlertDays            (پیش‌فرض ۳۰ روز)
//   Inventory:ReservationExpiringAlertHours  (پیش‌فرض ۱۲ ساعت)
//   Inventory:StaleTransferAlertDays         (پیش‌فرض ۳ روز)
public record AlertThresholds(
    int NearExpiryDays = 30,
    double ReservationExpiringWithinHours = 12,
    double TransferStaleDays = 3);

public static class AlertTypes
{
    public const string NearExpiry = "NearExpiry";
    public const string ExpiredPending = "ExpiredPending";
    public const string LowAvailableStock = "LowAvailableStock";
    public const string ReservationExpiring = "ReservationExpiring";
    public const string StaleTransfer = "StaleTransfer";

    public static readonly string[] All =
        { NearExpiry, ExpiredPending, LowAvailableStock, ReservationExpiring, StaleTransfer };

    public static string Label(string type) => type switch
    {
        NearExpiry => "نزدیک انقضا",
        ExpiredPending => "منقضی تعیین‌تکلیف‌نشده",
        LowAvailableStock => "کمبود موجودی قابل فروش",
        ReservationExpiring => "رزرو در آستانه انقضا",
        StaleTransfer => "انتقال در راه طولانی",
        _ => type
    };
}

public static class AlertSeverities
{
    public const string Info = "info";
    public const string Warning = "warning";
    public const string Critical = "critical";

    public static readonly string[] All = { Critical, Warning, Info };

    public static int Rank(string severity) => severity switch
    {
        Critical => 0,
        Warning => 1,
        _ => 2
    };

    public static string Label(string severity) => severity switch
    {
        Critical => "بحرانی",
        Warning => "هشدار",
        _ => "اطلاع"
    };
}

// یک قلم داخل هشدار رزرو/انتقال تا رابط کاربری بدون درخواست اضافه جزئیات را نشان دهد.
public record AlertItem(
    int ProductId,
    string? ProductCode,
    string? ProductName,
    string? Unit,
    int? StockBatchId,
    string? BatchCode,
    DateOnly? ExpiryDate,
    decimal Quantity);

public record InventoryAlert(
    string Type,
    string TypeLabel,
    string Severity,
    string SeverityLabel,
    string Title,
    string Message,
    // موجودیت اصلی هشدار برای رفتن به نمای مربوط در رابط کاربری.
    int? WarehouseId = null,
    string? WarehouseName = null,
    string? WarehouseType = null,
    int? ProductId = null,
    string? ProductCode = null,
    string? ProductName = null,
    string? Unit = null,
    int? StockBatchId = null,
    string? BatchCode = null,
    DateOnly? ExpiryDate = null,
    int? DaysToExpiry = null,
    decimal? Quantity = null,
    decimal? PhysicalQuantity = null,
    decimal? ReservedQuantity = null,
    decimal? AvailableQuantity = null,
    decimal? ExpiredQuantity = null,
    decimal? MinimumQuantity = null,
    int? ReservationId = null,
    DateTime? ReservationExpiresAt = null,
    double? HoursToReservationExpiry = null,
    int? TransferId = null,
    string? TransferStatus = null,
    int? FromWarehouseId = null,
    string? FromWarehouseName = null,
    int? ToWarehouseId = null,
    string? ToWarehouseName = null,
    DateTime? ShippedAt = null,
    double? AgeDays = null,
    decimal? RemainingQuantity = null,
    IReadOnlyList<AlertItem>? Items = null);

public record InventoryAlertReport(
    DateTime GeneratedAt,
    AlertThresholds Thresholds,
    IReadOnlyDictionary<string, int> CountsByType,
    IReadOnlyDictionary<string, int> CountsBySeverity,
    IReadOnlyList<InventoryAlert> Alerts);

public enum FefoSuggestionStatus
{
    Ok,
    NotFound,
    BadRequest
}

public record FefoSuggestionLine(
    int StockBatchId,
    string BatchCode,
    DateOnly? ExpiryDate,
    int? DaysToExpiry,
    bool IsLegacyBatch,
    bool IsReturnBatch,
    decimal PhysicalQuantity,
    decimal ReservedQuantity,
    decimal AvailableQuantity,
    decimal SuggestedQuantity);

public record FefoSuggestion(
    int WarehouseId,
    string WarehouseName,
    int ProductId,
    string ProductCode,
    string ProductName,
    string BaseUnit,
    decimal RequestedQuantity,
    string RequestedUnit,
    decimal RequestedBaseQuantity,
    decimal AvailableQuantity,
    decimal AllocatedQuantity,
    decimal ShortfallQuantity,
    bool IsFullyCovered,
    IReadOnlyList<FefoSuggestionLine> Lines);

public record FefoSuggestionResult(
    FefoSuggestionStatus Status,
    FefoSuggestion? Suggestion = null,
    string? Error = null);

/// <summary>
/// هشدارهای انبار و پیشنهاد تخصیص FEFO (فاز ۵ سند طراحی).
/// هشدارها فقط خواندنی‌اند و از روی مانده‌ها، رزروها و انتقال‌های موجود
/// محاسبه می‌شوند؛ هیچ سندی ساخته نمی‌شود. قواعد:
/// - نزدیک انقضا: بچ دارای موجودی در انبار اصلی که تا آستانه روز آینده
///   منقضی می‌شود و هنوز منقضی نشده است (۷ روز یا کمتر بحرانی، ۱۴ روز یا
///   کمتر هشدار، وگرنه اطلاع).
/// - منقضی تعیین‌تکلیف‌نشده: بچ منقضی دارای موجودی در انبار اصلی یا
///   قرنطینه که هنوز سند حذف انقضا ندارد (بحرانی). موجودی در راه اینجا
///   نمی‌آید چون سند حذف روی آن ثبت نمی‌شود؛ هنگام رسید دیده می‌شود.
/// - کمبود موجودی قابل فروش: موجودی قابل فروش (فیزیکی منهای رزروشده روی
///   بچ‌های منقضی‌نشده‌ی انبار اصلی) کمتر یا مساوی حداقل همان انبار است و
///   حداقل بزرگ‌تر از صفر تعریف شده است (قابل فروش صفر یا کمتر بحرانی).
/// - رزرو در آستانه انقضا: رزرو فعال/مصرف جزئی که مهلتش در بازه آستانه
///   ساعت آینده تمام می‌شود (۲ ساعت یا کمتر بحرانی، ۶ ساعت یا کمتر هشدار).
/// - انتقال در راه طولانی: انتقال ارسال‌شده و کامل دریافت‌نشده که از
///   آستانه روز بیشتر در راه مانده است (دو برابر آستانه یا بیشتر بحرانی).
/// </summary>
public static class InventoryAlertService
{
    public static async Task<InventoryAlertReport> GetAlertsAsync(
        HasebDbContext db, AlertThresholds thresholds,
        CancellationToken cancellationToken = default)
    {
        // رزرو منقضی پیش از محاسبه آزاد می‌شود تا موجودی قابل فروش درست باشد.
        await ReservationService.ExpireOverdueAsync(db, null, cancellationToken);

        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var alerts = new List<InventoryAlert>();

        var balances = await db.InventoryBalances.AsNoTracking()
            .Include(b => b.Warehouse)
            .Include(b => b.Product)
            .Include(b => b.StockBatch)
            .ToListAsync(cancellationToken);

        AddExpiryAlerts(alerts, balances, today, thresholds.NearExpiryDays);
        await AddLowAvailableAlertsAsync(db, alerts, balances, today, cancellationToken);
        await AddReservationAlertsAsync(
            db, alerts, now, thresholds.ReservationExpiringWithinHours, cancellationToken);
        await AddStaleTransferAlertsAsync(
            db, alerts, now, thresholds.TransferStaleDays, cancellationToken);

        // برای هر موجودیت و نوع هشدار فقط یک هشدار؛ مرتب‌سازی اول شدت، بعد
        // نزدیک‌ترین موعد (انقضا/مهلت رزرو/زمان ارسال)، بعد نوع و شناسه‌ها.
        var sorted = alerts
            .GroupBy(a => (a.Type, EntityKey(a)))
            .Select(g => g.First())
            .OrderBy(a => AlertSeverities.Rank(a.Severity))
            .ThenBy(a => DueAt(a) ?? DateTime.MaxValue)
            .ThenBy(a => a.Type)
            .ThenBy(a => a.WarehouseId ?? 0)
            .ThenBy(a => a.ProductId ?? 0)
            .ThenBy(a => a.StockBatchId ?? 0)
            .ThenBy(a => a.ReservationId ?? 0)
            .ThenBy(a => a.TransferId ?? 0)
            .ToList();

        return new InventoryAlertReport(
            now,
            thresholds,
            AlertTypes.All.ToDictionary(
                t => t, t => sorted.Count(a => a.Type == t)),
            AlertSeverities.All.ToDictionary(
                s => s, s => sorted.Count(a => a.Severity == s)),
            sorted);
    }


    // فقط شمارش هشدارها برای داشبورد، با همان قواعد GetAlertsAsync ولی
    // بدون خواندن گراف موجودی/رزرو/انتقال و بدون ساخت متن هزاران هشدار.
    // رزرو منقضی مثل مسیر کامل اول آزاد می‌شود تا شمارش با فهرست یکی باشد.
    public static async Task<IReadOnlyDictionary<string, int>>
        GetAlertCountsAsync(
            HasebDbContext db, AlertThresholds thresholds,
            CancellationToken cancellationToken = default)
    {
        await ReservationService.ExpireOverdueAsync(
            db, null, cancellationToken);
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var nearLimit = today.AddDays(thresholds.NearExpiryDays);

        var nearExpiry = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.Quantity > 0
                && b.Warehouse!.Type == WarehouseTypes.Main
                && b.StockBatch!.ExpiryDate != null
                && b.StockBatch.ExpiryDate >= today
                && b.StockBatch.ExpiryDate <= nearLimit)
            .Select(b => new { b.WarehouseId, b.StockBatchId })
            .Distinct().CountAsync(cancellationToken);
        var expired = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.Quantity > 0
                && (b.Warehouse!.Type == WarehouseTypes.Main
                    || b.Warehouse.Type == WarehouseTypes.Quarantine)
                && b.StockBatch!.ExpiryDate != null
                && b.StockBatch.ExpiryDate < today)
            .Select(b => new { b.WarehouseId, b.StockBatchId })
            .Distinct().CountAsync(cancellationToken);

        var lowStock = await CountLowAvailableAsync(db, today,
            cancellationToken);

        var horizon = now.AddHours(thresholds.ReservationExpiringWithinHours);
        var reservationIds = await db.StockReservations.AsNoTracking()
            .Where(r => (r.Status == ReservationStatuses.Active
                    || r.Status == ReservationStatuses.PartiallyConsumed)
                && r.ExpiresAt > now && r.ExpiresAt <= horizon)
            .Select(r => r.Id).ToListAsync(cancellationToken);
        var reservationExpiring = 0;
        if (reservationIds.Count > 0)
        {
            var remaining = await db.ReservationAllocations.AsNoTracking()
                .Where(a => reservationIds.Contains(a.StockReservationId))
                .GroupBy(a => a.StockReservationId)
                .Select(g => new
                {
                    ReservationId = g.Key,
                    Remaining = g.Sum(a => a.Quantity
                        - a.ConsumedQuantity - a.ReleasedQuantity)
                })
                .ToListAsync(cancellationToken);
            // هشدار کامل فقط وقتی ساخته می‌شود که دست‌کم یک ردیف
            // باقی‌مانده‌ی مثبت داشته باشد و جمع باقی‌مانده مثبت باشد.
            var withPositiveLine = await db.ReservationAllocations
                .AsNoTracking()
                .Where(a => reservationIds.Contains(a.StockReservationId)
                    && a.Quantity - a.ConsumedQuantity
                        - a.ReleasedQuantity > 0)
                .Select(a => a.StockReservationId).Distinct()
                .ToListAsync(cancellationToken);
            reservationExpiring = remaining.Count(r =>
                r.Remaining > 0
                && withPositiveLine.Contains(r.ReservationId));
        }

        var shippedBefore = now.AddDays(-thresholds.TransferStaleDays);
        var transferIds = await db.StockTransfers.AsNoTracking()
            .Where(t => (t.Status == TransferStatuses.InTransit
                    || t.Status == TransferStatuses.PartiallyReceived)
                && t.ShippedAt != null && t.ShippedAt < shippedBefore)
            .Select(t => t.Id).ToListAsync(cancellationToken);
        var staleTransfers = 0;
        if (transferIds.Count > 0)
        {
            var remaining = await db.StockTransferLines.AsNoTracking()
                .Where(l => transferIds.Contains(l.StockTransferId))
                .GroupBy(l => l.StockTransferId)
                .Select(g => new
                {
                    TransferId = g.Key,
                    Remaining = g.Sum(l => l.Quantity
                        - l.ReceivedQuantity - l.ShortageQuantity)
                })
                .ToListAsync(cancellationToken);
            var withPositiveLine = await db.StockTransferLines
                .AsNoTracking()
                .Where(l => transferIds.Contains(l.StockTransferId)
                    && l.Quantity - l.ReceivedQuantity
                        - l.ShortageQuantity > 0)
                .Select(l => l.StockTransferId).Distinct()
                .ToListAsync(cancellationToken);
            staleTransfers = remaining.Count(r =>
                r.Remaining > 0
                && withPositiveLine.Contains(r.TransferId));
        }

        return new Dictionary<string, int>
        {
            [AlertTypes.NearExpiry] = nearExpiry,
            [AlertTypes.ExpiredPending] = expired,
            [AlertTypes.LowAvailableStock] = lowStock,
            [AlertTypes.ReservationExpiring] = reservationExpiring,
            [AlertTypes.StaleTransfer] = staleTransfers
        };
    }

    // شمارش کمبود موجودی قابل فروش با همان قواعد AddLowAvailableAlertsAsync
    // (تنظیم انباری + حداقل قدیمی انبار اصلی برای کالاهای بدون تنظیم).
    private static async Task<int> CountLowAvailableAsync(
        HasebDbContext db, DateOnly today,
        CancellationToken cancellationToken)
    {
        var settings = await db.WarehouseProductSettings.AsNoTracking()
            .Where(s => s.MinimumQuantity > 0
                && s.Warehouse!.Type == WarehouseTypes.Main
                && s.Warehouse.IsActive
                && s.Product!.IsActive)
            .Select(s => new
            {
                s.WarehouseId, s.ProductId, s.MinimumQuantity
            })
            .ToListAsync(cancellationToken);

        var covered = settings.Select(s => (s.WarehouseId, s.ProductId))
            .ToHashSet();
        var mainId = await db.Warehouses.AsNoTracking()
            .Where(w => w.Code == "MAIN").OrderBy(w => w.Id)
            .Select(w => (int?)w.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (mainId is not null)
        {
            var legacy = await db.Inventories.AsNoTracking()
                .Where(i => i.MinimumQuantity > 0 && i.Product!.IsActive)
                .Select(i => new { i.ProductId, i.MinimumQuantity })
                .ToListAsync(cancellationToken);
            foreach (var item in legacy.Where(
                         i => !covered.Contains((mainId.Value, i.ProductId))))
                settings.Add(new
                {
                    WarehouseId = mainId.Value,
                    item.ProductId,
                    item.MinimumQuantity
                });
        }
        if (settings.Count == 0)
            return 0;

        // موجودی قابل فروش هر (انبار، کالا): جمع بخش مثبت فیزیکی منهای
        // رزروشده روی بچ‌های منقضی‌نشده؛ تجمیع سمت دیتابیس.
        var warehouseIds = settings.Select(s => s.WarehouseId)
            .Distinct().ToList();
        var productIds = settings.Select(s => s.ProductId)
            .Distinct().ToList();
        var availableRows = await db.InventoryBalances.AsNoTracking()
            .Where(b => warehouseIds.Contains(b.WarehouseId)
                && productIds.Contains(b.ProductId)
                && (b.StockBatch!.ExpiryDate == null
                    || b.StockBatch.ExpiryDate >= today))
            .GroupBy(b => new { b.WarehouseId, b.ProductId })
            .Select(g => new
            {
                g.Key.WarehouseId, g.Key.ProductId,
                Available = g.Sum(b => b.Quantity > b.ReservedQuantity
                    ? b.Quantity - b.ReservedQuantity : 0m)
            })
            .ToListAsync(cancellationToken);
        var available = availableRows.ToDictionary(
            r => (r.WarehouseId, r.ProductId), r => r.Available);
        return settings.Count(s =>
            available.GetValueOrDefault((s.WarehouseId, s.ProductId))
                <= s.MinimumQuantity);
    }

    private static string EntityKey(InventoryAlert alert) => alert.Type switch
    {
        AlertTypes.NearExpiry or AlertTypes.ExpiredPending =>
            $"{alert.WarehouseId}:{alert.StockBatchId}",
        AlertTypes.LowAvailableStock =>
            $"{alert.WarehouseId}:{alert.ProductId}",
        AlertTypes.ReservationExpiring => $"{alert.ReservationId}",
        AlertTypes.StaleTransfer => $"{alert.TransferId}",
        _ => alert.Title
    };

    private static DateTime? DueAt(InventoryAlert alert) => alert.Type switch
    {
        AlertTypes.NearExpiry or AlertTypes.ExpiredPending =>
            alert.ExpiryDate?.ToDateTime(TimeOnly.MinValue),
        AlertTypes.ReservationExpiring => alert.ReservationExpiresAt,
        AlertTypes.StaleTransfer => alert.ShippedAt,
        _ => null
    };

    private static void AddExpiryAlerts(
        List<InventoryAlert> alerts, List<InventoryBalance> balances,
        DateOnly today, int nearExpiryDays)
    {
        foreach (var balance in balances.Where(b =>
                     b.Quantity > 0 && b.StockBatch!.ExpiryDate is not null))
        {
            var batch = balance.StockBatch!;
            var warehouse = balance.Warehouse!;
            var product = balance.Product!;
            var expiry = batch.ExpiryDate!.Value;
            var daysToExpiry = expiry.DayNumber - today.DayNumber;
            var available = warehouse.Type == WarehouseTypes.Main && daysToExpiry >= 0
                ? Math.Max(0, balance.Quantity - balance.ReservedQuantity)
                : 0;

            if (daysToExpiry < 0)
            {
                // منقضی در انبار اصلی یا قرنطینه منتظر سند حذف انقضاست.
                if (warehouse.Type is not (WarehouseTypes.Main or WarehouseTypes.Quarantine))
                    continue;
                alerts.Add(new InventoryAlert(
                    AlertTypes.ExpiredPending,
                    AlertTypes.Label(AlertTypes.ExpiredPending),
                    AlertSeverities.Critical,
                    AlertSeverities.Label(AlertSeverities.Critical),
                    $"بچ منقضی «{product.Name}» تعیین تکلیف نشده است",
                    $"بچ {batch.BatchCode} از کالای {product.Code} — {product.Name} در {warehouse.Name} " +
                    $"{-daysToExpiry} روز پیش منقضی شده و هنوز {balance.Quantity:0.###} {product.Unit} " +
                    "موجودی دارد؛ قابل فروش نیست و با سند حذف انقضا باید از موجودی خارج شود.",
                    WarehouseId: warehouse.Id,
                    WarehouseName: warehouse.Name,
                    WarehouseType: warehouse.Type,
                    ProductId: product.Id,
                    ProductCode: product.Code,
                    ProductName: product.Name,
                    Unit: product.Unit,
                    StockBatchId: batch.Id,
                    BatchCode: batch.BatchCode,
                    ExpiryDate: expiry,
                    DaysToExpiry: daysToExpiry,
                    Quantity: balance.Quantity,
                    PhysicalQuantity: balance.Quantity,
                    ReservedQuantity: balance.ReservedQuantity,
                    AvailableQuantity: 0));
            }
            else if (warehouse.Type == WarehouseTypes.Main && daysToExpiry <= nearExpiryDays)
            {
                var severity = daysToExpiry <= 7
                    ? AlertSeverities.Critical
                    : daysToExpiry <= 14
                        ? AlertSeverities.Warning
                        : AlertSeverities.Info;
                alerts.Add(new InventoryAlert(
                    AlertTypes.NearExpiry,
                    AlertTypes.Label(AlertTypes.NearExpiry),
                    severity,
                    AlertSeverities.Label(severity),
                    $"بچ «{product.Name}» نزدیک انقضاست",
                    $"بچ {batch.BatchCode} از کالای {product.Code} — {product.Name} در {warehouse.Name} " +
                    $"تا {daysToExpiry} روز دیگر منقضی می‌شود؛ موجودی فیزیکی {balance.Quantity:0.###}، " +
                    $"رزروشده {balance.ReservedQuantity:0.###} و قابل فروش {available:0.###} {product.Unit} است.",
                    WarehouseId: warehouse.Id,
                    WarehouseName: warehouse.Name,
                    WarehouseType: warehouse.Type,
                    ProductId: product.Id,
                    ProductCode: product.Code,
                    ProductName: product.Name,
                    Unit: product.Unit,
                    StockBatchId: batch.Id,
                    BatchCode: batch.BatchCode,
                    ExpiryDate: expiry,
                    DaysToExpiry: daysToExpiry,
                    Quantity: balance.Quantity,
                    PhysicalQuantity: balance.Quantity,
                    ReservedQuantity: balance.ReservedQuantity,
                    AvailableQuantity: available));
            }
        }
    }

    private static async Task AddLowAvailableAlertsAsync(
        HasebDbContext db, List<InventoryAlert> alerts,
        List<InventoryBalance> balances, DateOnly today,
        CancellationToken cancellationToken)
    {
        var settings = await db.WarehouseProductSettings.AsNoTracking()
            .Include(s => s.Warehouse)
            .Include(s => s.Product)
            .Where(s => s.MinimumQuantity > 0
                && s.Warehouse!.Type == WarehouseTypes.Main
                && s.Warehouse.IsActive
                && s.Product!.IsActive)
            .ToListAsync(cancellationToken);

        // دوره گذار: اگر برای انبار اصلی پیش‌فرض هنوز تنظیم انباری ساخته نشده
        // باشد، حداقل جدول قدیمی موجودی مبناست تا هشدار گم نشود.
        var covered = settings.Select(s => (s.WarehouseId, s.ProductId)).ToHashSet();
        var main = balances.Select(b => b.Warehouse)
            .FirstOrDefault(w => w!.Code == "MAIN")
            ?? await db.Warehouses.AsNoTracking()
                .Where(w => w.Code == "MAIN").OrderBy(w => w.Id)
                .FirstOrDefaultAsync(cancellationToken);
        if (main is not null)
        {
            var legacyMinimums = await db.Inventories.AsNoTracking()
                .Include(i => i.Product)
                .Where(i => i.MinimumQuantity > 0 && i.Product!.IsActive)
                .ToListAsync(cancellationToken);
            foreach (var legacy in legacyMinimums.Where(
                         i => !covered.Contains((main.Id, i.ProductId))))
            {
                settings.Add(new WarehouseProductSetting
                {
                    WarehouseId = main.Id,
                    ProductId = legacy.ProductId,
                    MinimumQuantity = legacy.MinimumQuantity,
                    Warehouse = main,
                    Product = legacy.Product
                });
            }
        }

        foreach (var setting in settings)
        {
            var own = balances
                .Where(b => b.WarehouseId == setting.WarehouseId
                    && b.ProductId == setting.ProductId)
                .ToList();
            var sellable = own
                .Where(b => b.StockBatch!.ExpiryDate is null
                    || b.StockBatch.ExpiryDate >= today)
                .ToList();
            var physical = own.Sum(b => b.Quantity);
            var expired = own
                .Where(b => b.StockBatch!.ExpiryDate is not null
                    && b.StockBatch.ExpiryDate < today)
                .Sum(b => b.Quantity);
            var reserved = sellable.Sum(b => b.ReservedQuantity);
            var available = sellable.Sum(
                b => Math.Max(0, b.Quantity - b.ReservedQuantity));
            if (available > setting.MinimumQuantity)
                continue;

            var product = setting.Product!;
            var warehouse = setting.Warehouse!;
            var severity = available <= 0
                ? AlertSeverities.Critical
                : AlertSeverities.Warning;
            alerts.Add(new InventoryAlert(
                AlertTypes.LowAvailableStock,
                AlertTypes.Label(AlertTypes.LowAvailableStock),
                severity,
                AlertSeverities.Label(severity),
                $"موجودی قابل فروش «{product.Name}» کم است",
                $"موجودی قابل فروش {product.Code} — {product.Name} در {warehouse.Name} " +
                $"{available:0.###} {product.Unit} است و از حداقل {setting.MinimumQuantity:0.###} " +
                $"گذشته است (فیزیکی {physical:0.###}، رزروشده {reserved:0.###}" +
                (expired > 0 ? $"، منقضی {expired:0.###}" : "") + ").",
                WarehouseId: warehouse.Id,
                WarehouseName: warehouse.Name,
                WarehouseType: warehouse.Type,
                ProductId: product.Id,
                ProductCode: product.Code,
                ProductName: product.Name,
                Unit: product.Unit,
                Quantity: available,
                PhysicalQuantity: physical,
                ReservedQuantity: reserved,
                AvailableQuantity: available,
                ExpiredQuantity: expired,
                MinimumQuantity: setting.MinimumQuantity));
        }
    }

    private static async Task AddReservationAlertsAsync(
        HasebDbContext db, List<InventoryAlert> alerts, DateTime now,
        double withinHours, CancellationToken cancellationToken)
    {
        var horizon = now.AddHours(withinHours);
        var reservations = await db.StockReservations.AsNoTracking()
            .Include(r => r.Warehouse)
            .Include(r => r.Allocations).ThenInclude(a => a.Product)
            .Include(r => r.Allocations).ThenInclude(a => a.StockBatch)
            .Where(r => (r.Status == ReservationStatuses.Active
                    || r.Status == ReservationStatuses.PartiallyConsumed)
                && r.ExpiresAt > now && r.ExpiresAt <= horizon)
            .ToListAsync(cancellationToken);

        foreach (var reservation in reservations)
        {
            var remainingLines = reservation.Allocations
                .Where(a => a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity > 0)
                .ToList();
            var remaining = remainingLines.Sum(
                a => a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity);
            if (remaining <= 0)
                continue;

            var hoursLeft = (reservation.ExpiresAt - now).TotalHours;
            var severity = hoursLeft <= 2
                ? AlertSeverities.Critical
                : hoursLeft <= 6
                    ? AlertSeverities.Warning
                    : AlertSeverities.Info;
            var first = remainingLines[0];
            alerts.Add(new InventoryAlert(
                AlertTypes.ReservationExpiring,
                AlertTypes.Label(AlertTypes.ReservationExpiring),
                severity,
                AlertSeverities.Label(severity),
                $"مهلت رزرو شماره {reservation.Id} رو به پایان است",
                $"رزرو شماره {reservation.Id} در {reservation.Warehouse?.Name} تا " +
                $"{hoursLeft:0.#} ساعت دیگر منقضی می‌شود و {remaining:0.###} واحد " +
                "باقی‌مانده دارد؛ پس از مهلت، موجودی خودکار آزاد می‌شود.",
                WarehouseId: reservation.WarehouseId,
                WarehouseName: reservation.Warehouse?.Name,
                WarehouseType: reservation.Warehouse?.Type,
                ProductId: remainingLines.Select(a => a.ProductId).Distinct().Count() == 1
                    ? first.ProductId
                    : null,
                ProductCode: first.Product?.Code,
                ProductName: first.Product?.Name,
                Unit: first.Product?.Unit,
                Quantity: remaining,
                RemainingQuantity: remaining,
                ReservationId: reservation.Id,
                ReservationExpiresAt: reservation.ExpiresAt,
                HoursToReservationExpiry: Math.Round(hoursLeft, 2),
                Items: remainingLines.Select(a => new AlertItem(
                    a.ProductId, a.Product?.Code, a.Product?.Name, a.Product?.Unit,
                    a.StockBatchId, a.StockBatch?.BatchCode, a.StockBatch?.ExpiryDate,
                    a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity)).ToList()));
        }
    }

    private static async Task AddStaleTransferAlertsAsync(
        HasebDbContext db, List<InventoryAlert> alerts, DateTime now,
        double staleDays, CancellationToken cancellationToken)
    {
        var shippedBefore = now.AddDays(-staleDays);
        var transfers = await db.StockTransfers.AsNoTracking()
            .Include(t => t.FromWarehouse)
            .Include(t => t.ToWarehouse)
            .Include(t => t.Lines).ThenInclude(l => l.Product)
            .Include(t => t.Lines).ThenInclude(l => l.StockBatch)
            .Where(t => (t.Status == TransferStatuses.InTransit
                    || t.Status == TransferStatuses.PartiallyReceived)
                && t.ShippedAt != null && t.ShippedAt < shippedBefore)
            .ToListAsync(cancellationToken);

        foreach (var transfer in transfers)
        {
            var remainingLines = transfer.Lines
                .Where(l => l.Quantity - l.ReceivedQuantity - l.ShortageQuantity > 0)
                .ToList();
            var remaining = remainingLines.Sum(
                l => l.Quantity - l.ReceivedQuantity - l.ShortageQuantity);
            if (remaining <= 0)
                continue;

            var ageDays = (now - transfer.ShippedAt!.Value).TotalDays;
            var severity = ageDays >= staleDays * 2
                ? AlertSeverities.Critical
                : AlertSeverities.Warning;
            var first = remainingLines[0];
            alerts.Add(new InventoryAlert(
                AlertTypes.StaleTransfer,
                AlertTypes.Label(AlertTypes.StaleTransfer),
                severity,
                AlertSeverities.Label(severity),
                $"انتقال شماره {transfer.Id} مدت زیادی در راه است",
                $"انتقال شماره {transfer.Id} از {transfer.FromWarehouse?.Name} به " +
                $"{transfer.ToWarehouse?.Name} {ageDays:0.#} روز است در راه مانده و " +
                $"{remaining:0.###} واحد آن هنوز دریافت نشده است.",
                WarehouseId: transfer.ToWarehouseId,
                WarehouseName: transfer.ToWarehouse?.Name,
                WarehouseType: transfer.ToWarehouse?.Type,
                ProductId: remainingLines.Select(l => l.ProductId).Distinct().Count() == 1
                    ? first.ProductId
                    : null,
                ProductCode: first.Product?.Code,
                ProductName: first.Product?.Name,
                Unit: first.Product?.Unit,
                Quantity: remaining,
                RemainingQuantity: remaining,
                TransferId: transfer.Id,
                TransferStatus: transfer.Status,
                FromWarehouseId: transfer.FromWarehouseId,
                FromWarehouseName: transfer.FromWarehouse?.Name,
                ToWarehouseId: transfer.ToWarehouseId,
                ToWarehouseName: transfer.ToWarehouse?.Name,
                ShippedAt: transfer.ShippedAt,
                AgeDays: Math.Round(ageDays, 2),
                Items: remainingLines.Select(l => new AlertItem(
                    l.ProductId, l.Product?.Code, l.Product?.Name, l.Product?.Unit,
                    l.StockBatchId, l.StockBatch?.BatchCode, l.StockBatch?.ExpiryDate,
                    l.Quantity - l.ReceivedQuantity - l.ShortageQuantity)).ToList()));
        }
    }

    /// <summary>
    /// پیش‌نمایش تخصیص FEFO برای فرم رزرو/خروج دستی: فقط خواندنی است و هیچ
    /// موجودی‌ای را تغییر نمی‌دهد. بچ منقضی و مقدار رزروشده در پیشنهاد
    /// شرکت نمی‌کنند؛ ترتیب همان تخصیص واقعی است (نزدیک‌ترین انقضا اول،
    /// بچ بدون تاریخ آخر) تا پیش‌نمایش با سند ثبت‌شده یکی باشد.
    /// </summary>
    public static async Task<FefoSuggestionResult> GetFefoSuggestionAsync(
        HasebDbContext db, int? warehouseId, int productId, decimal quantity,
        string? unit, CancellationToken cancellationToken = default)
    {
        if (productId <= 0 || quantity <= 0)
            return new FefoSuggestionResult(FefoSuggestionStatus.BadRequest,
                Error: "شناسه کالا و مقدار پیشنهاد FEFO باید معتبر و مثبت باشند.");

        await ReservationService.ExpireOverdueAsync(db, warehouseId, cancellationToken);

        var warehouse = await InventoryService.ResolveWarehouseAsync(
            db, warehouseId, cancellationToken);
        if (warehouse is null)
            return new FefoSuggestionResult(FefoSuggestionStatus.NotFound,
                Error: "انبار پیدا نشد.");
        if (!warehouse.IsActive)
            return new FefoSuggestionResult(FefoSuggestionStatus.BadRequest,
                Error: "این انبار غیرفعال است.");
        if (warehouse.Type != WarehouseTypes.Main)
            return new FefoSuggestionResult(FefoSuggestionStatus.BadRequest,
                Error: "پیشنهاد FEFO فقط برای انبار اصلی است؛ موجودی قرنطینه و در راه قابل فروش نیست.");

        var product = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == productId, cancellationToken);
        if (product is null)
            return new FefoSuggestionResult(FefoSuggestionStatus.NotFound,
                Error: "کالا پیدا نشد.");

        var conversion = await InventoryService.ConvertToBaseAsync(
            db, product, quantity, unit, cancellationToken);
        if (conversion.Error is not null)
            return new FefoSuggestionResult(FefoSuggestionStatus.BadRequest,
                Error: conversion.Error);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var balances = await InventoryService.FefoBalancesAsync(
            db, warehouse.Id, product.Id, includeExpired: false, cancellationToken);

        var remaining = conversion.BaseQuantity;
        var lines = new List<FefoSuggestionLine>();
        var availableTotal = 0m;
        foreach (var balance in balances)
        {
            var available = Math.Max(0, balance.Quantity - balance.ReservedQuantity);
            availableTotal += available;
            if (available <= 0 || remaining <= 0)
                continue;
            var suggested = Math.Min(available, remaining);
            remaining -= suggested;
            var batch = balance.StockBatch!;
            lines.Add(new FefoSuggestionLine(
                batch.Id,
                batch.BatchCode,
                batch.ExpiryDate,
                batch.ExpiryDate is null
                    ? null
                    : batch.ExpiryDate.Value.DayNumber - today.DayNumber,
                batch.IsLegacy,
                batch.IsReturnBatch,
                balance.Quantity,
                balance.ReservedQuantity,
                available,
                suggested));
        }

        var allocated = conversion.BaseQuantity - remaining;
        return new FefoSuggestionResult(FefoSuggestionStatus.Ok, new FefoSuggestion(
            warehouse.Id,
            warehouse.Name,
            product.Id,
            product.Code,
            product.Name,
            product.Unit,
            quantity,
            string.IsNullOrWhiteSpace(unit) ? product.Unit : unit.Trim(),
            conversion.BaseQuantity,
            availableTotal,
            allocated,
            remaining,
            remaining <= 0,
            lines));
    }
}
