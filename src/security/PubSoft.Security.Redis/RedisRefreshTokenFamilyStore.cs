using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using StackExchange.Redis;

namespace PubSoft.Security.Redis;

/// <summary>
/// Redis-backed <see cref="IRefreshTokenFamilyStore"/> for multi-instance deployments.
/// <para>
/// Key layout (cluster-safe via <c>{f:familyId}</c> hash tags):
/// <list type="bullet">
/// <item><c>{prefix}{f:familyId}:tok:{hash}</c> - token record hash.</item>
/// <item><c>{prefix}{f:familyId}:fam</c> - family revocation marker (same slot as its tokens).</item>
/// <item><c>{prefix}tokptr:{hash}</c> - lookup pointer from token hash to familyId.</item>
/// <item><c>{prefix}sub:{subject}</c> - subject -> familyIds index.</item>
/// </list>
/// The consume script runs on the token key and derives the same-slot marker key, so the
/// revoked-marker check and the consumed flip are one atomic step.
/// </para>
/// </summary>
public sealed class RedisRefreshTokenFamilyStore : IRefreshTokenFamilyStore
{
    private const int MaxIdLength = 64;
    private const int ClusterSlotCount = 16384;

    private static readonly Meter MetricsMeter = new("PubSoft.Security.Redis");
    private static readonly Counter<long> SaveRetryExhausted = MetricsMeter.CreateCounter<long>(
        "pubsoft.security.redis.refresh_token.save_retry_exhausted", "operations");
    private static readonly Counter<long> SubjectIndexRecoveredFamilies = MetricsMeter.CreateCounter<long>(
        "pubsoft.security.redis.refresh_token.subject_index_recovered_families", "families");

    // Saves one token record atomically (hash fields + absolute expiry) - single key.
    private const string SaveTokenScript = """
        redis.call('HSET', KEYS[1], 'fam', ARGV[1], 'sub', ARGV[2], 'iat', ARGV[3], 'texp', ARGV[4], 'fexp', ARGV[5], 'used', '0')
        redis.call('PEXPIREAT', KEYS[1], ARGV[4])
        """;

    // Indexes familyId under the subject and extends the index TTL monotonically - single key.
    private const string SaveSubjectIndexScript = """
        redis.call('SADD', KEYS[1], ARGV[1])
        local ttl = redis.call('PTTL', KEYS[1])
        if ttl < tonumber(ARGV[2]) then redis.call('PEXPIRE', KEYS[1], ARGV[2]) end
        """;

    private const string ConsumeScript = """
        if redis.call('EXISTS', KEYS[1]) ~= 1 then return 1 end
        if redis.call('EXISTS', KEYS[2]) == 1 then return 2 end
        if redis.call('HGET', KEYS[1], 'used') == '1' then return 1 end
        redis.call('HSET', KEYS[1], 'used', '1')
        return 0
        """;

    private readonly IConnectionMultiplexer _redis;
    private readonly RedisRefreshTokenFamilyStoreOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the store over an existing Redis connection.</summary>
    /// <param name="redis">Shared connection multiplexer.</param>
    /// <param name="options">Bounded options; defaults when null.</param>
    /// <param name="timeProvider">Clock; UTC real time when null.</param>
    public RedisRefreshTokenFamilyStore(IConnectionMultiplexer redis, RedisRefreshTokenFamilyStoreOptions? options = null, TimeProvider? timeProvider = null)
    {
        _redis = redis ?? throw new ArgumentNullException(nameof(redis));
        _options = options ?? new RedisRefreshTokenFamilyStoreOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async ValueTask<RefreshTokenFamilyRecord?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        CheckHash(tokenHash);
        var familyId = await ReadFamilyIdAsync(tokenHash).ConfigureAwait(false);
        if (familyId is null)
            return null;

        var entries = await Db().HashGetAllAsync(TokenKey(familyId, tokenHash)).ConfigureAwait(false);
        if (entries.Length == 0)
            return null;

        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var entry in entries)
            fields[entry.Name.ToString()] = entry.Value.ToString();

