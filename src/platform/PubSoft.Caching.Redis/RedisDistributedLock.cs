using System.Security.Cryptography;
using StackExchange.Redis;

namespace PubSoft.Caching.Redis;


/// <summary>
/// Redis-backed <see cref="IDistributedLock"/> with lease expiry, owner-token
/// compare-and-delete release, and a monotonic fencing token per acquisition.
/// </summary>
/// <remarks>
/// Acquire is a single atomic Lua script (EXISTS check + INCR fence + SET lease -- INCR runs
/// before SET so a polluted counter cannot leave an ownerless lease) and release only deletes
/// when the owner token still matches. There is no automatic renewal: choose an expiry
/// longer than the protected operation, or use <see cref="IFencedLockHandle.ExtendAsync"/>;
/// expiry during a hold is a real possibility the fencing token exists to defend against.
/// Lock and fence keys share a Redis Cluster hash tag. Redis failures propagate -- there is no
/// in-memory fallback. Mutual exclusion still assumes the protected resource honors fencing.
/// Cancelling <see cref="AcquireAsync"/> abandons the wait, not the operation: if Redis already
/// acquired the lock, the lease is released best-effort so no ownerless lease blocks the key.
/// </remarks>
public sealed class RedisDistributedLock : IDistributedLock
{
    // KEYS[1] = lock key, KEYS[2] = fence key; ARGV[1] = owner token, ARGV[2] = lease ms,
    // ARGV[3] = fence ttl ms, or -1 to keep the counter persistent (PERSIST clears any
    // TTL left by a previously finite-retention deployment).
    // EXISTS-then-SET inside one atomic script is NX-equivalent; INCR runs before SET so a
    // polluted/non-integer counter errors out *without* leaving an ownerless lease behind.
    private const string AcquireScript = """
        if redis.call('EXISTS', KEYS[1]) == 0 then
            local fence = redis.call('INCR', KEYS[2])
            redis.call('SET', KEYS[1], ARGV[1], 'PX', ARGV[2])
            if tonumber(ARGV[3]) > 0 then
                redis.call('PEXPIRE', KEYS[2], ARGV[3])
            else
                redis.call('PERSIST', KEYS[2])
            end
            return fence
        end
        return false
        """;

    private const string ReleaseScript =
        "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) else return 0 end";

