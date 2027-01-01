using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Registration extensions for the EF Core outbox persistence provider.</summary>
public static class OutboxEntityFrameworkCoreServiceCollectionExtensions
{
    /// <summary>Registers the EF Core outbox store, publisher, and inbox processor over <typeparamref name="TDbContext"/>. Requires a registered <see cref="PubSoft.Core.IIdGenerator"/>; a host-registered concrete <see cref="PubSoft.Core.SnowflakeIdGenerator"/> is aliased to it automatically (never created, never guessed - use <c>AddPubSoftIdGenerator</c> when the host has no generator yet).</summary>
    public static IServiceCollection AddPubSoftOutbox<TDbContext>(
        this IServiceCollection services,
        Action<OutboxOptions>? configure = null)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        // Alias-only bridge: same semantics as the audit persistence registration - a concrete
        // SnowflakeIdGenerator registered for business ids is reused, never created, never guessed.
        services.TryAddSingleton<PubSoft.Core.IIdGenerator>(provider =>
            provider.GetService<PubSoft.Core.SnowflakeIdGenerator>()
            ?? throw new InvalidOperationException(
                "PubSoft.Core.IIdGenerator is required for snowflake outbox ids but nothing is registered. " +
                "Register one with services.AddPubSoftIdGenerator(workerId) or its configuration-bound overload; " +
                "a host-registered concrete SnowflakeIdGenerator is aliased automatically."));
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
        services.TryAddScoped<EfCoreInboxConsumerStatusQuery<TDbContext>>();
        services.TryAddScoped<IOutboxDeadLetterOperations, EfCoreOutboxDeadLetterOperations<TDbContext>>();
        services.TryAddScoped<OutboxProcessor>();
        services.TryAddSingleton<OutboxWorkerStatusTracker>();
        return services;
    }
}
