using PubSoft.Testing;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class TestTimeProviderTests
{
    [Fact]
    public void OneShotTimer_Should_Fire_When_Clock_Reaches_Due_Time()
    {
        var time = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var fired = 0;
        using var timer = time.CreateTimer(_ => fired++, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        time.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal(0, fired);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, fired);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1, fired);
    }

    [Fact]
    public void PeriodicTimer_Should_Fire_For_Each_Elapsed_Period()
    {
        var time = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var fired = 0;
        using var timer = time.CreateTimer(_ => fired++, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        time.Advance(TimeSpan.FromMilliseconds(2500));
        Assert.Equal(2, fired);
    }

    [Fact]
    public void DisposedTimer_Should_Not_Fire()
    {
        var time = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var fired = 0;
        using (time.CreateTimer(_ => fired++, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan))
        {
        }

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(0, fired);
    }
}
