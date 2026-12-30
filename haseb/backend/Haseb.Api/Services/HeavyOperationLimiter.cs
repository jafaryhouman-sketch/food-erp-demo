using System.Collections.Concurrent;

namespace Haseb.Api.Services;

/// <summary>
/// سقف نرخ عملیات گران به‌ازای کاربر واردشده (نه IP) تا کارمندان پشت
/// NAT دفتر همدیگر را قفل نکنند. پنجره ثابت یک‌دقیقه‌ای به‌همراه سقف
/// هم‌زمانی برای واردات اکسل و خروجی CSV.
/// </summary>
public sealed class HeavyOperationLimiter
{
    public sealed record Rule(string Bucket, int PermitLimit, int ConcurrencyLimit);

    private sealed class Window
    {
        public DateTimeOffset Start;
        public int Count;
        public int Active;
    }

    private readonly ConcurrentDictionary<string, Window> _windows = new();

    public static Rule? Classify(string method, string path)
    {
        var p = path.ToLowerInvariant();
        if (method == "POST" && p.StartsWith("/api/v1/import/"))
            return new Rule("import", 5, 2);
        if (method == "POST" && p == "/api/v1/distribution/locations/purge")
            return new Rule("admin-ops", 10, 0);
        if (method == "POST" && p.StartsWith("/api/v1/tax/einvoices/")
            && p.EndsWith("/submit"))
            return new Rule("admin-ops", 10, 0);
        if (method == "POST" && p == "/api/v1/distribution/locations")
            return new Rule("gps", 60, 0);
        if (method == "POST" && (p.StartsWith("/api/v1/visual/ai-suggestions")
            || p == "/api/v1/visual/sessions"))
            return new Rule("visual", 30, 0);
        if (method == "GET" && (p.StartsWith("/api/v1/finance/reports/")
            || p == "/api/v1/accounting/reports"
            || p == "/api/v1/distribution/reports/performance"))
            return new Rule("reports", 30, p.EndsWith(".csv") ? 2 : 0);
        return null;
    }

    /// <summary>
    /// تلاش برای گرفتن مجوز؛ در صورت موفقیت lease برگردانده می‌شود که
    /// باید تا پایان درخواست نگه داشته و بعد Dispose شود.
    /// </summary>
    public bool TryAcquire(string userKey, Rule rule, DateTimeOffset now,
        out IDisposable? lease, out int retryAfterSeconds)
    {
        lease = null;
        retryAfterSeconds = 0;
        var window = _windows.GetOrAdd($"{rule.Bucket}:{userKey}",
            _ => new Window { Start = now });
        lock (window)
        {
            if (now - window.Start >= TimeSpan.FromMinutes(1))
            {
                window.Start = now;
                window.Count = 0;
            }
            if (window.Count >= rule.PermitLimit)
            {
                retryAfterSeconds = Math.Max(1,
                    (int)Math.Ceiling(
                        (window.Start + TimeSpan.FromMinutes(1) - now)
                        .TotalSeconds));
                return false;
            }
            if (rule.ConcurrencyLimit > 0
                && window.Active >= rule.ConcurrencyLimit)
            {
                retryAfterSeconds = 5;
                return false;
            }
            window.Count++;
            window.Active++;
            lease = new Lease(window);
            return true;
        }
    }

    private sealed class Lease(Window window) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                lock (window) window.Active--;
        }
    }
}
