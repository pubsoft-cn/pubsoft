namespace PubSoft.Auditing;

/// <summary>Entrypoint-neutral operation facts used to initialize an audit unit of work.</summary>
public sealed record AuditOperationContext
{
    /// <summary>Creates validated operation facts.</summary>
    /// <param name="entryPoint">Low-cardinality entrypoint token, normally one of <see cref="AuditEntryPoints"/>.</param>
    /// <param name="operationName">Stable low-cardinality operation name (consumer operation, job name, command name).</param>
    /// <param name="actor">Acting subject, when known.</param>
    /// <param name="traceId">W3C trace id when the operation participates in distributed tracing.</param>
    /// <param name="correlationId">Opaque upstream correlation id; unlike <paramref name="traceId"/> it is not required to be W3C-shaped.</param>
    public AuditOperationContext(
        string entryPoint,
        string operationName,
        AuditActorContext? actor = null,
        string? traceId = null,
        string? correlationId = null)
    {
        EntryPoint = ValidateBounded(entryPoint, nameof(entryPoint), 32);
        OperationName = ValidateBounded(operationName, nameof(operationName), 256);
        Actor = actor;
        TraceId = ValidateOptionalBounded(traceId, nameof(traceId), 64);
        if (TraceId is not null && !IsW3CTraceId(TraceId))
            throw new ArgumentException("TraceId must be a W3C trace id (32 lowercase hexadecimal characters, not all zero); use CorrelationId for opaque propagation tokens.", nameof(traceId));
        CorrelationId = ValidateOptionalBounded(correlationId, nameof(correlationId), 128);
    }

    /// <summary>Low-cardinality entrypoint token.</summary>
    public string EntryPoint { get; }
    /// <summary>Stable low-cardinality operation name.</summary>
    public string OperationName { get; }
    /// <summary>Acting subject, when known.</summary>
    public AuditActorContext? Actor { get; }
    /// <summary>W3C trace id, when available.</summary>
    public string? TraceId { get; }
    /// <summary>Opaque upstream correlation id, when available.</summary>
    public string? CorrelationId { get; }

    private static string ValidateBounded(string value, string paramName, int maxLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (value.Length > maxLength || value.Any(char.IsControl))
            throw new ArgumentException($"Value must be at most {maxLength} non-control characters.", paramName);
        return value;
    }

    private static string? ValidateOptionalBounded(string? value, string paramName, int maxLength)
    {
        if (value is null)
            return null;
        if (value.Length == 0 || value.Length > maxLength || value.Any(char.IsControl))
            throw new ArgumentException($"Value must be at most {maxLength} non-control characters.", paramName);
        return value;
    }

    private static bool IsW3CTraceId(string value)
    {
        if (value.Length != 32)
            return false;
        var anyNonZero = false;
        foreach (var character in value)
        {
            var isHex = character is >= '0' and <= '9' or >= 'a' and <= 'f';
            if (!isHex)
                return false;
            anyNonZero |= character != '0';
        }
        return anyNonZero;
    }
}
