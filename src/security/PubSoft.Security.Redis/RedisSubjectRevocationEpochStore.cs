using System.Globalization;
using StackExchange.Redis;

namespace PubSoft.Security.Redis;

/// <summary>
/// Redis-backed <see cref="ISubjectRevocationEpochStore"/> for multi-instance deployments. Each
/// entry is a single string key holding the epoch as unix seconds, expiring at the marker deadline.
/// Epoch writes are monotone inside a Lua script so concurrent revocation events can never move
/// the epoch backwards and resurrect already-killed tokens. Every validator instance must use the
/// same prefix + database, or revocation events never reach sibling instances.
/// </summary>
public sealed class RedisSubjectRevocationEpochStore : ISubjectRevocationEpochStore
{
    // Monotone write: only a strictly later epoch replaces the stored value (and extends the
    // expiry to the new marker deadline); equal or earlier writes are no-ops.
    private const string SetScript = """
        local existing = redis.call('GET', KEYS[1])
        if existing and tonumber(existing) >= tonumber(ARGV[1]) then
            return 0
        end
        redis.call('SET', KEYS[1], ARGV[1])
        redis.call('PEXPIREAT', KEYS[1], ARGV[2])
        return 1
        """;

    private readonly IConnectionMultiplexer _redis;
    private readonly RedisSubjectRevocationEpochStoreOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the store over an existing Redis connection.</summary>
    /// <param name="redis">Shared connection multiplexer.</param>
    /// <param name="options">Bounded options; defaults when null.</param>
    /// <param name="timeProvider">Clock; UTC real time when null.</param>
    public RedisSubjectRevocationEpochStore(
        IConnectionMultiplexer redis,
        RedisSubjectRevocationEpochStoreOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _redis = redis ?? throw new ArgumentNullException(nameof(redis));
        _options = options ?? new RedisSubjectRevocationEpochStoreOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public ValueTask SetEpochAsync(
        string subjectKey,
        DateTimeOffset epoch,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        CheckKey(subjectKey);
        if (expiresAt <= epoch)
            throw new ArgumentException("expiresAt must be later than the epoch, or the marker dies before the tokens it revokes.", nameof(expiresAt));
        if (expiresAt <= _timeProvider.GetUtcNow())
            return ValueTask.CompletedTask;

        return new ValueTask(Db().ScriptEvaluateAsync(SetScript,
            keys: new RedisKey[] { EntryKey(subjectKey) },
            values: new RedisValue[]
            {
                epoch.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                expiresAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            }));
    }

    /// <inheritdoc />
    public async ValueTask<DateTimeOffset?> GetEpochAsync(string subjectKey, CancellationToken cancellationToken = default)
    {
        CheckKey(subjectKey);
        var value = await Db().StringGetAsync(EntryKey(subjectKey)).ConfigureAwait(false);
        if (value.IsNullOrEmpty)
            return null;
        return long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds)
            ? DateTimeOffset.FromUnixTimeSeconds(unixSeconds)
            : null;
    }

    private IDatabase Db() => _redis.GetDatabase(_options.Database);

    private string EntryKey(string subjectKey) => _options.KeyPrefix + subjectKey;

    private void CheckKey(string subjectKey)
    {
        if (string.IsNullOrEmpty(subjectKey) || subjectKey.Length > _options.MaxSubjectKeyLength)
            throw new ArgumentException("Subject keys must be non-empty and within MaxSubjectKeyLength.", nameof(subjectKey));
    }
}
