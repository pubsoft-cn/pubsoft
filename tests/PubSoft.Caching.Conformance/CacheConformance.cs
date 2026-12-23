using Xunit;

namespace PubSoft.Caching.Conformance;

/// <summary>
/// Conformance suite for the <see cref="ICache"/> semantic contract. Inherit and implement
/// <see cref="TryCreateCache"/> to run every case against an implementation.
/// </summary>
/// <remarks>
/// The contract under test: roundtrip fidelity by value equality, miss-as-null, expiry enforcement,
/// validation rules, batch alignment with all-or-nothing pre-write validation, glob pattern removal,
/// and factory-result caching. Keys are unique per case, so cases share backends safely without
/// cleanup. The contract deliberately does not pin reference identity: implementations may store
/// serialized copies, so callers must never mutate a value after writing it nor rely on receiving
/// the same instance back. Coordination qualities that not every implementation provides
/// (single-flight stampede protection, invalidation barriers across in-flight factories) are
/// capability-gated behind <see cref="SupportsSingleFlight"/> and <see cref="SupportsInvalidationBarrier"/>
/// rather than silently weakened.
/// </remarks>
public abstract class CacheConformance
{
    /// <summary>
    /// Creates the cache under test, or returns null when the backend is not available in this
    /// environment (the case skips). A configured-but-unreachable backend must throw instead - an
    /// outage is a failure, not a skip.
    /// </summary>
    protected abstract ICache? TryCreateCache();

    /// <summary>Extra wait beyond entry expiry, giving the implementation's expiry granularity room.</summary>
    protected virtual TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Whether concurrent missing-key GetOrSet calls share exactly one factory invocation.
    /// Override true only when the implementation genuinely coordinates; skipping this case is
    /// the honest statement that callers face stampede exposure.
    /// </summary>
    protected virtual bool SupportsSingleFlight => false;

    /// <summary>
    /// Whether removing a key while a GetOrSet factory is still in flight invalidates the
    /// factory's writeback, so the removal cannot be undone by a stale resurrection. Override
    /// true only when the implementation genuinely coordinates.
    /// </summary>
    protected virtual bool SupportsInvalidationBarrier => false;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Key() => $"conformance:{Guid.NewGuid():N}";

    private static CacheTestPayload Payload(string name) => new(name, 42, "alpha");

    private ICache RequireCache()
    {
        var cache = TryCreateCache();
        Assert.SkipWhen(cache is null, "The cache backend is not available in this environment.");
        return cache!;
    }

    [Fact]
    public async Task SetThenGet_RoundtripsByValueEquality()
    {
        var cache = RequireCache();
        var key = Key();
        var payload = Payload("roundtrip");

        await cache.SetAsync(key, payload, cancellationToken: Cancellation);
        var read = await cache.GetAsync<CacheTestPayload>(key, Cancellation);

        Assert.Equal(payload, read);
    }

    [Fact]
    public async Task Get_MissReturnsNull()
    {
        var cache = RequireCache();

        Assert.Null(await cache.GetAsync<CacheTestPayload>(Key(), Cancellation));
    }

    [Fact]
    public async Task Remove_DeletesTheKey()
    {
        var cache = RequireCache();
        var key = Key();

        await cache.SetAsync(key, Payload("gone"), cancellationToken: Cancellation);
        await cache.RemoveAsync(key, Cancellation);

        Assert.Null(await cache.GetAsync<CacheTestPayload>(key, Cancellation));
        Assert.False(await cache.ExistsAsync(key, Cancellation));
    }

    [Fact]
    public async Task Exists_ReflectsState()
    {
        var cache = RequireCache();
        var key = Key();

        Assert.False(await cache.ExistsAsync(key, Cancellation));
        await cache.SetAsync(key, Payload("present"), cancellationToken: Cancellation);
        Assert.True(await cache.ExistsAsync(key, Cancellation));
    }

