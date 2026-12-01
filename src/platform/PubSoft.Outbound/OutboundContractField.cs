using PubSoft.Contracts;

namespace PubSoft.Outbound;

/// <summary>
/// One contract field expressed as a compile-time delegate: wire name, binding source,
/// emit behavior, and a typed getter. Used by <see cref="OutboundContractFieldSet"/> as the
/// reflection-free request-projection path for AOT/trimming hosts.
/// </summary>
/// <param name="ApiName">Wire name (already naming-policy applied).</param>
/// <param name="Source">Where the field binds on the wire.</param>
/// <param name="Emit">Emission behavior; overridden by <paramref name="ShouldOmit"/> when supplied.</param>
/// <param name="Flatten">When true and <paramref name="NestedFields"/> is set, merges the nested object's projection.</param>
/// <param name="Getter">Compile-time-typed value getter, e.g. <c>r => ((MyRequest)r).AppId</c>.</param>
/// <param name="NestedFields">Field set for <paramref name="Flatten"/> nested objects.</param>
/// <param name="ShouldOmit">Optional custom omit predicate (e.g. <c>v =&gt; v is null or 0</c>); overrides <paramref name="Emit"/>.</param>
/// <param name="DefaultValue">
/// The boxed CLR default compared against for <see cref="EmitBehavior.IgnoreIfDefault"/> (e.g. <c>0</c>,
/// <c>false</c>). There is no reflection to recover the type default here - when omitted and no
/// <paramref name="ShouldOmit"/> is supplied, IgnoreIfDefault degrades to "omit null".
/// </param>
public sealed record OutboundContractField(
    string ApiName,
    FieldSource Source,
    EmitBehavior Emit,
    bool Flatten,
    Func<object, object?> Getter,
    OutboundContractFieldSet? NestedFields = null,
    Func<object?, bool>? ShouldOmit = null,
    object? DefaultValue = null);
