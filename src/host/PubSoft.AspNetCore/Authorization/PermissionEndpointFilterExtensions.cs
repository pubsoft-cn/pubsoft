using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PubSoft.AspNetCore.Authorization;
using PubSoft.Authentication;
using PubSoft.Authorization;
using PubSoft.Domain;
using PubSoft.Registration;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Minimal-API registration helpers for permission authorization.</summary>
public static class PermissionEndpointFilterExtensions
{
    /// <summary>Attaches permission authorization to the endpoint.</summary>
    [RequiresServices(typeof(IAuthenticatedSubjectAccessor), typeof(ITenantContext), typeof(PermissionAuthorizationService))]
    public static RouteHandlerBuilder AddPubSoftPermissionAuthorization(this RouteHandlerBuilder endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return endpoint.AddEndpointFilter<PermissionEndpointFilter>();
    }

    /// <summary>Attaches permission authorization to the route group.</summary>
    [RequiresServices(typeof(IAuthenticatedSubjectAccessor), typeof(ITenantContext), typeof(PermissionAuthorizationService))]
    public static RouteGroupBuilder AddPubSoftPermissionAuthorization(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return group.AddEndpointFilter<PermissionEndpointFilter>();
    }
}
