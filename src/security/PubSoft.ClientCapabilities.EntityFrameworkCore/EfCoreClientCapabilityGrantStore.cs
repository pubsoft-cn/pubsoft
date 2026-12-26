using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.Caching;

namespace PubSoft.ClientCapabilities.EntityFrameworkCore;

/// <summary>
/// EF-backed <see cref="IClientCapabilityGrantStore"/>. Writes validate through
/// <see cref="ClientCapabilityGrant.Validate"/> and invalidate the evaluator cache entry for the
/// affected client in the same operation, so a security-tightening mutation is never delayed by
/// the cache TTL once the write commits. The host DbContext must map the table via
/// <see cref="ClientCapabilityStateModelBuilderExtensions.ConfigurePubSoftClientCapabilityState"/>.
/// </summary>
public sealed class EfCoreClientCapabilityGrantStore<TDbContext> : IClientCapabilityGrantStore
    where TDbContext : DbContext
{
    private static readonly JsonSerializerOptions SerializerOptions = new();

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PubSoft.Core.IIdGenerator _idGenerator;
    private readonly ICache? _cache;
    private readonly ClientCapabilityOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EfCoreClientCapabilityGrantStore<TDbContext>>? _logger;

    /// <summary>Creates the store.</summary>
    /// <param name="scopeFactory">Scope factory for per-operation DbContext scopes.</param>
    /// <param name="idGenerator">Snowflake id source for new rows.</param>
    /// <param name="cache">Evaluator cache for write-path invalidation; optional - a host that does not cache needs no invalidation.</param>
    /// <param name="options">Cache key prefix shared with the evaluator.</param>
    /// <param name="timeProvider">Clock; UTC real time when null.</param>
    /// <param name="logger">Optional logger.</param>
    public EfCoreClientCapabilityGrantStore(
        IServiceScopeFactory scopeFactory,
        PubSoft.Core.IIdGenerator idGenerator,
        ICache? cache = null,
        IOptions<ClientCapabilityOptions>? options = null,
        TimeProvider? timeProvider = null,
        ILogger<EfCoreClientCapabilityGrantStore<TDbContext>>? logger = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _idGenerator = idGenerator ?? throw new ArgumentNullException(nameof(idGenerator));
        _cache = cache;
        _options = options?.Value ?? new ClientCapabilityOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ClientCapabilityGrant?> GetAsync(string clientCode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientCode);
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var record = await context.Set<ClientCapabilityGrantRecord>()
            .AsNoTracking()
            .Where(row => row.ClientCode == clientCode) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return record is null ? null : ToGrant(record);
    }

    /// <inheritdoc />
    public async Task UpsertAsync(ClientCapabilityGrant grant, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        grant.Validate();

        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var now = _timeProvider.GetUtcNow();
        var existing = await context.Set<ClientCapabilityGrantRecord>()
            .Where(row => row.ClientCode == grant.ClientCode) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            context.Set<ClientCapabilityGrantRecord>().Add(new ClientCapabilityGrantRecord
            {
                Id = _idGenerator.NextId(),
                ClientCode = grant.ClientCode,
                IsEnabled = grant.IsEnabled,
                ActionsJson = SerializeList(grant.Actions),
                DimensionsJson = SerializeDimensions(grant.Dimensions),
                Remark = grant.Remark,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }
        else
        {
            existing.IsEnabled = grant.IsEnabled;
            existing.ActionsJson = SerializeList(grant.Actions);
            existing.DimensionsJson = SerializeDimensions(grant.Dimensions);
            existing.Remark = grant.Remark;
            existing.UpdatedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(grant.ClientCode, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string clientCode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientCode);
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TDbContext>();
        await context.Set<ClientCapabilityGrantRecord>()
            .Where(row => row.ClientCode == clientCode) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await InvalidateAsync(clientCode, cancellationToken).ConfigureAwait(false);
    }

    internal static ClientCapabilityGrant ToGrant(ClientCapabilityGrantRecord record) => new()
    {
        ClientCode = record.ClientCode,
        IsEnabled = record.IsEnabled,
        // Lenient parsing is deliberate: malformed rows (hand-edited outside the first-class
        // path) degrade to empty lists, which fail closed at evaluation. Strictness lives at the
        // write boundary; the read side never throws a gate open or crashes enforcement.
        Actions = ParseList(record.ActionsJson),
        Dimensions = ParseDimensions(record.DimensionsJson),
        Remark = record.Remark,
    };

    private async Task InvalidateAsync(string clientCode, CancellationToken cancellationToken)
    {
        if (_cache is null)
            return;
        try
        {
            await _cache.RemoveAsync(ClientCapabilityCacheKeys.For(_options.CacheKeyPrefix, clientCode), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Invalidation failure is not fatal: the entry expires on its own within the cache
            // lifetime. The TTL exists exactly for this window - log and let it lapse.
            _logger?.LogWarning(exception, "Capability cache invalidation failed for client '{ClientCode}'; the stale entry lapses within the cache lifetime.", clientCode);
        }
    }

    private static IReadOnlyList<string> ParseList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, SerializerOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>>? ParseDimensions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json, SerializerOptions)
                ?.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)(pair.Value ?? []), StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string SerializeList(IReadOnlyList<string> values) => JsonSerializer.Serialize(values, SerializerOptions);

    private static string? SerializeDimensions(IReadOnlyDictionary<string, IReadOnlyList<string>>? dimensions)
        => dimensions is null ? null : JsonSerializer.Serialize(dimensions, SerializerOptions);
}
