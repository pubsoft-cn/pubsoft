namespace PubSoft.Auditing;

/// <summary>Options for <see cref="AuditOperationExecutor"/>.</summary>
public sealed class AuditOperationExecutorOptions
{
    /// <summary>
    /// Whether the operation itself counts as audit evidence. Default true because executor use is an
    /// explicit per-operation opt-in: even a successful empty handler leaves a row carrying entrypoint,
    /// operation name, actor, and correlation metadata. Set false only for high-volume operations that
    /// deliberately want the HTTP-style evidence-free-success suppression. This never overrides
    /// <c>AuditScopeOptions.Enabled = false</c> or the sink-failure policy.
    /// </summary>
    public bool AlwaysEmitOperationAudit { get; set; } = true;

    /// <summary>Snapshot-write failure posture. Default is <see cref="AuditSinkFailureMode.BestEffort"/>.</summary>
    public AuditSinkFailureMode SinkFailureMode { get; set; } = AuditSinkFailureMode.BestEffort;

    internal AuditOperationExecutorOptions CloneAndValidate()
    {
        if (!Enum.IsDefined(SinkFailureMode))
            throw new ArgumentOutOfRangeException(nameof(SinkFailureMode), "Sink failure mode must be a defined value.");
        return (AuditOperationExecutorOptions)MemberwiseClone();
    }
}
