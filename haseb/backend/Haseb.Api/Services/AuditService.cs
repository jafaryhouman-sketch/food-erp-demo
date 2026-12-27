using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// نوشتن گزارش ممیزی فقط‌افزودنی با زنجیره‌ی هش (سند طراحی بخش ۹).
// ترتیب زنجیره با قفل مشاوره‌ای تراکنشی PostgreSQL سریالی می‌شود تا دو
// اقدام هم‌زمان زنجیره را شاخه نکنند. اگر صدا‌زننده داخل تراکنش خودش
// باشد، رکورد ممیزی در همان تراکنش نوشته می‌شود (اتمی با خود عملیات)؛
// وگرنه تراکنش جداگانه‌ای باز و بسته می‌شود.
public static class AuditService
{
    // فضای نام قفل زنجیره‌ی ممیزی (جدا از قفل‌های سفارش/مشتری/انبار).
    private const int AuditChainLockKey = 727010;
    public static readonly string GenesisHash = new('0', 64);

    public static string? Json(object? value) =>
        value is null ? null : JsonSerializer.Serialize(value);

    public static async Task AppendAsync(
        HasebDbContext db,
        int? actorUserId, string actorUsername, string? actorDisplayName,
        string action, string entityType, string? entityId,
        string outcome = "success",
        string? beforeJson = null, string? afterJson = null,
        string? reason = null, string? ipAddress = null,
        string? correlationId = null,
        CancellationToken ct = default)
    {
        var ownTransaction = db.Database.CurrentTransaction is null;
        await using var tx = ownTransaction
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock({0})",
                new object[] { AuditChainLockKey }, ct);

        var prevHash = await db.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .Select(a => a.Hash)
            .FirstOrDefaultAsync(ct) ?? GenesisHash;

        var entry = new AuditLog
        {
            // برش به میکروثانیه: دقت timestamp در PostgreSQL همین است و هش
            // باید بعد از خواندن از دیتابیس هم دقیقاً بازتولید شود.
            OccurredAtUtc = TruncateToMicroseconds(DateTime.UtcNow),
            ActorUserId = actorUserId,
            ActorUsername = Truncate(actorUsername, 100) ?? "",
            ActorDisplayName = Truncate(actorDisplayName, 200),
            Action = Truncate(action, 100) ?? "",
            EntityType = Truncate(entityType, 100) ?? "",
            EntityId = Truncate(entityId, 100),
            Outcome = outcome,
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            Reason = Truncate(reason, 1000),
            IpAddress = Truncate(ipAddress, 64),
            CorrelationId = Truncate(correlationId, 64),
            PrevHash = prevHash,
        };
        entry.Hash = ComputeHash(entry);
        db.AuditLogs.Add(entry);
        await db.SaveChangesAsync(ct);
        if (tx is not null)
            await tx.CommitAsync(ct);
    }

    public static Task AppendAsync(
        HasebDbContext db, ActorContext? actor,
        string action, string entityType, string? entityId,
        string outcome = "success",
        string? beforeJson = null, string? afterJson = null,
        string? reason = null, CancellationToken ct = default) =>
        AppendAsync(db, actor?.UserId, actor?.Username ?? "system",
            actor?.DisplayName, action, entityType, entityId, outcome,
            beforeJson, afterJson, reason, actor?.IpAddress,
            actor?.CorrelationId, ct);

    // هش روی همه‌ی فیلدهای معنادار + هش قبلی؛ تغییر هر فیلد یا حذف یک
    // رکورد، بررسی زنجیره را می‌شکند.
    public static string ComputeHash(AuditLog entry)
    {
        // OccurredAtUtc ذاتاً UTC است؛ بعضی providerها (SQLite) Kind را
        // برنمی‌گردانند و قالب "O" بدون Z می‌شود و هش بازتولید نمی‌شود.
        // نرمال‌سازی Kind هش‌های موجود PostgreSQL را عوض نمی‌کند.
        var occurredAtUtc = DateTime.SpecifyKind(
            entry.OccurredAtUtc, DateTimeKind.Utc);
        var canonical = string.Join("|",
            entry.PrevHash,
            occurredAtUtc.ToString("O"),
            entry.ActorUserId?.ToString() ?? "",
            entry.ActorUsername,
            entry.ActorDisplayName ?? "",
            entry.Action,
            entry.EntityType,
            entry.EntityId ?? "",
            entry.Outcome,
            entry.BeforeJson ?? "",
            entry.AfterJson ?? "",
            entry.Reason ?? "",
            entry.IpAddress ?? "",
            entry.CorrelationId ?? "");
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    // بررسی کامل زنجیره از ابتدا؛ شناسه‌ی اولین رکورد شکسته برمی‌گردد.
    public static async Task<(bool Valid, long Count, long? BrokenAtId)>
        VerifyChainAsync(HasebDbContext db, CancellationToken ct = default)
    {
        var prevHash = GenesisHash;
        long count = 0;
        await foreach (var entry in db.AuditLogs.AsNoTracking()
                           .OrderBy(a => a.Id).AsAsyncEnumerable()
                           .WithCancellation(ct))
        {
            count++;
            if (entry.PrevHash != prevHash
                || entry.Hash != ComputeHash(entry))
                return (false, count, entry.Id);
            prevHash = entry.Hash;
        }
        return (true, count, null);
    }

    private static DateTime TruncateToMicroseconds(DateTime value) =>
        new(value.Ticks - value.Ticks % 10, DateTimeKind.Utc);

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Trim() is { Length: > 0 } trimmed
            ? trimmed[..Math.Min(trimmed.Length, max)]
            : null;
}
