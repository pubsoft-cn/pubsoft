using PubSoft.Notifications;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Notification registration.</summary>
public static class NotificationServiceCollectionExtensions
{
    /// <summary>Registers the dispatcher.</summary>
    public static IServiceCollection AddPubSoftNotifications(
        this IServiceCollection services,
        Action<NotificationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (configure is not null)
            services.Configure(configure);
        services.AddSingleton<NotificationDispatcher>();
        return services;
    }
}
