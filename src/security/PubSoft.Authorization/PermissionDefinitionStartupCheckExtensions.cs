using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace PubSoft.Authorization;

/// <summary>Startup validation registration for permission definitions.</summary>
public static class PermissionDefinitionStartupCheckExtensions
{
    /// <summary>
    /// Resolves <see cref="PermissionDefinitionRegistry"/> once inside a startup scope so invalid
    /// or duplicate permission definitions abort the host instead of surfacing on first use.
    /// </summary>
    public static IServiceCollection AddPubSoftPermissionDefinitionStartupCheck(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PermissionDefinitionRegistryStartupValidator>());
        return services;
    }
}

internal sealed class PermissionDefinitionRegistryStartupValidator(IServiceScopeFactory scopeFactory) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        PermissionDefinitionRegistry? registry;
        try
        {
            registry = scope.ServiceProvider.GetService<PermissionDefinitionRegistry>();
            if (registry is not null)
                _ = registry.AllDefinitions.Count;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Permission definition registry startup validation failed - check provider registrations and duplicate definitions. " +
                "Inner failure: " + ex.Message,
                ex);
        }

        if (registry is null)
        {
            throw new InvalidOperationException(
                "Permission definition startup validation requires a registered PermissionDefinitionRegistry. " +
                "Register the registry as a service, or remove AddPubSoftPermissionDefinitionStartupCheck.");
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
