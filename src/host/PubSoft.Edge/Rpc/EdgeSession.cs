using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.Edge;

/// <summary>
/// Edge session -- user data associated with a sessionKey.
/// </summary>
public sealed record EdgeSession
{
    /// <summary>sessionKey (format: clientId:appId:guid).</summary>
    public string SessionKey { get; init; } = string.Empty;

    /// <summary>Backend token bound to the session (never exposed to the caller).</summary>
    public string Token { get; init; } = string.Empty;

    /// <summary>User id.</summary>
    public string? UserId { get; init; }

    /// <summary>Member id (C-end business use).</summary>
    public string? MemberId { get; init; }

    /// <summary>OpenId (provider user id).</summary>
    public string? OpenId { get; init; }

    /// <summary>Roles.</summary>
    public string[] Roles { get; init; } = [];

    /// <summary>Tenant id.</summary>
    public string? TenantId { get; init; }

    /// <summary>Expiry (Unix epoch ms).</summary>
    public long ExpiresAt { get; init; }

    /// <summary>Whether the session is expired.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsExpired => TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds() > ExpiresAt; // pubsoft:exempt PUBSOFT040 "DTO self-check convenience — store expiry is enforced server-side"
}

/// <summary>
/// sessionKey store -- in-memory default; replaceable by a distributed implementation.
/// </summary>
public interface IEdgeSessionStore
{
    /// <summary>Saves a session.</summary>
    Task SaveAsync(EdgeSession session, CancellationToken ct = default);

    /// <summary>Gets a session by sessionKey.</summary>
    Task<EdgeSession?> GetAsync(string sessionKey, CancellationToken ct = default);

    /// <summary>Deletes a session (active revocation).</summary>
    Task RemoveAsync(string sessionKey, CancellationToken ct = default);

    /// <summary>Renews a session (sliding expiry).</summary>
    Task RenewAsync(string sessionKey, TimeSpan extendBy, CancellationToken ct = default);
}

/// <summary>
/// In-memory sessionKey store -- default, for single-instance deployments.
/// Multi-instance deployments should plug in a distributed store.
/// </summary>
public sealed class InMemoryEdgeSessionStore : IEdgeSessionStore, IDisposable
{
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, EdgeSession> _sessions = new();
    private readonly Timer _cleanupTimer;

    /// <summary>Creates the store using the system clock.</summary>
    public InMemoryEdgeSessionStore() : this(TimeProvider.System)
    {
    }

