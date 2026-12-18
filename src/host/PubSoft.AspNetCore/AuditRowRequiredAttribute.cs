namespace PubSoft.AspNetCore;


/// <summary>Endpoint metadata declaring the operation audit-worthy even when it would be
/// suppressed as evidence-free. The suppression discipline is deliberate: a successful request
/// that changed nothing and declared no business semantics is usually a read in disguise.
/// RPC-style hosts break that assumption - <c>POST /export</c>, <c>POST /trigger-x</c> are
/// operations with forensic value regardless of what the EF tracker observed. Apply the
/// attribute on controller actions, or call <see cref="AuditEndpointConventionExtensions.RequireAuditRow{TBuilder}"/>
/// on minimal API endpoints.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class AuditRowRequiredAttribute : Attribute
{
}
