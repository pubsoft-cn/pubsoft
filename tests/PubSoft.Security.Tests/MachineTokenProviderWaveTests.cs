using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Options;
using PubSoft.Tokens;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class MachineTokenProviderWaveTests
{
    [Fact]
    public async Task UnknownCredentialKeysAreRefusedByDefault()
    {
        using var provider = CreateProvider(allowUnconfigured: false);

        Assert.Null(await provider.GetTokenAsync("unknown", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnconfiguredCredentialOptInCannotExceedCacheCapacity()
    {
        using var provider = CreateProvider(allowUnconfigured: true);
        for (var index = 0; index < 1_100; index++)
            Assert.NotNull(await provider.GetTokenAsync("unknown:" + index, TestContext.Current.CancellationToken));

        var cache = GetCache(provider);
        Assert.True(cache.Count <= 1024);
    }

    private static MachineTokenProvider CreateProvider(bool allowUnconfigured)
        => new(Options.Create(new MachineTokenOptions
        {
            Issuer = "tests",
            Audience = "tests",
            SigningKey = new string('k', 32),
            AllowUnconfiguredCredentials = allowUnconfigured,
        }));

    private static ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> GetCache(MachineTokenProvider provider)
        => (ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)>)typeof(MachineTokenProvider)
            .GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(provider)!;
}
