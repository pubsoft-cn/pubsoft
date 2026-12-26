namespace PubSoft.Core;

/// <summary>
/// Declares that a pipeline extension (<c>Use*</c> middleware, endpoint mapper, startup
/// validator) requires the given service types to be registered, typically because it resolves
/// them per request through <c>HttpContext.RequestServices</c> outside the reach of
/// <c>ValidateOnBuild</c>. The PubSoft pipeline-pairing analyzer (PUBSOFT039) warns when an
/// invocation has no matching registration in the compilation - the historical failure mode is
/// a mounted middleware whose dependencies were never registered, silently degrading to a
/// no-op for weeks.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
[ApiLevel(ApiStability.Stable, "0.1.0-alpha.27")]
public sealed class RequiresServicesAttribute(params Type[] serviceTypes) : Attribute
{
    /// <summary>Service types the annotated method needs registered.</summary>
    public Type[] ServiceTypes { get; } = serviceTypes;
}
