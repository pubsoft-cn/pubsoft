namespace PubSoft.Auditing;


/// <summary>Mutable per-request audit scope; finalized into an immutable snapshot.</summary>
public interface IAuditScope
{
    /// <summary>Whether auditing is active for this scope.</summary>
    bool IsEnabled { get; }
    /// <summary>Whether the scope is currently finalizing (suppresses nested writes).</summary>
    bool IsFinalizing { get; }

    /// <summary>Captures the request facts exactly once; later calls fail fast.</summary>
    void Initialize(AuditRequestContext request);
    /// <summary>Attaches business-operation metadata.</summary>
    void SetBusiness(
        string? category = null,
        string? action = null,
        string? targetType = null,
        string? targetId = null,
        string? targetName = null,
        string? detail = null);
    /// <summary>Marks the scope as failed with an optional code.</summary>
    void MarkFailure(string? failureCode = null);
    /// <summary>Attaches the captured request-body excerpt. The default no-op keeps custom
    /// scope implementations source- and binary-compatible; implementations that ignore the
    /// call simply produce rows without bodies - the pre-feature behavior.</summary>
    void SetRequestBody(string? requestBody) { }
    /// <summary>Attaches the captured response-body excerpt; see <see cref="SetRequestBody"/>.</summary>
    void SetResponseBody(string? responseBody) { }
    /// <summary>Requires this request to produce an audit row even when it would be suppressed
    /// as evidence-free. The suppression discipline is deliberate: a successful request that
    /// changed nothing and declared no business semantics is usually a read in disguise. RPC-style
    /// hosts break that assumption - their POST endpoints are operations, not mutations - so
    /// endpoints opt back into coverage declaratively. The default no-op keeps custom scope
    /// implementations compatible.</summary>
    void RequireRow() { }
    /// <summary>Freezes the scope into a snapshot; null when disabled or when a successful operation carries no evidence.</summary>
    AuditRequestSnapshot? Finalize(bool success, int statusCode);
}