    [Fact]
    public async Task Set_OnExistingKeyOverwrites()
    {
        var cache = RequireCache();
        var key = Key();

        await cache.SetAsync(key, Payload("first"), cancellationToken: Cancellation);
        await cache.SetAsync(key, Payload("second"), cancellationToken: Cancellation);

        Assert.Equal("second", (await cache.GetAsync<CacheTestPayload>(key, Cancellation))!.Name);
    }

    [Fact]
    public async Task Expiry_IsEnforced()
    {
        var cache = RequireCache();
        var key = Key();
        var lease = TimeSpan.FromMilliseconds(300);

        await cache.SetAsync(key, Payload("ephemeral"), lease, Cancellation);
        Assert.NotNull(await cache.GetAsync<CacheTestPayload>(key, Cancellation));

        await Task.Delay(lease + ExpirationGrace, Cancellation);

        Assert.Null(await cache.GetAsync<CacheTestPayload>(key, Cancellation));
        Assert.False(await cache.ExistsAsync(key, Cancellation));
    }

    [Fact]
    public async Task NonPositiveExpiry_IsRejectedEverywhere()
    {
        var cache = RequireCache();
        var key = Key();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SetAsync(key, Payload("x"), TimeSpan.Zero, Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SetAsync(key, Payload("x"), TimeSpan.FromMilliseconds(-1), Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SetManyAsync(new[] { new KeyValuePair<string, CacheTestPayload>(key, Payload("x")) }, TimeSpan.Zero, Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.GetOrSetAsync<CacheTestPayload>(key, () => Task.FromResult(Payload("x")!), TimeSpan.Zero, Cancellation));
    }

    [Fact]
    public async Task InvalidKeys_AreRejectedEverywhere()
    {
        var cache = RequireCache();

        foreach (var bad in new[] { null!, "", "   " })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.GetAsync<CacheTestPayload>(bad, Cancellation));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SetAsync(bad, Payload("x"), cancellationToken: Cancellation));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.RemoveAsync(bad, Cancellation));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.ExistsAsync(bad, Cancellation));
        }
    }

    [Fact]
    public async Task NullValue_IsRejected()
    {
        var cache = RequireCache();

        await Assert.ThrowsAnyAsync<ArgumentNullException>(() => cache.SetAsync<CacheTestPayload>(Key(), null!, cancellationToken: Cancellation));
    }

    [Fact]
    public async Task GetMany_AlignsResultsWithKeysIncludingMisses()
    {
        var cache = RequireCache();
        var present = Key();
        var missing = Key();

        await cache.SetAsync(present, Payload("here"), cancellationToken: Cancellation);
        var result = await cache.GetManyAsync<CacheTestPayload>([present, missing], Cancellation);

        Assert.Equal(2, result.Count);
        Assert.Equal(Payload("here"), result[present]);
        Assert.True(result.ContainsKey(missing));
        Assert.Null(result[missing]);
    }

    [Fact]
    public async Task GetMany_EmptyInputReturnsEmpty()
    {
        var cache = RequireCache();

        Assert.Empty(await cache.GetManyAsync<CacheTestPayload>([], Cancellation));
    }

    [Fact]
    public async Task SetMany_ThenGetManyRoundtrips()
    {
        var cache = RequireCache();
        var first = Key();
        var second = Key();

        await cache.SetManyAsync(new[]
        {
            new KeyValuePair<string, CacheTestPayload>(first, Payload("one")),
            new KeyValuePair<string, CacheTestPayload>(second, Payload("two")),
        }, cancellationToken: Cancellation);

        var result = await cache.GetManyAsync<CacheTestPayload>([first, second], Cancellation);
        Assert.Equal(Payload("one"), result[first]);
        Assert.Equal(Payload("two"), result[second]);
    }

    [Fact]
    public async Task SetMany_ValidationFailureWritesNothing()
    {
        var cache = RequireCache();
        var valid = Key();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SetManyAsync(new[]
        {
            new KeyValuePair<string, CacheTestPayload>(valid, Payload("must-not-land")),
            new KeyValuePair<string, CacheTestPayload>("", Payload("invalid-key")),
        }, cancellationToken: Cancellation));

        // Pre-write validation is all-or-nothing: the valid entry must not have been written
        // before the invalid one was rejected.
        Assert.Null(await cache.GetAsync<CacheTestPayload>(valid, Cancellation));
    }

    [Fact]
    public async Task RemoveMany_RemovesEveryKey()
    {
        var cache = RequireCache();
        var first = Key();
        var second = Key();

        await cache.SetManyAsync(new[]
        {
            new KeyValuePair<string, CacheTestPayload>(first, Payload("one")),
            new KeyValuePair<string, CacheTestPayload>(second, Payload("two")),
        }, cancellationToken: Cancellation);
        await cache.RemoveManyAsync([first, second], Cancellation);

        Assert.False(await cache.ExistsAsync(first, Cancellation));
        Assert.False(await cache.ExistsAsync(second, Cancellation));
    }

    [Fact]
    public async Task RemoveByPattern_RemovesMatchingKeysOnly()
    {
        var cache = RequireCache();
        var scope = Guid.NewGuid().ToString("N");
        var match1 = $"confpat:{scope}:item:1";
        var match2 = $"confpat:{scope}:item:2";
        var other = $"confpat:{scope}:other:1";

        foreach (var (key, name) in new[] { (match1, "m1"), (match2, "m2"), (other, "o") })
            await cache.SetAsync(key, Payload(name), cancellationToken: Cancellation);

        await cache.RemoveByPatternAsync($"confpat:{scope}:item:*", Cancellation);

        Assert.False(await cache.ExistsAsync(match1, Cancellation));
        Assert.False(await cache.ExistsAsync(match2, Cancellation));
        Assert.True(await cache.ExistsAsync(other, Cancellation));
    }

    [Fact]
    public async Task RemoveByPattern_QuestionMarkMatchesExactlyOneCharacter()
    {
        var cache = RequireCache();
        var scope = Guid.NewGuid().ToString("N");
        var oneChar = $"confq:{scope}:ab";
        var twoChars = $"confq:{scope}:abc";

        await cache.SetAsync(oneChar, Payload("one"), cancellationToken: Cancellation);
        await cache.SetAsync(twoChars, Payload("two"), cancellationToken: Cancellation);

        await cache.RemoveByPatternAsync($"confq:{scope}:a?", Cancellation);

        Assert.False(await cache.ExistsAsync(oneChar, Cancellation));
        Assert.True(await cache.ExistsAsync(twoChars, Cancellation));
    }

    [Fact]
    public async Task RemoveByPattern_NoMatchesIsBenign()
    {
        var cache = RequireCache();

        await cache.RemoveByPatternAsync($"confnomatch:{Guid.NewGuid():N}:*", Cancellation);
    }

    [Fact]
    public async Task RemoveByPattern_RejectsInvalidPatterns()
    {
        var cache = RequireCache();

        foreach (var bad in new[] { null!, "", "   " })
            await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.RemoveByPatternAsync(bad, Cancellation));
    }

    [Fact]
    public async Task UnicodeKeys_Roundtrip()
    {
        var cache = RequireCache();
        var key = "conformance:缓存:🔑";

        await cache.SetAsync(key, Payload("unicode"), cancellationToken: Cancellation);

        Assert.Equal(Payload("unicode"), await cache.GetAsync<CacheTestPayload>(key, Cancellation));
    }

    [Fact]
    public async Task LongKeys_Roundtrip()
    {
        var cache = RequireCache();
        var key = "conformance:" + new string('k', 200);

        await cache.SetAsync(key, Payload("longkey"), cancellationToken: Cancellation);

        Assert.Equal(Payload("longkey"), await cache.GetAsync<CacheTestPayload>(key, Cancellation));
    }

    [Fact]
    public async Task GetOrSet_CachesFactoryResult()
    {
        var cache = RequireCache();
        var key = Key();
        var invocations = 0;

        var first = await cache.GetOrSetAsync(key, () =>
        {
            Interlocked.Increment(ref invocations);
            return Task.FromResult(Payload("materialized"));
        }, cancellationToken: Cancellation);
        var second = await cache.GetOrSetAsync(key, () =>
        {
            Interlocked.Increment(ref invocations);
            return Task.FromResult(Payload("materialized"));
        }, cancellationToken: Cancellation);

        Assert.Equal(Payload("materialized"), first);
        Assert.Equal(Payload("materialized"), second);
        Assert.Equal(1, invocations);
    }

    [Fact]
    public async Task GetOrSet_NullFactoryResultIsNotCached()
    {
        var cache = RequireCache();
        var key = Key();
        var invocations = 0;

        Task<CacheTestPayload?> Factory()
        {
            Interlocked.Increment(ref invocations);
            return Task.FromResult<CacheTestPayload?>(null);
        }

        var first = await cache.GetOrSetAsync<CacheTestPayload>(key, Factory!, cancellationToken: Cancellation);
        var second = await cache.GetOrSetAsync<CacheTestPayload>(key, Factory!, cancellationToken: Cancellation);

        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal(2, invocations);
    }

    [Fact]
    public async Task GetOrSet_ConcurrentCallersAllObserveTheFactoryValue()
    {
        var cache = RequireCache();
        var key = Key();

        var values = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
            cache.GetOrSetAsync(key, async () =>
            {
                await Task.Delay(20);
                return Payload("shared");
            }, cancellationToken: Cancellation)));

        Assert.All(values, value => Assert.Equal(Payload("shared"), value));
        Assert.Equal(Payload("shared"), await cache.GetAsync<CacheTestPayload>(key, Cancellation));
    }

    [Fact]
    public async Task GetOrSet_ConcurrentMissesShareExactlyOneFactoryInvocation()
    {
        Assert.SkipWhen(!SupportsSingleFlight, "The implementation does not coordinate single-flight factory execution.");
        var cache = RequireCache()!;
        var key = Key();
        var invocations = 0;

        var values = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
            cache.GetOrSetAsync(key, async () =>
            {
                Interlocked.Increment(ref invocations);
                await Task.Delay(20);
                return Payload("single");
            }, cancellationToken: Cancellation)));

        Assert.All(values, value => Assert.Equal(Payload("single"), value));
        Assert.Equal(1, invocations);
    }

    [Fact]
    public async Task Remove_DuringInFlightFactoryInvalidatesWriteback()
    {
        Assert.SkipWhen(!SupportsInvalidationBarrier, "The implementation does not treat removal as an invalidation barrier for in-flight factory writebacks.");
        var cache = RequireCache()!;
        var key = Key();
        var factoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource<CacheTestPayload>(TaskCreationOptions.RunContinuationsAsynchronously);

        var getOrSet = cache.GetOrSetAsync(key, async () =>
        {
            factoryStarted.SetResult();
            return await releaseFactory.Task;
        }, cancellationToken: Cancellation);

        await factoryStarted.Task.WaitAsync(Cancellation);
        await cache.RemoveAsync(key, Cancellation);
        releaseFactory.SetResult(Payload("stale"));
        Assert.Equal(Payload("stale"), await getOrSet);

        // The removal is an invalidation barrier: the factory value must not resurrect the key.
        Assert.Null(await cache.GetAsync<CacheTestPayload>(key, Cancellation));
    }

    /// <summary>Value-equality payload type (scalar properties only: collection properties are reference-compared
    /// even on records, which would make the roundtrip assertions implementation-dependent). JSON roundtrips preserve equality.</summary>
    public sealed record CacheTestPayload(string Name, int Count, string Tag);
}