        return new RefreshTokenFamilyRecord(
            tokenHash,
            familyId,
            fields.GetValueOrDefault("sub") ?? string.Empty,
            FromMs(fields.GetValueOrDefault("iat")),
            FromMs(fields.GetValueOrDefault("texp")),
            FromMs(fields.GetValueOrDefault("fexp")),
            string.Equals(fields.GetValueOrDefault("used"), "1", StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(RefreshTokenFamilyRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        CheckId(record.FamilyId, nameof(record));
        if (string.IsNullOrEmpty(record.Subject) || record.Subject.Length > _options.MaxSubjectLength)
            throw new ArgumentException("Subject must be non-empty and within MaxSubjectLength.", nameof(record));
        CheckHash(record.TokenHash);
        var now = _timeProvider.GetUtcNow();
        if (record.TokenExpiresAt <= now || record.FamilyExpiresAt <= now)
            throw new ArgumentException("Token and family expiry must both be in the future.", nameof(record));

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await SaveOnceAsync(record, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (IsTransientRedisFailure(exception))
            {
                if (attempt >= _options.SaveMaxAttempts)
                {
                    SaveRetryExhausted.Add(1);
                    throw;
                }

                await Task.Delay(GetSaveRetryDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<RefreshConsumeResult> TryConsumeAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        CheckHash(tokenHash);
        var familyId = await ReadFamilyIdAsync(tokenHash).ConfigureAwait(false);
        if (familyId is null)
            return RefreshConsumeResult.AlreadyConsumed;

        var result = (long)(await Db().ScriptEvaluateAsync(ConsumeScript,
            keys: new RedisKey[] { TokenKey(familyId, tokenHash), FamilyKey(familyId) },
            values: Array.Empty<RedisValue>()).ConfigureAwait(false));

        return result switch
        {
            0 => RefreshConsumeResult.Consumed,
            1 => RefreshConsumeResult.AlreadyConsumed,
            _ => RefreshConsumeResult.FamilyRevoked
        };
    }

    /// <inheritdoc />
    public ValueTask RevokeFamilyAsync(string familyId, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        CheckId(familyId, nameof(familyId));
        var ttl = until - _timeProvider.GetUtcNow();
        return ttl <= TimeSpan.Zero
            ? ValueTask.CompletedTask
            : new ValueTask(Db().StringSetAsync(FamilyKey(familyId), "1", ttl));
    }

    /// <inheritdoc />
    public async ValueTask<int> RevokeSubjectAsync(string subject, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > _options.MaxSubjectLength)
            throw new ArgumentException("Subject must be non-empty and within MaxSubjectLength.", nameof(subject));

        var ttl = until - _timeProvider.GetUtcNow();
        if (ttl <= TimeSpan.Zero)
            return 0;

        var db = Db();
        var indexedFamilyIds = await db.SetMembersAsync(SubjectKey(subject)).ConfigureAwait(false);
        var familyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var familyId in indexedFamilyIds)
        {
            if (familyId.HasValue)
                familyIds.Add(familyId.ToString());
        }

        if (_options.RevocationScanFallbackEnabled)
        {
            var scannedFamilyIds = await ScanSubjectFamiliesAsync(subject, cancellationToken).ConfigureAwait(false);
            var recovered = 0;
            foreach (var familyId in scannedFamilyIds)
            {
                if (familyIds.Add(familyId))
                    recovered++;
            }

            if (recovered > 0)
                SubjectIndexRecoveredFamilies.Add(recovered);
        }

        if (familyIds.Count == 0)
            return 0;

        var batch = db.CreateBatch();
        var tasks = new List<Task>(familyIds.Count);
        foreach (var familyId in familyIds)
            tasks.Add(batch.StringSetAsync(FamilyKey(familyId), "1", ttl));
        batch.Execute();
        await Task.WhenAll(tasks).ConfigureAwait(false);

        var indexedValues = new RedisValue[familyIds.Count];
        var valueIndex = 0;
        foreach (var familyId in familyIds)
            indexedValues[valueIndex++] = familyId;
        await db.SetRemoveAsync(SubjectKey(subject), indexedValues).ConfigureAwait(false);
        return familyIds.Count;
    }

    private async Task SaveOnceAsync(RefreshTokenFamilyRecord record, CancellationToken cancellationToken)
    {
        var db = Db();
        await db.ScriptEvaluateAsync(SaveTokenScript,
            keys: new RedisKey[] { TokenKey(record.FamilyId, record.TokenHash) },
            values: new RedisValue[]
            {
                record.FamilyId,
                record.Subject,
                ToMs(record.IssuedAt).ToString(CultureInfo.InvariantCulture),
                ToMs(record.TokenExpiresAt).ToString(CultureInfo.InvariantCulture),
                ToMs(record.FamilyExpiresAt).ToString(CultureInfo.InvariantCulture)
            }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var pointerTtl = record.TokenExpiresAt - _timeProvider.GetUtcNow();
        if (pointerTtl > TimeSpan.Zero)
            await db.StringSetAsync(PointerKey(record.TokenHash), record.FamilyId, pointerTtl).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var subjectTtlMs = Math.Max(1, ToMs(record.FamilyExpiresAt) - ToMs(_timeProvider.GetUtcNow()));
        await db.ScriptEvaluateAsync(SaveSubjectIndexScript,
            keys: new RedisKey[] { SubjectKey(record.Subject) },
            values: new RedisValue[] { record.FamilyId, subjectTtlMs.ToString(CultureInfo.InvariantCulture) }).ConfigureAwait(false);
    }

    [PubSoft.Core.BoundedCost("emergency subject-index reconciliation scan; bounded by MaxRevocationScanKeys")]
    private async Task<HashSet<string>> ScanSubjectFamiliesAsync(string subject, CancellationToken cancellationToken)
    {
        var matches = new HashSet<string>(StringComparer.Ordinal);
        var scannedKeys = 0;
        var scanPattern = TokenScanPattern();
        var keyHead = _options.KeyPrefix + "{f:";
        var database = Db();

        var scanTargets = GetScanEndpoints();
        var scannedEndpoints = 0;
        foreach (var endpoint in scanTargets.Endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var server = _redis.GetServer(endpoint);
            if (server.IsReplica)
            {
                if (scanTargets.ClusterTopology)
                    throw new InvalidOperationException($"Refresh-token subject-index reconciliation expected Redis endpoint {endpoint} to be a cluster primary but found a replica; revocation is aborted loudly rather than completed from a stale partial topology.");
                continue;
            }
            if (!server.IsConnected)
                throw new InvalidOperationException($"Refresh-token subject-index reconciliation cannot scan disconnected Redis endpoint {endpoint}; revocation is aborted loudly rather than completed from a partial key view.");
            scannedEndpoints++;

            var keys = new List<RedisKey>(_options.RevocationScanPageSize);
            await foreach (var key in server.KeysAsync(
                    database: _options.Database,
                    pattern: scanPattern,
                    pageSize: _options.RevocationScanPageSize)
                .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                scannedKeys++;
                if (scannedKeys > _options.MaxRevocationScanKeys)
                    throw new InvalidOperationException($"Refresh-token subject-index reconciliation scan exceeded the bounded key budget ({_options.MaxRevocationScanKeys}). Raise MaxRevocationScanKeys deliberately or narrow KeyPrefix before retrying.");

                keys.Add(key);
                if (keys.Count < _options.RevocationScanPageSize)
                    continue;

                await AddMatchingSubjectFamiliesAsync(database, keys, keyHead, subject, matches).ConfigureAwait(false);
                keys.Clear();
            }

            if (keys.Count > 0)
                await AddMatchingSubjectFamiliesAsync(database, keys, keyHead, subject, matches).ConfigureAwait(false);
        }

        if (scannedEndpoints == 0)
            throw new InvalidOperationException("Refresh-token subject-index reconciliation found no connected non-replica Redis endpoint to scan; revocation is aborted loudly rather than completed from a partial key view.");

        return matches;
    }

    private (IReadOnlyList<EndPoint> Endpoints, bool ClusterTopology) GetScanEndpoints()
    {
        var endpoints = _redis.GetEndPoints().Distinct().ToArray();
        foreach (var endpoint in endpoints)
        {
            var configuration = _redis.GetServer(endpoint).ClusterConfiguration;
            if (configuration is null)
                continue;

            var primaryNodes = configuration.Nodes
                .Where(node => !node.IsReplica && node.EndPoint is not null)
                .GroupBy(node => string.IsNullOrEmpty(node.NodeId) ? node.EndPoint!.ToString() : node.NodeId, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToArray();
            if (primaryNodes.Length == 0 || !CoversAllClusterSlots(primaryNodes))
                throw new InvalidOperationException("Refresh-token subject-index reconciliation cannot derive a complete Redis Cluster primary topology; revocation is aborted loudly rather than completed from a partial key view.");
            return (primaryNodes.Select(node => node.EndPoint!).ToArray(), true);
        }

        // Standalone/proxied Redis has no cluster topology view; scan the distinct
        // endpoint set and let the per-endpoint connectivity check fail loudly if
        // it cannot provide a complete key view.
        return (endpoints, false);
    }

    private static bool CoversAllClusterSlots(IEnumerable<ClusterNode> primaryNodes)
    {
        var nextSlot = 0;
        foreach (var range in primaryNodes.SelectMany(node => node.Slots).OrderBy(range => range.From).ThenBy(range => range.To))
        {
            if (range.From > nextSlot)
                return false;
            if (range.To >= nextSlot)
                nextSlot = range.To + 1;
            if (nextSlot >= ClusterSlotCount)
                return true;
        }

        return nextSlot >= ClusterSlotCount;
    }

    private async Task AddMatchingSubjectFamiliesAsync(
        IDatabase database,
        IReadOnlyList<RedisKey> keys,
        string keyHead,
        string subject,
        HashSet<string> matches)
    {
        var batch = database.CreateBatch();
        var reads = new Task<RedisValue[]>[keys.Count];
        var fields = new RedisValue[] { "sub", "fexp" };
        for (var index = 0; index < keys.Count; index++)
            reads[index] = batch.HashGetAsync(keys[index], fields);
        batch.Execute();
        var results = await Task.WhenAll(reads).ConfigureAwait(false);

        var nowMs = ToMs(_timeProvider.GetUtcNow());
        for (var index = 0; index < results.Length; index++)
        {
            var values = results[index];
            if (values.Length < 2 || !values[0].HasValue)
                continue;
            if (!string.Equals(values[0].ToString(), subject, StringComparison.Ordinal))
                continue;
            if (!long.TryParse(values[1].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var familyExpiryMs)
                || familyExpiryMs <= nowMs)
                continue;

            var familyId = ExtractFamilyId(keys[index].ToString(), keyHead);
            if (familyId is not null)
                matches.Add(familyId);
        }
    }

    private async Task<string?> ReadFamilyIdAsync(string tokenHash)
    {
        var value = await Db().StringGetAsync(PointerKey(tokenHash)).ConfigureAwait(false);
        return value.HasValue ? value.ToString() : null;
    }

    private IDatabase Db() => _redis.GetDatabase(_options.Database);

    private string TokenKey(string familyId, string tokenHash) => _options.KeyPrefix + "{f:" + familyId + "}:tok:" + tokenHash;

    private string FamilyKey(string familyId) => _options.KeyPrefix + "{f:" + familyId + "}:fam";

    private string PointerKey(string tokenHash) => _options.KeyPrefix + "tokptr:" + tokenHash;

    private string SubjectKey(string subject) => _options.KeyPrefix + "sub:" + subject;

    private string TokenScanPattern() => EscapeRedisPattern(_options.KeyPrefix) + "{f:*}:tok:*";

    private TimeSpan GetSaveRetryDelay(int failedAttempt)
    {
        var delayMs = _options.SaveRetryInitialDelay.TotalMilliseconds * (1 << (failedAttempt - 1));
        return TimeSpan.FromMilliseconds(Math.Min(delayMs, _options.SaveRetryMaxDelay.TotalMilliseconds));
    }

    private static string? ExtractFamilyId(string tokenKey, string keyHead)
    {
        if (!tokenKey.StartsWith(keyHead, StringComparison.Ordinal))
            return null;
        var familyStart = keyHead.Length;
        var familyEnd = tokenKey.IndexOf("}:tok:", familyStart, StringComparison.Ordinal);
        return familyEnd <= familyStart ? null : tokenKey[familyStart..familyEnd];
    }

    private static string EscapeRedisPattern(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is '\\' or '*' or '?' or '[' or ']')
                builder.Append('\\');
            builder.Append(character);
        }

        return builder.ToString();
    }

    private static bool IsTransientRedisFailure(Exception exception)
        => exception is RedisTimeoutException or RedisConnectionException or SocketException or IOException;

    private static void CheckHash(string tokenHash)
    {
        if (string.IsNullOrEmpty(tokenHash) || tokenHash.Length > 64)
            throw new ArgumentException("TokenHash must be non-empty and <=64 characters.", nameof(tokenHash));
    }

    private static void CheckId(string id, string paramName)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || id.Contains(':', StringComparison.Ordinal) || id.Contains('}', StringComparison.Ordinal))
            throw new ArgumentException("Id must be non-empty, <=64 characters, and contain no ':' or '}'.", paramName);
    }

    private static long ToMs(DateTimeOffset value) => value.ToUnixTimeMilliseconds();

    private static DateTimeOffset FromMs(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : DateTimeOffset.MinValue;
}
