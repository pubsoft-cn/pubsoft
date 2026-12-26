using PubSoft.ClientCapabilities;
using PubSoft.ClientCapabilities.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registration for the ASP.NET Core capability enforcement surfaces.</summary>
public static class ClientCapabilityAspNetCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers enforcement options (caller identity resolution and posture). The enforcement
    /// surfaces resolve <see cref="IClientCapabilityEvaluator"/> per request - register
    /// <c>AddPubSoftClientCapabilities</c> plus a grant store; the startup check fails fast when
    /// enforcement is configured but the evaluation machinery is missing. MachineOnly posture
    /// without its marker configuration fails validation at startup.
    /// </summary>
    public static IServiceCollection AddPubSoftClientCapabilityEnforcement(
        this IServiceCollection services,
        Action<ClientCapabilityEnforcementOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var builder = services.AddOptions<ClientCapabilityEnforcementOptions>();
        if (configure is not null)
            builder.Configure(configure);
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<ClientCapabilityEnforcementOptions>, ClientCapabilityEnforcementOptionsValidation>();
        builder.ValidateOnStart();
        services.AddPubSoftStartupCheck(
            "PubSoft.ClientCapabilities.AspNetCore",
            provider =>
            {
                _ = provider.GetRequiredService<IClientCapabilityEvaluator>();
            });
        return services;
    }
}
