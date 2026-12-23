using PubSoft.Edge;

namespace Microsoft.Extensions.DependencyInjection;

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
