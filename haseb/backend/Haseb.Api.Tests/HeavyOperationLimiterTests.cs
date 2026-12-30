using Haseb.Api.Services;
using Xunit;

namespace Haseb.Api.Tests;

public class HeavyOperationLimiterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("POST", "/api/v1/import/products/preview", "import", 5, 2)]
    [InlineData("POST", "/api/v1/import/customers/commit", "import", 5, 2)]
    [InlineData("GET", "/api/v1/finance/reports/sales", "reports", 30, 0)]
    [InlineData("GET", "/api/v1/finance/reports/sales.csv", "reports", 30, 2)]
    [InlineData("GET", "/api/v1/accounting/reports", "reports", 30, 0)]
    [InlineData("GET", "/api/v1/distribution/reports/performance", "reports", 30, 0)]
    [InlineData("POST", "/api/v1/distribution/locations", "gps", 60, 0)]
    [InlineData("POST", "/api/v1/visual/ai-suggestions", "visual", 30, 0)]
    [InlineData("POST", "/api/v1/visual/sessions", "visual", 30, 0)]
    [InlineData("POST", "/api/v1/tax/einvoices/7/submit", "admin-ops", 10, 0)]
    [InlineData("POST", "/api/v1/distribution/locations/purge", "admin-ops", 10, 0)]
    public void Classify_HeavyPaths(string method, string path,
        string bucket, int limit, int concurrency)
    {
        var rule = HeavyOperationLimiter.Classify(method, path);
        Assert.NotNull(rule);
        Assert.Equal(bucket, rule.Bucket);
        Assert.Equal(limit, rule.PermitLimit);
        Assert.Equal(concurrency, rule.ConcurrencyLimit);
    }

    [Theory]
    [InlineData("GET", "/api/v1/products")]
    [InlineData("POST", "/api/v1/orders")]
    [InlineData("GET", "/api/v1/distribution/locations")]
    public void Classify_NormalPaths_AreUnlimited(string method, string path) =>
        Assert.Null(HeavyOperationLimiter.Classify(method, path));

    [Fact]
    public void ExceedingLimit_IsRejected_WithRetryAfter()
    {
        var limiter = new HeavyOperationLimiter();
        var rule = HeavyOperationLimiter.Classify(
            "POST", "/api/v1/import/products/preview")!;
        for (var i = 0; i < rule.PermitLimit; i++)
        {
            Assert.True(limiter.TryAcquire("user-1", rule, Now,
                out var lease, out _));
            lease!.Dispose();
        }
        Assert.False(limiter.TryAcquire("user-1", rule, Now,
            out var rejected, out var retryAfter));
        Assert.Null(rejected);
        Assert.InRange(retryAfter, 1, 60);
    }

    [Fact]
    public void Limit_IsPerUser_OtherUserUnaffected()
    {
        var limiter = new HeavyOperationLimiter();
        var rule = HeavyOperationLimiter.Classify(
            "POST", "/api/v1/distribution/locations")!;
        for (var i = 0; i < rule.PermitLimit; i++)
        {
            Assert.True(limiter.TryAcquire("driver-1", rule, Now,
                out var lease, out _));
            lease!.Dispose();
        }
        Assert.False(limiter.TryAcquire("driver-1", rule, Now,
            out _, out _));
        Assert.True(limiter.TryAcquire("driver-2", rule, Now,
            out var other, out _));
        other!.Dispose();
    }

    [Fact]
    public void Window_ResetsAfterOneMinute()
    {
        var limiter = new HeavyOperationLimiter();
        var rule = HeavyOperationLimiter.Classify(
            "POST", "/api/v1/tax/einvoices/1/submit")!;
        for (var i = 0; i < rule.PermitLimit; i++)
        {
            Assert.True(limiter.TryAcquire("user-1", rule, Now,
                out var lease, out _));
            lease!.Dispose();
        }
        Assert.True(limiter.TryAcquire("user-1", rule,
            Now + TimeSpan.FromMinutes(1), out var next, out _));
        next!.Dispose();
    }

    [Fact]
    public void ConcurrencyCap_BlocksThirdParallelImport()
    {
        var limiter = new HeavyOperationLimiter();
        var rule = HeavyOperationLimiter.Classify(
            "POST", "/api/v1/import/products/commit")!;
        Assert.True(limiter.TryAcquire("user-1", rule, Now,
            out var first, out _));
        Assert.True(limiter.TryAcquire("user-1", rule, Now,
            out var second, out _));
        Assert.False(limiter.TryAcquire("user-1", rule, Now,
            out _, out var retryAfter));
        Assert.True(retryAfter > 0);
        first!.Dispose();
        Assert.True(limiter.TryAcquire("user-1", rule, Now,
            out var third, out _));
        second!.Dispose();
        third!.Dispose();
    }
}