    /// <summary>Creates the store using an explicit clock.</summary>
    public InMemoryEdgeSessionStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _cleanupTimer = new Timer(CleanupExpired, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    /// <inheritdoc />
    public Task SaveAsync(EdgeSession session, CancellationToken ct = default)
    {
        _sessions[session.SessionKey] = session;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<EdgeSession?> GetAsync(string sessionKey, CancellationToken ct = default)
    {
        if (_sessions.TryGetValue(sessionKey, out var session) && IsExpired(session))
        {
            _sessions.TryRemove(new KeyValuePair<string, EdgeSession>(sessionKey, session));
            session = null;
        }
        return Task.FromResult(session);
    }

    /// <inheritdoc />
    public Task RemoveAsync(string sessionKey, CancellationToken ct = default)
    {
        _sessions.TryRemove(sessionKey, out _);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenewAsync(string sessionKey, TimeSpan extendBy, CancellationToken ct = default)
    {
        while (_sessions.TryGetValue(sessionKey, out var session))
        {
            if (IsExpired(session))
                break;
            var renewed = session with
            {
                ExpiresAt = _timeProvider.GetUtcNow().Add(extendBy).ToUnixTimeMilliseconds()
            };
            if (_sessions.TryUpdate(sessionKey, renewed, session))
                break;
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _cleanupTimer.Dispose();


    private bool IsExpired(EdgeSession session)
        => _timeProvider.GetUtcNow().ToUnixTimeMilliseconds() > session.ExpiresAt;

    [PubSoft.Core.BoundedCost("timer purge - bounded periodic scan")]
    private void CleanupExpired(object? state)
    {
        var now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        foreach (var kv in _sessions.Where(kv => kv.Value.ExpiresAt < now).ToList())
            _sessions.TryRemove(new KeyValuePair<string, EdgeSession>(kv.Key, kv.Value));
    }
}

/// <summary>
/// Edge session manager -- sessionKey issue, validate, revoke.
///
/// sessionKey format: {clientId}:{appId}:{guid}
/// - Far shorter than a backend token (~50 chars vs several hundred)
/// - Server-side revocable
/// - Backend token never reaches the caller
/// </summary>
public sealed class EdgeSessionManager
{
    private readonly TimeProvider _timeProvider;
    private readonly IEdgeSessionStore _store;
    private readonly TimeSpan _defaultExpiry;

    /// <summary>Creates the manager over a session store.</summary>
    public EdgeSessionManager(IEdgeSessionStore store, TimeSpan? defaultExpiry = null)
        : this(store, TimeProvider.System, defaultExpiry)
    {
    }

    /// <summary>Creates the manager over a session store with an explicit clock.</summary>
    public EdgeSessionManager(IEdgeSessionStore store, TimeProvider timeProvider, TimeSpan? defaultExpiry = null)
    {
        _store = store;
        _timeProvider = timeProvider;
        _defaultExpiry = defaultExpiry ?? TimeSpan.FromHours(2);
    }

    /// <summary>
    /// Whether successful validation may slide the expiry forward. Disable it at construction for
    /// fixed-window sessions whose lifetime must remain bounded by the backend token lifetime.
    /// </summary>
    public bool SlidingRenewalEnabled { get; init; } = true;

    /// <summary>Creates a session after login; returns the sessionKey for the caller.</summary>
    public async Task<string> CreateAsync(
        string clientId,
        string appId,
        string token,
        string? userId = null,
        string? memberId = null,
        string? openId = null,
        string[]? roles = null,
        string? tenantId = null,
        TimeSpan? expiry = null,
        CancellationToken ct = default)
    {
        var sessionKey = GenerateSessionKey(clientId, appId);
        var expiresAt = _timeProvider.GetUtcNow().Add(expiry ?? _defaultExpiry).ToUnixTimeMilliseconds();

        var session = new EdgeSession
        {
            SessionKey = sessionKey,
            Token = token,
            UserId = userId,
            MemberId = memberId,
            OpenId = openId,
            Roles = roles ?? [],
            TenantId = tenantId,
            ExpiresAt = expiresAt,
        };

        await _store.SaveAsync(session, ct).ConfigureAwait(false);
        return sessionKey;
    }

    /// <summary>Validates a sessionKey; renews it only when both the caller and manager allow sliding renewal.</summary>
    public async Task<EdgeSession?> ValidateAsync(string sessionKey, bool autoRenew = true, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(sessionKey))
            return null;

        var session = await _store.GetAsync(sessionKey, ct).ConfigureAwait(false);
        if (session is null || IsExpired(session))
            return null;

        if (autoRenew && SlidingRenewalEnabled)
            await _store.RenewAsync(sessionKey, _defaultExpiry, ct).ConfigureAwait(false);

        return session;
    }

    /// <summary>Actively revokes a session (logout).</summary>
    public async Task RevokeAsync(string sessionKey, CancellationToken ct = default)
    {
        await _store.RemoveAsync(sessionKey, ct).ConfigureAwait(false);
    }

    /// <summary>Generates a sessionKey: {clientId}:{appId}:{guid}.</summary>
    public static string GenerateSessionKey(string clientId, string appId)
    {
        return $"{clientId}:{appId}:{Guid.NewGuid():N}";
    }

    private bool IsExpired(EdgeSession session)
        => _timeProvider.GetUtcNow().ToUnixTimeMilliseconds() > session.ExpiresAt;
}

/// <summary>
/// DI extensions for Edge sessions.
/// </summary>
public static class EdgeSessionExtensions
{
    /// <summary>Registers the in-memory session store (single-instance deployments).</summary>
    public static IServiceCollection AddEdgeInMemorySession(this IServiceCollection services, TimeSpan? defaultExpiry = null)
        => RegisterInMemorySession(services, defaultExpiry, slidingRenewalEnabled: true);

    /// <summary>
    /// Registers the in-memory session store as a fixed window: validation never extends the absolute expiry.
    /// The backend token lifetime must cover the whole <paramref name="fixedWindow"/>.
    /// </summary>
    public static IServiceCollection AddEdgeInMemoryFixedWindowSession(this IServiceCollection services, TimeSpan fixedWindow)
    {
        if (fixedWindow <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(fixedWindow), fixedWindow, "Fixed session window must be positive.");
        return RegisterInMemorySession(services, fixedWindow, slidingRenewalEnabled: false);
    }

    /// <summary>Registers a custom session store (e.g. a distributed cache-backed implementation).</summary>
    public static IServiceCollection AddEdgeSession<TStore>(this IServiceCollection services, TimeSpan? defaultExpiry = null)
        where TStore : class, IEdgeSessionStore
        => RegisterSession<TStore>(services, defaultExpiry, slidingRenewalEnabled: true);

    /// <summary>
    /// Registers a custom session store as a fixed window: validation never extends the absolute expiry.
    /// The backend token lifetime must cover the whole <paramref name="fixedWindow"/>.
    /// </summary>
    public static IServiceCollection AddEdgeFixedWindowSession<TStore>(this IServiceCollection services, TimeSpan fixedWindow)
        where TStore : class, IEdgeSessionStore
    {
        if (fixedWindow <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(fixedWindow), fixedWindow, "Fixed session window must be positive.");
        return RegisterSession<TStore>(services, fixedWindow, slidingRenewalEnabled: false);
    }

    private static IServiceCollection RegisterInMemorySession(IServiceCollection services, TimeSpan? defaultExpiry, bool slidingRenewalEnabled)
    {
        services.AddSingleton<InMemoryEdgeSessionStore>();
        services.AddSingleton<IEdgeSessionStore>(sp => sp.GetRequiredService<InMemoryEdgeSessionStore>());
        services.AddSingleton(sp => new EdgeSessionManager(
            sp.GetRequiredService<IEdgeSessionStore>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            defaultExpiry)
        {
            SlidingRenewalEnabled = slidingRenewalEnabled
        });
        return services;
    }

    private static IServiceCollection RegisterSession<TStore>(IServiceCollection services, TimeSpan? defaultExpiry, bool slidingRenewalEnabled)
        where TStore : class, IEdgeSessionStore
    {
        services.AddSingleton<IEdgeSessionStore, TStore>();
        services.AddSingleton(sp => new EdgeSessionManager(
            sp.GetRequiredService<IEdgeSessionStore>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            defaultExpiry)
        {
            SlidingRenewalEnabled = slidingRenewalEnabled
        });
        return services;
    }
}
