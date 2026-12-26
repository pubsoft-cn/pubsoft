using Microsoft.Extensions.Options;

namespace PubSoft.ClientCapabilities.AspNetCore;

/// <summary>Startup validation for <see cref="ClientCapabilityEnforcementOptions"/>.</summary>
public sealed class ClientCapabilityEnforcementOptionsValidation : IValidateOptions<ClientCapabilityEnforcementOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, ClientCapabilityEnforcementOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Validate() is { } failure
            ? ValidateOptionsResult.Fail(failure)
            : ValidateOptionsResult.Success;
    }
}
