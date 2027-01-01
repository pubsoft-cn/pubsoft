using Microsoft.Extensions.Logging;
using PubSoft.Auditing;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registration for entrypoint-neutral auditing services.</summary>
public static class AuditingServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="AuditOperationExecutor"/> as scoped. The current scope must already
    /// contain <see cref="IAuditScope"/> and <see cref="IAuditSnapshotSink"/> registrations; resolution
    /// fails loudly when the audit pipeline is incomplete. Executor use is an explicit operation opt-in,
    /// so operation metadata counts as audit evidence by default; use <c>AlwaysEmitOperationAudit = false</c>
    /// only when evidence-free successful operations are deliberately suppressed.
    /// </summary>
    public static IServiceCollection AddPubSoftAuditOperationExecutor(
        this IServiceCollection services,
        Action<AuditOperationExecutorOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new AuditOperationExecutorOptions();
        configure?.Invoke(options);
        var validatedOptions = options.CloneAndValidate();
        services.AddScoped(provider => new AuditOperationExecutor(
            provider.GetRequiredService<IAuditScope>(),
            provider.GetRequiredService<IAuditSnapshotSink>(),
            validatedOptions,
            provider.GetService<TimeProvider>(),
            provider.GetService<ILoggerFactory>()?.CreateLogger<AuditOperationExecutor>()));
        return services;
    }
}
