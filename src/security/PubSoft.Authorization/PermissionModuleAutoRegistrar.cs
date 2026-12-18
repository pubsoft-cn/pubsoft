using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PubSoft.Authorization;


/// <summary>Hosted service that scans and registers permission modules at startup.</summary>
public sealed class PermissionModuleAutoRegistrar : IHostedService
{
    private readonly PermissionModuleDiscovery _discovery;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IEnumerable<IPermissionModuleRegistrationSink>? _legacySinks;
    private readonly PermissionModuleAutoRegistrationOptions _options;
    private readonly ILogger<PermissionModuleAutoRegistrar> _logger;

    /// <summary>Creates the scoped auto-registration service used by dependency injection.</summary>
    [ActivatorUtilitiesConstructor]
    public PermissionModuleAutoRegistrar(
        PermissionModuleDiscovery discovery,
        IServiceScopeFactory scopeFactory,
        IOptions<PermissionModuleAutoRegistrationOptions> options,
        ILogger<PermissionModuleAutoRegistrar> logger)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Compatibility constructor for manually created instances. Dependency-injected registration
    /// uses the scoped constructor; both constructors share the fail-closed options defaults.
    /// </summary>
    public PermissionModuleAutoRegistrar(
        PermissionModuleDiscovery discovery,
        IEnumerable<IPermissionModuleRegistrationSink> sinks,
        ILogger<PermissionModuleAutoRegistrar> logger)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _legacySinks = sinks ?? throw new ArgumentNullException(nameof(sinks));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = new PermissionModuleAutoRegistrationOptions();
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ValidateOptions();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var modules = _discovery.Scan();
            var batches = CreateBatches(modules);
            if (_scopeFactory is not null)
            {
                using var scope = _scopeFactory.CreateScope();
                var sinks = scope.ServiceProvider.GetServices<IPermissionModuleRegistrationSink>().ToArray();
                await RegisterAsync(sinks, batches, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await RegisterAsync(_legacySinks?.ToArray() ?? [], batches, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_options.FailureMode == PermissionModuleRegistrationFailureMode.Fail)
                throw;
            _logger.LogWarning(ex, "permission module auto-registration failed - startup continues");
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task RegisterAsync(
        IReadOnlyList<IPermissionModuleRegistrationSink> sinks,
        IReadOnlyList<PermissionModuleRegistrationContext> batches,
        CancellationToken cancellationToken)
    {
        if (sinks.Count == 0)
        {
            throw new InvalidOperationException(
                "permission module auto-registration requires at least one registered IPermissionModuleRegistrationSink; " +
                "register a sink or remove AddPermissionModuleAutoRegistration");
        }

        var selected = _options.SinkResolution == PermissionModuleRegistrationSinkResolution.First
            ? sinks.Take(1).ToArray()
            : sinks;
        var failures = new List<Exception>();
        foreach (var sink in selected)
            foreach (var batch in batches)
            {
                try
                {
                    await sink.RegisterAsync(batch, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failures.Add(ex);
                }
            }

        if (failures.Count == 1)
            ExceptionDispatchInfo.Throw(failures[0]);
        if (failures.Count > 1)
            throw new AggregateException("permission module auto-registration failed in multiple sinks", failures);

        _logger.LogInformation(
            "permission module auto-registration completed: {Count} modules in {BatchCount} client batch(es) across {SinkCount} sink(s)",
            batches.Sum(batch => batch.Modules.Count),
            batches.Count,
            selected.Count);
    }

    private void ValidateOptions()
    {
        if (!Enum.IsDefined(_options.FailureMode))
            throw new InvalidOperationException($"Unknown permission module registration failure mode '{_options.FailureMode}'.");
        if (!Enum.IsDefined(_options.SinkResolution))
            throw new InvalidOperationException($"Unknown permission module sink resolution '{_options.SinkResolution}'.");
    }

    private static IReadOnlyList<PermissionModuleRegistrationContext> CreateBatches(IReadOnlyList<DiscoveredPermissionModule> modules)
    {
        if (modules.Count == 0)
        {
            return
            [
                new PermissionModuleRegistrationContext
                {
                    Modules = Array.Empty<DiscoveredPermissionModule>(),
                    ClientCode = string.Empty,
                }
            ];
        }

        return modules
            .GroupBy(module => module.ClientCode, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new PermissionModuleRegistrationContext
            {
                ClientCode = group.Key,
                Modules = group.ToArray(),
            })
            .ToArray();
    }
}
