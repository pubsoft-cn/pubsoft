namespace PubSoft.Auditing;

/// <summary>How the audit operation executor handles snapshot-write failures after the business body has run.</summary>
public enum AuditSinkFailureMode
{
    /// <summary>Log and continue; matches the HTTP middleware posture that audit must not replace the business outcome.</summary>
    BestEffort = 0,
    /// <summary>Surface the sink failure to the caller when the business body itself completed. Use only when the surrounding retry/replay semantics are understood.</summary>
    FailOperation = 1
}
