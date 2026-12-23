using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PubSoft.EntityFrameworkCore;

namespace PubSoft.Auditing.EntityFrameworkCore;

/// <summary>
/// Fail-loud startup validation for the EF audit persistence graph. Both checks catch
/// misconfigurations that otherwise degrade auditing silently:
/// the audit entities never enter the model unless the host calls
/// <c>ConfigurePubSoftAuditPersistence</c> in <c>OnModelCreating</c> (service registration
/// alone does not map them), and a <see cref="PubSoftDbContext"/> derivative whose constructor
/// does not declare <see cref="ISaveChangesHook"/> can never receive the registered
/// change-capture hook - entity-level auditing then stays at zero rows with no error.
/// </summary>
internal sealed class AuditPersistenceStartupValidator<TDbContext>(
    IServiceScopeFactory scopeFactory) : IHostedService
    where TDbContext : DbContext
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;

        if (provider.GetService<TDbContext>() is not { } context)
            return Task.CompletedTask; // unregistered context surfaces its own failure at first use

        // context is scoped - the scope disposes it; only the model is inspected here.
        if (context.Model.FindEntityType(typeof(AuditLogRecord)) is null
            || context.Model.FindEntityType(typeof(AuditEntityChangeRecord)) is null)
            throw new InvalidOperationException(
                $"EF audit persistence is registered for {typeof(TDbContext).Name}, but the audit entities are not " +
                "mapped in its model - audit writes will fail at runtime. Call " +
                "modelBuilder.ConfigurePubSoftAuditPersistence() in OnModelCreating after " +
                "base.OnModelCreating(modelBuilder).");

        if (typeof(PubSoftDbContext).IsAssignableFrom(typeof(TDbContext))
            && provider.GetService<ISaveChangesHook>() is not null
            && !DeclaresSaveChangesHook(typeof(TDbContext)))
            throw new InvalidOperationException(
                $"An ISaveChangesHook is registered, but {typeof(TDbContext).Name} has no constructor declaring it, " +
                "so the hook can never be injected - entity-level audit capture stays at zero rows while " +
                "request-level auditing keeps working, a half-dead audit that surfaces nothing. Add the " +
                "parameter and pass it through: " +
                $"public {typeof(TDbContext).Name}(DbContextOptions<{typeof(TDbContext).Name}> options, " +
                "ITenantContext tenantContext, IMemberScopeContext? memberScope = null, " +
                "ISaveChangesHook? saveChangesHook = null) : base(options, tenantContext, memberScope, " +
                "saveChangesHook: saveChangesHook).");

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static bool DeclaresSaveChangesHook(Type contextType)
        => contextType
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(constructor => constructor.GetParameters())
            .Any(parameter => parameter.ParameterType == typeof(ISaveChangesHook));
}
