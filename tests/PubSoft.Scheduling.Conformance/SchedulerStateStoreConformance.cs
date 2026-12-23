using Xunit;

namespace PubSoft.Scheduling.Conformance;

/// <summary>
/// Conformance suite for the <see cref="IStateStore"/> semantic contract. Inherit and implement
/// <see cref="TryCreateStore"/> to run every case against an implementation.
/// </summary>
/// <remarks>
/// The contract under test: miss-as-null, last-result overwrite, custom-state roundtrip, expiry
/// enforcement, removal, validation rules, and independence of the result/custom namespaces.
/// Keys are unique per case, so cases share backends safely without cleanup. The contract
/// deliberately does not pin reference identity (implementations may serialize) nor Metadata
/// element types after a roundtrip (JSON-backed stores materialize them as JsonElement) - callers
/// must treat stored values as immutable snapshots. The fixed seven-day last-result lifetime is
/// implementation configuration, not contract. Tenant isolation is capability-gated behind
/// <see cref="SupportsTenantIsolation"/> rather than silently weakened: an implementation without
/// it shares state across tenants, which callers in multi-tenant hosts must know.
/// </remarks>
public abstract class SchedulerStateStoreConformance
{
    /// <summary>
    /// Creates the store under test, or returns null when the backend is not available in this
    /// environment (the case skips). A configured-but-unreachable backend must throw instead - an
    /// outage is a failure, not a skip.
    /// </summary>
    protected abstract IStateStore? TryCreateStore();

    /// <summary>Extra wait beyond state expiry, giving the implementation's expiry granularity room.</summary>
    protected virtual TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// Whether state written under one tenant is invisible to other tenants. Override true only
    /// when the implementation genuinely isolates; skipping the case is the honest statement that
    /// all tenants share one keyspace.
    /// </summary>
    protected virtual bool SupportsTenantIsolation => false;

    /// <summary>Switches the ambient tenant for subsequent store operations; only called when <see cref="SupportsTenantIsolation"/> is true.</summary>
    protected virtual void SwitchTenant(long? tenantId) => throw new NotSupportedException();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Key() => $"conformance:{Guid.NewGuid():N}";

    private IStateStore RequireStore()
    {
        var store = TryCreateStore();
        Assert.SkipWhen(store is null, "The state-store backend is not available in this environment.");
        return store!;
    }

