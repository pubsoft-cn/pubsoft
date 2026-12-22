using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.AspNetCore.Authentication;
using PubSoft.Authentication;
using PubSoft.Registration;

namespace PubSoft.AspNetCore;

/// <summary>Registration for principal/subject snapshot accessors.</summary>
public static class PrincipalSnapshotServiceCollectionExtensions
{
    /// <summary>Registers the HTTP-context principal snapshot accessor.</summary>
    public static IServiceCollection AddPrincipalSnapshotAccessor(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpContextAccessor();
        services.TryAddScoped<IPrincipalSnapshotAccessor, HttpContextPrincipalSnapshotAccessor>();
        return services;
    }

    /// <summary>Registers the authenticated-subject accessor bound to the claim dialect.</summary>
    [RegistersServices(typeof(IAuthenticatedSubjectAccessor))]
    public static IServiceCollection AddAuthenticatedSubjectAccessor(
        this IServiceCollection services,
        string subjectClaimType,
        string trustedIssuer,
        string? tenantClaimType = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var resolver = new AuthenticatedSubjectResolver(subjectClaimType, trustedIssuer, tenantClaimType);
        services.AddPrincipalSnapshotAccessor();
        services.TryAddSingleton(resolver);
        services.TryAddScoped<IAuthenticatedSubjectAccessor, HttpContextAuthenticatedSubjectAccessor>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="ICurrentSubjectAccessor"/> resolved through a
    /// <see cref="SubjectClaimDialect"/> -- the configurable-claim-names path for hosts whose
    /// token dialect names more than subject id and tenant.
    /// </summary>
    [RegistersServices(typeof(ICurrentSubjectAccessor))]
    public static IServiceCollection AddCurrentSubjectAccessor(
        this IServiceCollection services,
        SubjectClaimDialect dialect,
        string trustedIssuer)
    {
        ArgumentNullException.ThrowIfNull(services);
        var resolver = new CurrentSubjectResolver(dialect, trustedIssuer);
        services.AddPrincipalSnapshotAccessor();
        services.TryAddSingleton(resolver);
        services.TryAddScoped<ICurrentSubjectAccessor, HttpContextCurrentSubjectAccessor>();
        return services;
    }
}