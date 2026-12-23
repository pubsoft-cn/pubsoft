using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Resilience;
using PubSoft.Resilience.Http;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class ResilienceHttpWaveTests
{
    [Fact]
    public void HttpResilienceOptionsDefaultsAndValidation()
    {
        var o = new HttpResilienceOptions();
        Assert.Equal(TimeSpan.FromSeconds(8), o.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(5), o.PerAttemptTimeout);
        Assert.Null(o.Retry);
        Assert.Null(o.CircuitBreaker);
    }

    [Fact]
    public void HandlerCtorRejectsInvalidOptions()
        => Assert.Throws<ArgumentException>(() =>
            new PubSoftHttpResilienceHandler(new HttpResilienceOptions { Timeout = TimeSpan.Zero }));

    private sealed class StubInner(Func<int, HttpResponseMessage> factory) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(factory(Calls));
        }
    }

    [Fact]
    public async Task HandlerRetriesOn5xxThenSucceeds()
    {
        var inner = new StubInner(n => n < 2
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK));
        var handler = new PubSoftHttpResilienceHandler(new HttpResilienceOptions
        {
            Retry = new RetryPolicy { MaxRetries = 2, InitialDelay = TimeSpan.FromMilliseconds(1) },
        })
        { InnerHandler = inner };
        var res = await new HttpClient(handler).GetAsync("https://x.test/api", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task HandlerGivesUpAfterMaxRetries()
    {
        var inner = new StubInner(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var handler = new PubSoftHttpResilienceHandler(new HttpResilienceOptions
        {
            Retry = new RetryPolicy { MaxRetries = 1, InitialDelay = TimeSpan.FromMilliseconds(1) },
        })
        { InnerHandler = inner };
        var res = await new HttpClient(handler).GetAsync("https://x.test/api", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.Equal(2, inner.Calls); // 1 attempt + 1 retry
    }

    [Fact]
    public void RetryPolicyShouldRetrySemantics()
    {
        var p = new RetryPolicy { MaxRetries = 2 };
        Assert.True(p.ShouldRetry(null, 1, 500));
        Assert.False(p.ShouldRetry(null, 3, 500)); // beyond max
        Assert.False(p.ShouldRetry(null, 1, 403)); // 4xx never retries
        Assert.False(new RetryPolicy { RetryOn5xx = false }.ShouldRetry(null, 1, 500));
        Assert.True(p.ShouldRetry(new HttpRequestException("net"), 1, null)); // connection failure
        Assert.True(p.ShouldRetry(new OperationCanceledException(), 1, null)); // timeout
    }
    [Fact]
    public void ConfigurationBindingCoversTimeoutBudgets()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TimeoutMs"] = "3000",
            ["PerAttemptTimeoutMs"] = "1000",
        }).Build();
        var options = new HttpResilienceOptions();

        HttpResilienceServiceCollectionExtensions.BindHttpResilienceOptions(configuration, options);

        Assert.Equal(TimeSpan.FromSeconds(3), options.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(1), options.PerAttemptTimeout);
    }

    [Fact]
    public void ConfigurationBindingCoversRetryAndCircuitBreakerKeys()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Retry:MaxRetries"] = "5",
            ["Retry:InitialDelayMs"] = "250",
            ["Retry:JitterRatio"] = "0.35",
            ["Retry:RetryOnTimeout"] = "false",
            ["Retry:RetryOn5xx"] = "false",
            ["Retry:RetryOnRequestTimeout"] = "true",
            ["Retry:RetryOnTooManyRequests"] = "true",
            ["Retry:RetryOnConnectionFailure"] = "false",
            ["CircuitBreaker:Mode"] = "RollingFailureRatio",
            ["CircuitBreaker:FailureThreshold"] = "9",
            ["CircuitBreaker:FailureRatio"] = "0.65",
            ["CircuitBreaker:MinimumThroughput"] = "21",
            ["CircuitBreaker:SamplingDurationMs"] = "12000",
            ["CircuitBreaker:OpenTimeoutMs"] = "45000",
        }).Build();
        var options = new HttpResilienceOptions();

        HttpResilienceServiceCollectionExtensions.BindHttpResilienceOptions(configuration, options);

        Assert.Equal(5, options.Retry!.MaxRetries);
        Assert.Equal(TimeSpan.FromMilliseconds(250), options.Retry.InitialDelay);
        Assert.Equal(0.35, options.Retry.JitterRatio);
        Assert.False(options.Retry.RetryOnTimeout);
        Assert.False(options.Retry.RetryOn5xx);
        Assert.True(options.Retry.RetryOnRequestTimeout);
        Assert.True(options.Retry.RetryOnTooManyRequests);
        Assert.False(options.Retry.RetryOnConnectionFailure);
        Assert.Equal(CircuitBreakerMode.RollingFailureRatio, options.CircuitBreaker!.Mode);
        Assert.Equal(9, options.CircuitBreaker.FailureThreshold);
        Assert.Equal(0.65, options.CircuitBreaker.FailureRatio);
        Assert.Equal(21, options.CircuitBreaker.MinimumThroughput);
        Assert.Equal(TimeSpan.FromSeconds(12), options.CircuitBreaker.SamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(45), options.CircuitBreaker.OpenTimeout);
    }

}

public sealed class NonRetryableWaveTests
{
    [Fact]
    public async Task MarkedRequestIsNotRetriedOnRetryableStatus()
    {
        var attempts = 0;
        var inner = new CountingHandler(_ =>
        {
            attempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        var handler = new PubSoftHttpResilienceHandler(new HttpResilienceOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            PerAttemptTimeout = TimeSpan.FromSeconds(2),
            Retry = new RetryPolicy { MaxRetries = 3, InitialDelay = TimeSpan.Zero }
        })
        {
            InnerHandler = inner
        };
        using var client = new HttpClient(handler);

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://service.test/exchange?code=once");
        request.MarkNonRetryable();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task UnmarkedGetIsStillRetried()
    {
        var attempts = 0;
        var inner = new CountingHandler(_ =>
        {
            attempts++;
            return Task.FromResult(attempts == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK));
        });
        var handler = new PubSoftHttpResilienceHandler(new HttpResilienceOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            PerAttemptTimeout = TimeSpan.FromSeconds(2),
            Retry = new RetryPolicy { MaxRetries = 3, InitialDelay = TimeSpan.Zero }
        })
        {
            InnerHandler = inner
        };
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync("https://service.test/status", TestContext.Current.CancellationToken);
        Assert.Equal(2, attempts);
    }

    private sealed class CountingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request);
    }
}
