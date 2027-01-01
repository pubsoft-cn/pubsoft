namespace PubSoft.Auditing;

/// <summary>Well-known low-cardinality audit entrypoint tokens. Hosts may use additional bounded tokens.</summary>
public static class AuditEntryPoints
{
    /// <summary>HTTP request entrypoint.</summary>
    public const string Http = "http";
    /// <summary>Message-consumer entrypoint.</summary>
    public const string Message = "message";
    /// <summary>Scheduled or background job entrypoint.</summary>
    public const string Job = "job";
    /// <summary>Command-line/tool entrypoint.</summary>
    public const string Cli = "cli";
}
