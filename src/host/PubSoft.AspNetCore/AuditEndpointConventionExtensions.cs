using Microsoft.AspNetCore.Builder;

namespace PubSoft.AspNetCore;


/// <summary>Endpoint-convention wiring for audit metadata.</summary>
public static class AuditEndpointConventionExtensions
{
    /// <summary>Marks the endpoint audit-required: the request produces an audit row even when
    /// it succeeds without entity changes or declared business semantics - the escape hatch for
    /// RPC-style operations whose evidence does not live in the EF tracker. Controller actions
    /// use <see cref="AuditRowRequiredAttribute"/> directly.</summary>
    public static TBuilder RequireAuditRow<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.WithMetadata(new AuditRowRequiredAttribute());
        return builder;
    }
}