    private static JobResult Result(bool success, int statusCode, string? error = null) => new()
    {
        Success = success,
        StatusCode = statusCode,
        DelayMs = 123,
        ErrorMessage = error,
        Retryable = true,
        ExecutedAt = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero),
        ScheduledTime = new DateTimeOffset(2026, 3, 4, 5, 0, 0, TimeSpan.Zero),
        IsMisfireRecovery = true,
    };

    [Fact]
    public async Task GetLastResult_NeverWrittenReturnsNull()
    {
        var store = RequireStore();

        Assert.Null(await store.GetLastResultAsync(Key(), Cancellation));
    }

    [Fact]
    public async Task UpdateState_ThenGetLastResultRoundtripsScalarFields()
    {
        var store = RequireStore();
        var job = Key();
        var expected = Result(false, 503, "boom");

        await store.UpdateStateAsync(job, expected, Cancellation);
        var restored = await store.GetLastResultAsync(job, Cancellation);

        Assert.NotNull(restored);
        Assert.Equal(expected.Success, restored!.Success);
        Assert.Equal(expected.StatusCode, restored.StatusCode);
        Assert.Equal(expected.DelayMs, restored.DelayMs);
        Assert.Equal(expected.ErrorMessage, restored.ErrorMessage);
        Assert.Equal(expected.Retryable, restored.Retryable);
        Assert.Equal(expected.ExecutedAt, restored.ExecutedAt);
        Assert.Equal(expected.ScheduledTime, restored.ScheduledTime);
        Assert.Equal(expected.IsMisfireRecovery, restored.IsMisfireRecovery);
    }

    [Fact]
    public async Task UpdateState_LatestWriteWins()
    {
        var store = RequireStore();
        var job = Key();

        await store.UpdateStateAsync(job, Result(false, 500, "first"), Cancellation);
        await store.UpdateStateAsync(job, Result(true, 200), Cancellation);

        var restored = await store.GetLastResultAsync(job, Cancellation);
        Assert.NotNull(restored);
        Assert.True(restored!.Success);
        Assert.Equal(200, restored.StatusCode);
    }

    [Fact]
    public async Task CustomState_RoundtripsByValueEquality()
    {
        var store = RequireStore();
        var key = Key();
        var payload = new ConformanceStateValue("alpha", 42);

        await store.SetCustomStateAsync(key, payload, null, Cancellation);

        Assert.Equal(payload, await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));
    }

    [Fact]
    public async Task CustomState_OverwriteWins()
    {
        var store = RequireStore();
        var key = Key();

        await store.SetCustomStateAsync(key, new ConformanceStateValue("first", 1), null, Cancellation);
        await store.SetCustomStateAsync(key, new ConformanceStateValue("second", 2), null, Cancellation);

        Assert.Equal(new ConformanceStateValue("second", 2), await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));
    }

    [Fact]
    public async Task CustomState_ExpiryIsEnforced()
    {
        var store = RequireStore();
        var key = Key();
        var lease = TimeSpan.FromMilliseconds(300);

        await store.SetCustomStateAsync(key, new ConformanceStateValue("ephemeral", 1), lease, Cancellation);
        Assert.NotNull(await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));

        await Task.Delay(lease + ExpirationGrace, Cancellation);

        Assert.Null(await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));
    }

    [Fact]
    public async Task RemoveCustomState_DeletesTheValue()
    {
        var store = RequireStore();
        var key = Key();

        await store.SetCustomStateAsync(key, new ConformanceStateValue("gone", 1), null, Cancellation);
        await store.RemoveCustomStateAsync(key, Cancellation);

        Assert.Null(await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));
    }

    [Fact]
    public async Task RemoveCustomState_MissingKeyIsBenign()
    {
        var store = RequireStore();

        await store.RemoveCustomStateAsync(Key(), Cancellation);
    }

    [Fact]
    public async Task ResultAndCustomState_NamespacesAreIndependent()
    {
        var store = RequireStore();
        var name = Key();

        await store.UpdateStateAsync(name, Result(true, 200), Cancellation);
        await store.SetCustomStateAsync(name, new ConformanceStateValue("custom", 7), null, Cancellation);

        // Same caller-visible name in both spaces must not collide: the job result and the
        // custom value are independent entries.
        Assert.NotNull(await store.GetLastResultAsync(name, Cancellation));
        Assert.Equal(new ConformanceStateValue("custom", 7), await store.GetCustomStateAsync<ConformanceStateValue>(name, Cancellation));

        await store.RemoveCustomStateAsync(name, Cancellation);
        Assert.Null(await store.GetCustomStateAsync<ConformanceStateValue>(name, Cancellation));
        Assert.NotNull(await store.GetLastResultAsync(name, Cancellation));
    }

    [Fact]
    public async Task Validation_RejectsInvalidNamesAndKeys()
    {
        var store = RequireStore();

        foreach (var bad in new[] { null!, "", "   " })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.GetLastResultAsync(bad, Cancellation));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.UpdateStateAsync(bad, Result(true, 200), Cancellation));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.GetCustomStateAsync<ConformanceStateValue>(bad, Cancellation));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SetCustomStateAsync(bad, new ConformanceStateValue("x", 1), null, Cancellation));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.RemoveCustomStateAsync(bad, Cancellation));
        }
    }

    [Fact]
    public async Task Validation_RejectsNullValues()
    {
        var store = RequireStore();

        await Assert.ThrowsAnyAsync<ArgumentNullException>(() => store.UpdateStateAsync(Key(), null!, Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentNullException>(() => store.SetCustomStateAsync<ConformanceStateValue>(Key(), null!, null, Cancellation));
    }

    [Fact]
    public async Task Validation_RejectsNonPositiveExpiry()
    {
        var store = RequireStore();
        var key = Key();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SetCustomStateAsync(key, new ConformanceStateValue("x", 1), TimeSpan.Zero, Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SetCustomStateAsync(key, new ConformanceStateValue("x", 1), TimeSpan.FromMilliseconds(-1), Cancellation));
    }

    [Fact]
    public async Task UnicodeKeys_Roundtrip()
    {
        var store = RequireStore();
        var key = "conformance:状态:🔑";

        await store.SetCustomStateAsync(key, new ConformanceStateValue("unicode", 1), null, Cancellation);

        Assert.Equal(new ConformanceStateValue("unicode", 1), await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));
    }

    [Fact]
    public async Task TenantIsolation_StateWrittenInOneTenantIsInvisibleInAnother()
    {
        Assert.SkipWhen(!SupportsTenantIsolation, "The implementation does not isolate state per tenant.");
        var store = RequireStore()!;
        var key = Key();

        SwitchTenant(1);
        await store.SetCustomStateAsync(key, new ConformanceStateValue("tenant-one", 1), null, Cancellation);
        await store.UpdateStateAsync(key, Result(true, 200), Cancellation);

        SwitchTenant(2);
        Assert.Null(await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));
        Assert.Null(await store.GetLastResultAsync(key, Cancellation));

        SwitchTenant(1);
        Assert.Equal(new ConformanceStateValue("tenant-one", 1), await store.GetCustomStateAsync<ConformanceStateValue>(key, Cancellation));
        Assert.NotNull(await store.GetLastResultAsync(key, Cancellation));
    }

    /// <summary>Value-equality state payload (scalar properties only - collection properties are
    /// reference-compared even on records, which would make roundtrip assertions implementation-dependent).</summary>
    public sealed record ConformanceStateValue(string Name, int Count);
}
