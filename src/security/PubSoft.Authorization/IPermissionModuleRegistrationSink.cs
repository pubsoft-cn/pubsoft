namespace PubSoft.Authorization;

/// <summary>Receives discovered modules for persistence (implemented by the host).</summary>
public interface IPermissionModuleRegistrationSink
{
    /// <summary>Persists the discovered module set.</summary>
    Task RegisterAsync(IReadOnlyList<DiscoveredPermissionModule> modules, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists one client-scoped discovered module batch. The default implementation adapts an
    /// empty-client batch to the legacy module-list overload so existing sink implementations remain
    /// binary compatible. Client-scoped batches fail closed unless the sink overrides this overload;
    /// otherwise a legacy sink could silently persist them into the wrong client namespace.
    /// </summary>
    Task RegisterAsync(PermissionModuleRegistrationContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ClientCode.Length != 0 || context.Modules.Any(module => module.ClientCode.Length != 0))
        {
            throw new InvalidOperationException(
                "This permission module registration sink does not implement the client-aware registration overload.");
        }
        return RegisterAsync(context.Modules, cancellationToken);
    }
}