    // KEYS[1] = lock key, KEYS[2] = fence key; ARGV[1] = owner token, ARGV[2] = lease ms,
    // ARGV[3] = fence ttl ms (lease + retention), or -1 to keep the counter persistent.
    // Renewing the lease must also extend a finite-retention fence counter - otherwise the
    // counter can expire mid-hold and the next acquisition's token regresses.
    private const string ExtendScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then
            redis.call('PEXPIRE', KEYS[1], ARGV[2])
            if tonumber(ARGV[3]) > 0 then
                redis.call('PEXPIRE', KEYS[2], ARGV[3])
            else
                redis.call('PERSIST', KEYS[2])
            end
            return 1
        end
        return 0
        """;

    private static readonly TimeSpan MinPollInterval = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan MaxPollInterval = TimeSpan.FromMilliseconds(200);

    private readonly IConnectionMultiplexer _connection;
    private readonly RedisDistributedLockOptions _options;
    private readonly TimeProvider _timeProvider = TimeProvider.System;

    /// <summary>Creates the lock over a shared multiplexer.</summary>
    public RedisDistributedLock(
        IConnectionMultiplexer connection,
        RedisDistributedLockOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var sourceOptions = options ?? new RedisDistributedLockOptions();
        _options = new RedisDistributedLockOptions
        {
            Database = sourceOptions.Database,
            KeyPrefix = sourceOptions.KeyPrefix,
            FenceRetention = sourceOptions.FenceRetention
        };
        _options.Validate();
        _connection = connection;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private IDatabase Database => _connection.GetDatabase(_options.Database);

    /// <inheritdoc />
    /// <returns>An <see cref="IFencedLockHandle"/> on success, or null when the wait deadline elapsed.</returns>
    public async Task<IAsyncDisposable?> AcquireAsync(
        string key,
        TimeSpan expiry,
        TimeSpan? waitTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (key.Length >= 256)
            throw new ArgumentOutOfRangeException(nameof(key), "Lock keys must stay bounded in size.");
        var expiryMilliseconds = ValidateExpiry(expiry, nameof(expiry));
        if (waitTimeout is { } timeout && timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(waitTimeout));
        if (waitTimeout == Timeout.InfiniteTimeSpan)
            waitTimeout = null;

        // The {...} wrapper is the Cluster hash tag pinning lock and fence keys to one slot.
        // Keys containing braces corrupt tag extraction (a leading '}' yields an empty tag and
        // the fence suffix falls outside it, breaking the co-slot guarantee the fencing design
        // relies on) - reject them loudly instead of silently weakening mutual exclusion.
        if (key.Contains('{') || key.Contains('}'))
            throw new ArgumentException("Lock keys must not contain '{' or '}' - they corrupt the Redis Cluster hash tag.", nameof(key));
        if (_options.KeyPrefix.Contains('{') || _options.KeyPrefix.Contains('}'))
            throw new InvalidOperationException("Lock key prefixes must not contain '{' or '}' - they corrupt the Redis Cluster hash tag.");

        var lockKey = (RedisKey)$"{_options.KeyPrefix}{{{key}}}";
        var fenceKey = (RedisKey)$"{_options.KeyPrefix}{{{key}}}:fence";
        var deadline = waitTimeout is { } wait
            ? _timeProvider.GetUtcNow() + wait
            : (DateTimeOffset?)null;
        var pollInterval = MinPollInterval;
        var fenceTtlMilliseconds = FenceTtlMilliseconds(expiry);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ownerToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var evalTask = Database.ScriptEvaluateAsync(
                    AcquireScript,
                    [lockKey, fenceKey],
                    [ownerToken, expiryMilliseconds, fenceTtlMilliseconds]);
            RedisResult result;
            try
            {
                result = await evalTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Abandoning the wait does not undo the script: Redis may still acquire the
                // lock, which would leave an ownerless lease blocking the key until expiry.
                // If the evaluation completes with an acquisition, release it best-effort -
                // cancellation means the outcome was unknown, not that nothing happened.
                _ = ReleaseIfAcquiredAsync(evalTask, lockKey, ownerToken); // pubsoft:exempt PUBSOFT062 "fire-and-forget cleanup: internally swallows all faults; the lease TTL is the backstop"
                throw;
            }

            if (!result.IsNull)
                return new LockHandle(this, key, lockKey, fenceKey, ownerToken, (long)result!);

            var remaining = deadline - _timeProvider.GetUtcNow();
            if (remaining is { } left && left <= TimeSpan.Zero)
                return null;

            var delay = remaining is { } bounded && bounded < pollInterval ? bounded : pollInterval;
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            pollInterval = pollInterval + pollInterval > MaxPollInterval
                ? MaxPollInterval
                : pollInterval + pollInterval;
        }
    }

    private async Task ReleaseIfAcquiredAsync(Task<RedisResult> evalTask, RedisKey lockKey, string ownerToken)
    {
        try
        {
            var result = await evalTask.ConfigureAwait(false);
            if (!result.IsNull)
                await ReleaseAsync(lockKey, ownerToken).ConfigureAwait(false);
        }
        catch // pubsoft:exempt PUBSOFT041 "best-effort cleanup: eval or release failure leaves the lease to expire on its own - no lock stuck, nothing actionable to log"
        {
            // Best-effort only: if the evaluation or the cleanup itself fails, the lease
            // still expires on its own - worse than a prompt release, never a stuck lock.
        }
    }

    private async Task ReleaseAsync(RedisKey lockKey, string ownerToken)
    {
        await Database.ScriptEvaluateAsync(ReleaseScript, [lockKey], [ownerToken])
            .ConfigureAwait(false);
    }

    private async Task<bool> ExtendAsync(
        RedisKey lockKey,
        RedisKey fenceKey,
        string ownerToken,
        TimeSpan expiry,
        CancellationToken cancellationToken)
    {
        var expiryMilliseconds = ValidateExpiry(expiry, nameof(expiry));

        var extended = await Database.ScriptEvaluateAsync(
                ExtendScript,
                [lockKey, fenceKey],
                [ownerToken, expiryMilliseconds, FenceTtlMilliseconds(expiry)])
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        return (long)extended! == 1;
    }

    private long FenceTtlMilliseconds(TimeSpan lease)
        => _options.FenceRetention == Timeout.InfiniteTimeSpan
            ? -1L
            : (long)Math.Ceiling((lease + _options.FenceRetention).TotalMilliseconds);

    private static long ValidateExpiry(TimeSpan expiry, string parameterName)
    {
        if (expiry < TimeSpan.FromMilliseconds(1) || expiry > TimeSpan.FromDays(7))
            throw new ArgumentOutOfRangeException(parameterName, "Lease expiry must be between 1 millisecond and 7 days.");
        return (long)expiry.TotalMilliseconds;
    }

    private sealed class LockHandle(
        RedisDistributedLock owner, string key, RedisKey lockKey, RedisKey fenceKey, string ownerToken, long fencingToken)
        : IFencedLockHandle
    {
        private int _disposed;

        public string Key => key;

        public long FencingToken => fencingToken;

        public Task<bool> ExtendAsync(TimeSpan expiry, CancellationToken cancellationToken = default)
            => owner.ExtendAsync(lockKey, fenceKey, ownerToken, expiry, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                await owner.ReleaseAsync(lockKey, ownerToken).ConfigureAwait(false);
        }
    }
}
