using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.DependencyInjection;

namespace PubSoft.AspNetCore;

/// <summary>Startup probe wiring for controller activation integrity.</summary>
public static class ControllerActivationServiceCollectionExtensions
{
    /// <summary>
    /// Registers a startup check that activates every discovered controller inside the
    /// validation scope. Controllers live outside the service registry, so
    /// <c>ValidateOnBuild</c> never reaches them - a missing dependency registration
    /// otherwise surfaces only on the first request, or never when the controller is
    /// rarely hit. Requires <c>AddPubSoftStartupValidation</c> to execute; without it
    /// the check is inert. Constructors must stay side-effect-free: they run once at startup.
    /// </summary>
    public static IServiceCollection AddPubSoftControllerActivationCheck(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddPubSoftStartupCheck("controller-activation", provider =>
        {
            var manager = provider.GetService<ApplicationPartManager>();
            if (manager is null)
            {
                return;
            }
            var feature = new ControllerFeature();
            manager.PopulateFeature(feature);
            var failures = new List<string>();
            foreach (var controller in feature.Controllers)
            {
                if (controller.IsAbstract)
                {
                    continue;
                }
                try
                {
                    var instance = ActivatorUtilities.CreateInstance(provider, controller.AsType());
                    (instance as IDisposable)?.Dispose();
                }
                catch (Exception ex)
                {
                    failures.Add($"{controller.FullName}: {ex.GetType().Name} - {ex.Message.Split('\n')[0]}");
                }
            }
            if (failures.Count > 0)
            {
                throw new InvalidOperationException(
                    "Controller activation probe failed - dependencies missing from the service registry: " +
                    string.Join(" | ", failures));
            }
        });
        return services;
    }
}
