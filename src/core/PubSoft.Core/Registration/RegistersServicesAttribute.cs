namespace PubSoft.Core;

/// <summary>
/// Declares that an <c>Add*</c> service-collection extension registers the given service types.
/// Consumed by the PubSoft pipeline-pairing analyzer (PUBSOFT039): a <c>Use*</c> method whose
/// <see cref="RequiresServicesAttribute"/> requirements are satisfied by the union of all
/// <c>RegistersServices</c> declarations invoked in the compilation produces no diagnostic.
/// Host-side wrappers that forward to an annotated <c>Add*</c> may carry the same attribute to
/// keep the pairing visible to the analyzer.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
[ApiLevel(ApiStability.Stable, "0.1.0-alpha.27")]
public sealed class RegistersServicesAttribute(params Type[] serviceTypes) : Attribute
{
    /// <summary>Service types the annotated method registers.</summary>
    public Type[] ServiceTypes { get; } = serviceTypes;
}
