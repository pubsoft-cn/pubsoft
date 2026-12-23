using PubSoft.AspNetCore;

namespace Microsoft.AspNetCore.Builder;


/// <summary>Registration for the member-scope middleware.</summary>
public static class MemberScopeMiddlewareExtensions
{
    /// <summary>Register member-scope establishment -- place AFTER authentication (claims exist
    /// there) and BEFORE authorization/endpoints, so every downstream consumer sees the bound scope.
    /// The claim must match whatever write attribution uses: attribution and filtering draw from
    /// the same ambient scope by construction.</summary>
    public static IApplicationBuilder UsePubSoftMemberScope(
        this IApplicationBuilder app, string claimType = "sub")
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<MemberScopeMiddleware>(claimType);
    }
}
