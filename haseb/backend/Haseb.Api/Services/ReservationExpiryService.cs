using Haseb.Api.Data;

namespace Haseb.Api.Services;

/// <summary>
/// کار پس‌زمینه‌ی آزادسازی رزروهای منقضی (سند طراحی، چرخه‌ی رزرو).
/// فاصله‌ی بررسی از Inventory:ReservationExpirySweepMinutes خوانده می‌شود
/// (پیش‌فرض ۵ دقیقه)؛ علاوه بر این، خواندن و تخصیص هم به‌صورت تنبل
/// رزرو منقضی را آزاد می‌کنند تا موجودی قابل فروش همیشه درست باشد.
/// </summary>
public class ReservationExpiryService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ReservationExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = configuration.GetValue("Inventory:ReservationExpirySweepMinutes", 5.0);
        if (minutes <= 0)
            minutes = 5;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));

        // یک بررسی هنگام شروع تا رزروهای منقضیِ قبل از روشن‌شدن برنامه آزاد شوند.
        await SweepAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await SweepAsync(stoppingToken);
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HasebDbContext>();
            var expired = await ReservationService.ExpireOverdueAsync(
                db, cancellationToken: cancellationToken);
            // سفارش‌های رزروشده‌ای که رزروشان منقضی شد به «تأییدشده (بدون
            // رزرو)» برمی‌گردند و پرچم رزرو مجدد می‌گیرند (فاز B سفارش).
            await OrderService.SyncExpiredOrderReservationsAsync(
                db, cancellationToken);
            if (expired > 0)
                logger.LogInformation(
                    "رزرو منقضی آزاد شد: {Count} رزرو", expired);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // خاموش‌شدن برنامه؛ خطا نیست.
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "آزادسازی رزروهای منقضی ناموفق بود.");
        }
    }
}
