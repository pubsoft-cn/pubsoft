namespace PubSoft.Auditing.AspNetCore;

/// <summary>Wire shape of the detail response - the list fields plus payload captures and
/// entity changes. <c>detail</c>/<c>requestBody</c>/<c>responseBody</c> and the change-row
/// <c>propertiesJson</c> are absent unless the endpoint opted into
/// <c>AuditQueryEndpointOptions.ExposeSensitivePayloads</c>.</summary>
public sealed class AuditLogDetailDto : AuditLogItemDto
{
    /// <summary>Free-form detail payload (sensitive; suppressed by default).</summary>
    public string? Detail { get; init; }
    /// <summary>Captured request-body excerpt (sensitive; suppressed by default).</summary>
    public string? RequestBody { get; init; }
    /// <summary>Captured response-body excerpt (sensitive; suppressed by default).</summary>
    public string? ResponseBody { get; init; }
    /// <summary>Child entity-change rows.</summary>
    public IReadOnlyList<AuditEntityChangeDto> EntityChanges { get; init; } = [];
}
