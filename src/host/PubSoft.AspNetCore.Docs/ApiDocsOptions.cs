using System.Text.Json;
using Microsoft.AspNetCore.Routing;

namespace PubSoft.AspNetCore.Docs;

/// <summary>
/// Options for the PubSoft API docs catalog. The catalog exposes the service's full
/// route map and bounded type shapes -- an internal/dev surface: mapped only in Development unless
/// <see cref="DevelopmentOnly"/> is disabled, and can be additionally gated with
/// <see cref="RequireAuthorization"/>.
/// </summary>
public sealed class ApiDocsOptions
{
    /// <summary>Path of the JSON catalog endpoint.</summary>
    public string CatalogPath { get; set; } = "/docs/catalog";

    /// <summary>
    /// Path of the rendered docs page (embedded asset). Null disables the page while
    /// keeping the JSON catalog.
    /// </summary>
    public string? PagePath { get; set; } = "/docs";

    /// <summary>Document title shown on the page and catalog.</summary>
    public string Title { get; set; } = "API Docs";

    /// <summary>
    /// Optional path (absolute, or relative to ContentRootPath) of a JSON overlay file
    /// adding semantic annotations per endpoint:
    /// <code>{ "endpoints": { "GET /x": { "group": "..", "note": "..", "auth": "jwt", "example": {...} } },
    ///          "extra": [ { "method": "WS", "path": "/ws", "summary": "..", "group": "..", "note": ".." } ] }</code>
    /// </summary>
    public string? OverlayPath { get; set; }

    /// <summary>
    /// Grouping rule for the page navigation. Receives (method, path); default groups
    /// by the first two path segments.
    /// </summary>
    public Func<string, string, string>? GroupBy { get; set; }

    /// <summary>
    /// Extra non-HTTP entries merged into the catalog (e.g. WebSocket protocols that
    /// endpoint enumeration cannot see).
    /// </summary>
    public List<ApiDocExtraEndpoint> ExtraEndpoints { get; } = new();

    /// <summary>
    /// When true, both catalog and page require authorization via the endpoint's
    /// auth metadata pipeline (e.g. an AuthorizeAttribute policy).
    /// </summary>
    public bool RequireAuthorization { get; set; }

    /// <summary>
    /// When true (default), <see cref="Microsoft.Extensions.DependencyInjection.ApiDocsExtensions.MapPubSoftApiDocs"/> maps nothing
    /// outside the Development environment -- the catalog exposes the full route map and
    /// type/property names, so production exposure must be an explicit opt-in.
    /// </summary>
    public bool DevelopmentOnly { get; set; } = true;

    /// <summary>
    /// When true, endpoints are marked auth=jwt if their endpoint metadata
    /// contains authorization requirements; overlay "auth" always wins. The built-in
    /// label is a compatibility label for "authorization detected", not proof that
    /// the authentication scheme is JWT.
    /// </summary>
    public bool DetectAuthMetadata { get; set; } = true;

    /// <summary>
    /// Optional host-provided auth label detector. Return a label only when the host
    /// knows the requirement for this endpoint (for example from a custom permission
    /// filter); return null to defer to built-in metadata detection. Overlay "auth"
    /// always wins. Detectors must not guess - unknown is the honest fallback.
    /// </summary>
    public Func<RouteEndpoint, string?>? AuthDetector { get; set; }

    /// <summary>
    /// When true (default), parameters and declared response types carry a bounded
    /// CLR reflection schema so complex input DTOs are field-visible without hand-written
    /// overlay examples. The schema is a documentation model, not a serializer-complete
    /// OpenAPI schema.
    /// </summary>
    public bool IncludeTypeSchemas { get; set; } = true;

    /// <summary>
    /// Maximum nested object levels emitted for a type schema (root object = 1).
    /// Values below 1 are clamped to 1; deeper objects are explicitly marked truncated.
    /// </summary>
    public int MaxSchemaDepth { get; set; } = 2;

    /// <summary>
    /// Maximum properties emitted per object node. Values below 1 are clamped to 1;
    /// objects beyond the limit are explicitly marked truncated.
    /// </summary>
    public int MaxSchemaProperties { get; set; } = 32;

    /// <summary>
    /// Maximum schema nodes emitted per parameter/response root. Values below 1 are
    /// clamped to 1; schemas beyond the budget are explicitly marked truncated.
    /// </summary>
    public int MaxSchemaNodes { get; set; } = 128;

    /// <summary>
    /// When false (default), only controller actions are catalogued -- catch-all
    /// fallbacks, health checks, and bare Map endpoints are treated as
    /// infrastructure noise. Set true for hosts built on minimal APIs.
    /// </summary>
    public bool IncludeNonActionEndpoints { get; set; }
}

/// <summary>Manual catalog entry for non-controller surfaces (WS protocols, raw maps).</summary>
public sealed class ApiDocExtraEndpoint
{
    /// <summary>HTTP verb or channel tag for the documented operation.</summary>
    public string Method { get; set; } = "WS";
    /// <summary>Route path of the documented operation.</summary>
    public string Path { get; set; } = "";
    /// <summary>One-line description shown in the catalog.</summary>
    public string? Summary { get; set; }
    /// <summary>Documentation group the entry belongs to.</summary>
    public string? Group { get; set; }
    /// <summary>Additional notes for the entry.</summary>
    public string? Note { get; set; }
    /// <summary>Auth requirement label (e.g. "open", "token").</summary>
    public string Auth { get; set; } = "open";
    /// <summary>Example request/response payload.</summary>
    public JsonElement? Example { get; set; }
}
