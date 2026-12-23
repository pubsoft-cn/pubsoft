using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Registration extensions for the EF Core outbox persistence provider.</summary>
public static class OutboxEntityFrameworkCoreServiceCollectionExtensions
{
    /// <summary>Registers the EF Core outbox store, publisher, and inbox processor over <typeparamref name="TDbContext"/>. Requires a registered <see cref="PubSoft.Core.IIdGenerator"/>.</summary>
    public static IServiceCollection AddPubSoftOutbox<TDbContext>(
        this IServiceCollection services,
        Action<OutboxOptions>? configure = null)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new OutboxOptions();
        configure?.Invoke(options);
        var validatedOptions = options.CloneAndValidate();
        services.TryAddSingleton(validatedOptions);
        services.TryAddScoped<IOutboxPublisher>(provider => new EfCoreOutboxPublisher<TDbContext>(
            provider.GetRequiredService<TDbContext>(),
            provider.GetRequiredService<PubSoft.Core.IIdGenerator>(),
            provider.GetRequiredService<OutboxOptions>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<IOutboxEventSerializer>()));
        services.TryAddScoped<IOutboxStore, EfCoreOutboxStore<TDbContext>>();
        services.TryAddScoped<IInboxMessageProcessor, EfCoreInboxMessageProcessor<TDbContext>>();
        services.TryAddScoped<OutboxProcessor>();
        services.TryAddSingleton<OutboxWorkerStatusTracker>();
        return services;
    }
}
