using PubSoft.Security;
using PubSoft.Testing;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class SecurityTailWaveTests
{
    [Fact]
    public void RateLimiterSlidingWindowDeniesOverLimit()
    {
        var r = new RateLimiter(new RateLimiterOptions { RequestsPerWindow = 2, LimitByIpAddress = true });
        Assert.True(r.CheckRateLimit("id1").IsAllowed);
        Assert.True(r.CheckRateLimit("id1").IsAllowed);
        var third = r.CheckRateLimit("id1");
        Assert.False(third.IsAllowed);
        Assert.Equal("rate_limit_exceeded", third.RejectionReason);
    }

    [Fact]
    public void RateLimiterSlidingWindowSuppressesBoundaryBurst()
    {
        var windowSize = TimeSpan.FromSeconds(10);
        var windowStart = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var time = new TestTimeProvider(windowStart);
        var r = new RateLimiter(new RateLimiterOptions
        {
            RequestsPerWindow = 2,
            WindowSize = windowSize
        }, time);

        Assert.True(r.CheckRateLimit("id1").IsAllowed);
        Assert.True(r.CheckRateLimit("id1").IsAllowed);

        time.SetUtcNow(windowStart.AddSeconds(11));
        var boundaryBurst = r.CheckRateLimit("id1");
        Assert.False(boundaryBurst.IsAllowed);
        // weight decays linearly: two hits aged 5s into the next frame weigh 1.0, admitting one more.
        Assert.Equal(windowStart.AddSeconds(15).UtcDateTime, boundaryBurst.ResetTime);

        time.SetUtcNow(windowStart.AddSeconds(15));
        Assert.True(r.CheckRateLimit("id1").IsAllowed);

        time.SetUtcNow(windowStart.AddSeconds(50));
        Assert.True(r.CheckRateLimit("id1").IsAllowed);
        Assert.True(r.CheckRateLimit("id1").IsAllowed);
    }

    [Fact]
    public void RateLimiterDenialLooksPastRolloverWhenCurrentCountAloneOverfills()
    {
        var windowStart = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var time = new TestTimeProvider(windowStart);
        var r = new RateLimiter(new RateLimiterOptions
        {
            RequestsPerWindow = 2,
            WindowSize = TimeSpan.FromSeconds(10)
        }, time);

        Assert.True(r.CheckRateLimit("id1").IsAllowed);
        Assert.True(r.CheckRateLimit("id1").IsAllowed);
        var denied = r.CheckRateLimit("id1");

        Assert.False(denied.IsAllowed);
        // In-frame count (2) already fills the quota; decay can only help after rollover at +10s,
        // where the pair weighs (1 - e/10) -- admission at +15s, matching the continuous trajectory.
        Assert.Equal(windowStart.AddSeconds(15).UtcDateTime, denied.ResetTime);
    }

    [Fact]
    public void RateLimiterPeekWithoutCount()
    {
        var r = new RateLimiter(new RateLimiterOptions { RequestsPerWindow = 1 });
        r.CheckRateLimit("x");
        var peek = r.CheckRateLimit("x", countRequest: false);
        Assert.False(peek.IsAllowed); // already consumed, peek doesn't add
    }

    [Fact]
    public void RateLimiterDisabledAllowsAll()
    {
        var r = new RateLimiter(new RateLimiterOptions { Enabled = false });
        var res = r.CheckRateLimit("any");
        Assert.True(res.IsAllowed);
        Assert.Equal(int.MaxValue, res.RemainingRequests);
    }

    [Fact]
    public void RateLimiterRejectsInvalidIdentifier()
    {
        var r = new RateLimiter();
        Assert.False(r.CheckRateLimit(null).IsAllowed);
        Assert.False(r.CheckRateLimit("   ").IsAllowed);
        Assert.Equal("invalid_identifier", r.CheckRateLimit(" ").RejectionReason);
    }

    [Fact]
    public void RateLimiterResetAndCleanup()
    {
        var r = new RateLimiter(new RateLimiterOptions { RequestsPerWindow = 1 });
        r.CheckRateLimit("a");
        r.ResetRateLimit("a");
        Assert.True(r.CheckRateLimit("a").IsAllowed); // reset cleared
        r.CleanupExpiredEntries();
        Assert.NotNull(r.GetStats());
    }

    [Fact]
    public void HmacSha256Deterministic()
    {
        var s1 = HmacSignatureValidator.ComputeHmacSha256("k", "data");
        Assert.Equal(s1, HmacSignatureValidator.ComputeHmacSha256("k", "data"));
        Assert.NotEqual(s1, HmacSignatureValidator.ComputeHmacSha256("k2", "data"));
        Assert.Equal(64, s1.Length); // hex sha256
    }

    [Fact]
    public void DataMaskingOptionsChars()
    {
        var o = new DataMaskingOptions();
        Assert.NotEqual('\0', o.EmailMaskChar);
        Assert.NotEqual('\0', o.PhoneMaskChar);
        Assert.NotEqual('\0', o.IdCardMaskChar);
        Assert.NotEqual('\0', o.BankCardMaskChar);
        Assert.NotEqual('\0', o.GeneralMaskChar);
    }

}
