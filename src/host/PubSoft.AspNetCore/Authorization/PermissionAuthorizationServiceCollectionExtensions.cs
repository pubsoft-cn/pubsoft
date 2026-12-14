using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PubSoft.Authentication;
using PubSoft.Authorization;
using PubSoft.Domain;
using PubSoft.Registration;

namespace PubSoft.AspNetCore.Authorization;

/// <summary>Services-side registration for the permission authorization chain.</summary>
public static class PermissionAuthorizationServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PermissionAuthorizationService"/> and enrolls a startup validator
    /// that fails loud when the permission chain's lazy dependencies are missing. The endpoint
    /// and MVC filters resolve <see cref="IAuthenticatedSubjectAccessor"/>,
    /// <see cref="ITenantContext"/> and the authorization service per request, outside
    /// <c>ValidateOnBuild</c> reach - without the validator a missing registration surfaces
    /// only as a first-request 500. In particular note that
    /// <see cref="PubSoft.AspNetCore.Authentication.PrincipalSnapshotServiceCollectionExtensions.AddAuthenticatedSubjectAccessor"/>
    /// and <c>AddCurrentSubjectAccessor</c> register different interfaces; the permission
    /// filters depend on the former.
    /// </summary>
    [RegistersServices(typeof(PermissionAuthorizationService))]
    public static IServiceCollection AddPubSoftPermissionAuthorization(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<PermissionAuthorizationService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PermissionChainStartupValidator>());
        return services;
    }
}

/// <summary>
/// Resolves the permission chain's lazy dependencies once at startup so a missing
/// registration aborts the host with precise remediation instead of a first-request 500.
/// </summary>
internal sealed class PermissionChainStartupValidator(IServiceScopeFactory scopeFactory) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;

        if (provider.GetService<IAuthenticatedSubjectAccessor>() is null)
            throw new InvalidOperationException(
                "Permission authorization requires IAuthenticatedSubjectAccessor, but it is not registered. " +
                "Register it with services.AddAuthenticatedSubjectAccessor(subjectClaimType, trustedIssuer) - " +
                "note AddCurrentSubjectAccessor registers the different ICurrentSubjectAccessor and does not " +
                "satisfy the permission filters; the two are complements, not substitutes.");
        if (provider.GetService<ITenantContext>() is null)
            throw new InvalidOperationException(
                "Permission authorization requires ITenantContext, but it is not registered. " +
                "Register it with services.AddPubSoftTenantContext() or an ambient/singleton implementation.");
        try
        {
            provider.GetRequiredService<PermissionAuthorizationService>();
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                "PermissionAuthorizationService cannot be constructed - verify the PermissionDefinitionRegistry " +
                "and IPermissionGrantProvider registrations it depends on. Inner failure: " + ex.Message, ex);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
