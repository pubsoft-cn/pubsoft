using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.AspNetCore.Authorization;
using PubSoft.Authentication;
using PubSoft.Authorization;
using PubSoft.Domain;
using PubSoft.Registration;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>MVC registration helpers for permission authorization.</summary>
public static class PermissionMvcAuthorizationExtensions
{
    /// <summary>Registers the permission authorization filter globally.</summary>
    [RequiresServices(typeof(IAuthenticatedSubjectAccessor), typeof(ITenantContext), typeof(PermissionAuthorizationService))]
    public static IMvcBuilder AddPubSoftPermissionAuthorization(this IMvcBuilder mvcBuilder)
    {
        ArgumentNullException.ThrowIfNull(mvcBuilder);
        mvcBuilder.Services.TryAddScoped<PermissionMvcAuthorizationFilter>();
        return mvcBuilder.AddMvcOptions(options => options.Filters.AddService<PermissionMvcAuthorizationFilter>());
    }
}
