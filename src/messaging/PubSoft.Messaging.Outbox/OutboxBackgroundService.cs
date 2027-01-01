using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PubSoft.Messaging.Outbox;


/// <summary>Hosted polling loop driving <see cref="OutboxProcessor"/> on the configured interval.</summary>
public sealed class OutboxBackgroundService(
    IServiceScopeFactory scopeFactory,
    OutboxOptions options,
    ILogger<OutboxBackgroundService>? logger = null,
    IOutboxScopeProvider? outboxScopeProvider = null,
    OutboxWorkerStatusTracker? statusTracker = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogScopeTopology();
        while (!stoppingToken.IsCancellationRequested)
        {
            var delivered = 0;
            statusTracker?.RecordPollStarted();
            Exception? iterationFailure = null;
            try
            {
                if (outboxScopeProvider is null)
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
                    delivered = await processor.ProcessBatchAsync(stoppingToken).ConfigureAwait(false);
                }
                else
                {
                    await foreach (var tenantScope in outboxScopeProvider
                        .CreateScopesAsync(stoppingToken)
                        .WithCancellation(stoppingToken).ConfigureAwait(false)
                        )
                    {
                        await using var scope = tenantScope;
                        try
                        {
                            var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
                            delivered += await processor.ProcessBatchAsync(stoppingToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception exception)
                        {
                            iterationFailure ??= exception;
                            logger?.LogWarning(
                                "Outbox tenant scope iteration failed ({ExceptionType}).",
                                exception.GetType().Name);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                iterationFailure ??= exception;
                logger?.LogWarning("Outbox worker iteration failed ({ExceptionType}).", exception.GetType().Name);
            }

            if (iterationFailure is null)
                statusTracker?.RecordPollSucceeded();
            else
                statusTracker?.RecordPollFailure(iterationFailure.GetType().Name);

            if (delivered == 0)
            {
                try
                {
                    await Task.Delay(options.PollInterval, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private void LogScopeTopology()
    {
        if (logger is null)
            return;
        if (outboxScopeProvider is null)
        {
            logger.LogWarning(
                "Outbox worker scope topology: one ambient tenant partition per poll; tenant enumeration is disabled. Rows outside that partition are invisible to this worker - correct only for single-partition hosts or when another worker drains them.");
            return;
        }

        if (outboxScopeProvider is TenantOutboxScopeProvider tenantProvider)
        {
            logger.LogInformation(
                "Outbox worker scope topology: catalog tenant enumeration enabled; IncludeHostScope={IncludeHostScope}; MaxTenantsPerPoll={MaxTenantsPerPoll}.",
                tenantProvider.IncludeHostScope,
                tenantProvider.MaxTenantsPerPoll);
            if (!tenantProvider.IncludeHostScope)
            {
                logger.LogWarning(
                    "Outbox host partition is not included in tenant enumeration; host-scope rows require IncludeHostScope=true or another worker topology.");
            }
            return;
        }

        logger.LogInformation(
            "Outbox worker scope topology: custom provider {ProviderType}; partition coverage is host-owned.",
            outboxScopeProvider.GetType().Name);
    }
}
