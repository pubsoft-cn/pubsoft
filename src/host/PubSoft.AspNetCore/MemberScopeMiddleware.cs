using Microsoft.AspNetCore.Http;
using PubSoft.Domain;

namespace PubSoft.AspNetCore;


/// <summary>
/// Establishes the ambient member scope from the authenticated user's claim for the
/// downstream request pipeline. Framework-owned replacement for hand-rolled per-host
/// middleware: the scope is the single source for both write attribution and query
/// filtering, so correct layering (a layer wrapping <c>await next()</c>) must not be
/// left to integrator reimplementation. Place AFTER authentication middleware.
/// Unauthenticated or unparseable requests proceed without a bound scope -- the
/// fail-closed write guard in PubSoftDbContext then rejects member-scoped writes.
/// </summary>
public sealed class MemberScopeMiddleware
{
    private readonly RequestDelegate _next;
    private readonly string _claimType;

    /// <summary>Creates the middleware.</summary>
    public MemberScopeMiddleware(RequestDelegate next, string claimType = "sub")
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentException.ThrowIfNullOrEmpty(claimType);
        _next = next;
        _claimType = claimType;
    }

    /// <summary>Establishes the scope when an ambient context and parseable claim are present.</summary>
    public async Task InvokeAsync(HttpContext context, IMemberScopeContext memberScopeContext)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(memberScopeContext);
        if (memberScopeContext is AmbientMemberScopeContext ambient &&
            long.TryParse(context.User.FindFirst(_claimType)?.Value, out var memberId))
        {
            using (ambient.Change(memberId, isMemberScoped: true))
            {
                await _next(context).ConfigureAwait(false);
                return;
            }
        }
        await _next(context).ConfigureAwait(false);
    }
}
