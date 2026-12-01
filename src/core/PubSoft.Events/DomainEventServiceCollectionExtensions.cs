using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace PubSoft.Events;

/// <summary>Event infrastructure registration.</summary>
public static class DomainEventServiceCollectionExtensions
{
    /// <summary>Registers the dispatcher, options, and the background drain service.</summary>
    public static IServiceCollection AddPubSoftEvents(
        this IServiceCollection services,
        Action<DomainEventOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new DomainEventOptions();
        configure?.Invoke(options);
        options.ValidateAndGetCapacity();

        services.TryAddSingleton(new DomainEventOptions
        {
            Capacity = options.Capacity,
            RegisteredHandlersOnly = options.RegisteredHandlersOnly
        });
        services.TryAddSingleton(provider => new DomainEventDispatcher(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetServices<DomainEventHandlerRegistration>(),
            provider.GetService<DomainEventOptions>(),
            provider.GetService<Microsoft.Extensions.Logging.ILogger<DomainEventDispatcher>>()));
        services.TryAddSingleton<IDomainEventDispatcher>(provider =>
            provider.GetRequiredService<DomainEventDispatcher>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, DomainEventBackgroundService>());
        return services;
    }
}
/// <summary>Domain event handler registration helpers.</summary>
public static class DomainEventHandlerServiceCollectionExtensions
{
    /// <summary>
    /// Registers a scoped domain event handler for <typeparamref name="TEvent"/> and records a
    /// compile-time-typed invoker so that <see cref="DomainEventOptions.RegisteredHandlersOnly"/> mode
    /// dispatches it without runtime reflection (Native AOT / trimming safe, including value-type events).
    /// </summary>
    public static IServiceCollection AddPubSoftDomainEventHandler<TEvent, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(this IServiceCollection services)
        where TEvent : IDomainEvent
        where THandler : class, IDomainEventHandler<TEvent>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<THandler>();
        services.AddScoped<IDomainEventHandler<TEvent>, THandler>();
        services.AddSingleton(new DomainEventHandlerRegistration(
            typeof(TEvent),
            (provider, @event, cancellationToken) =>
                ((THandler)provider.GetRequiredService(typeof(THandler))).HandleAsync((TEvent)@event, cancellationToken)));
        return services;
    }
}
