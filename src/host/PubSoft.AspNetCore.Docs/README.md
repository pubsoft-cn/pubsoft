---
purpose: package-level hosting guide for PubSoft.AspNetCore.Docs
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-18
---

# PubSoft.AspNetCore.Docs

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/host/PubSoft.AspNetCore.Docs/README.zh-CN.md)

Self-hosted API documentation for ASP.NET Core services — a Swashbuckle-free
catalog generated from `EndpointDataSource` + XML doc comments, bounded CLR type
schemas, and an optional semantic overlay JSON, plus an embedded docs page and
companion TypeScript/C# client and AI handoff generators shipped inside the NuGet
package.

## Scope and Guarantees

- This is an **internal handoff catalog**, not an OpenAPI implementation. It cannot
  feed standard OpenAPI tooling (Swagger UI import, REST-client plugins, OpenAPI
  codegen), and the embedded page is read-only — there is deliberately no try-it-out
  invocation surface.
- Complex parameters and declared response types are expanded into a **bounded CLR
  reflection schema**. This closes the common "opaque input DTO" documentation gap,
  but it is not serializer-complete OpenAPI schema fidelity: custom converters,
  runtime polymorphism, validation behavior, and host-specific JSON naming policies
  are outside the model.
- Schema output is bounded by depth/property/node budgets. Cycles and truncations are
  explicitly marked (`truncated` + `truncatedReason`) rather than silently omitted.
- The catalog exposes the service's **entire route map plus CLR type/property names**.
  It is opt-in and **Development-only by default** (`DevelopmentOnly`); for non-dev
  exposure set it false and combine with `RequireAuthorization = true` or a network gate.
- The catalog is built once per process and cached; call
  `ApiDocsCatalogService.Invalidate()` after dynamic route changes.

## Security notes

- The docs page escapes **all** rendered endpoint content (`summary`/`note`/`example`/
  schema names and docs) through HTML-entity encoding — XML doc comments and overlay
  text cannot inject markup.
- MD/JSON export is generated **client-side** from the already-fetched catalog — no
  additional server surface. Download filenames are sanitized to `[\w.-]+`.
- `apigen.mjs` treats the catalog as untrusted data: path parameters are
  re-interpolated only after escaping `` ` ``/`$` in route patterns, doc comments are
  `*/`-escaped, and example payloads drive **type inference only** — their values are
  never emitted as code.
- `apihandoff.mjs` is an offline projector, not another runtime endpoint. Its output
  exposes routes, fields, enums, auth labels, and business vocabulary at catalog-level
  sensitivity; review it before feeding it to an external model and pass `--no-examples`
  when overlay examples must not leave the host.
- The overlay path comes from host configuration (not request input); corrupt overlay
  JSON is caught and never blocks serving.
- `DevelopmentOnly` (default true) skips mapping entirely outside Development;
  `RequireAuthorization` adds an auth gate for the rare non-dev exposure. The catalog
  is otherwise a read-only GET with no CSRF surface.

## Setup

```csharp
builder.Services.AddPubSoftApiDocs(o =>
{
    o.Title = "My Service API";
    o.CatalogPath = "/docs/catalog";
    o.PagePath = "/docs";                 // null = JSON catalog only
    o.OverlayPath = "configs/api-docs-overlay.json";
    o.RequireAuthorization = false;       // true → RequireAuthorization() on both endpoints

    // Optional: teach the catalog the meaning of host-specific permission filters.
    // Return null when the detector has no certain answer - unknown is honest.
    o.AuthDetector = ep => ep.Metadata.Any(m => m is MyRequirePermissionFilter)
        ? "permission"
        : null;

    // Schema bounds (shown with defaults); raise deliberately for large DTO graphs.
    o.IncludeTypeSchemas = true;
    o.MaxSchemaDepth = 2;
    o.MaxSchemaProperties = 32;
    o.MaxSchemaNodes = 128;

    o.GroupBy = (method, path) => path.StartsWith("/api/report") ? "reports" : "misc";
    o.ExtraEndpoints.Add(new ApiDocExtraEndpoint
    {
        Method = "WS", Path = "/ws", Group = "realtime",
        Summary = "live order push",
        Note = "connect ?clientId=…; broadcasts {type:\"order\",data:{…}}"
    });
});
app.MapPubSoftApiDocs();
```

## Catalog schemas

When `IncludeTypeSchemas` is enabled, controller parameters carry `schema` and declared
response types carry `responseSchema`. A typical complex query DTO becomes field-visible:

```json
{
  "name": "input",
  "at": "Query",
  "type": "TaskListInput",
  "schema": {
    "kind": "object",
    "type": "TaskListInput",
    "clrType": "Acme.Tasks.TaskListInput",
    "fields": [
      { "name": "ProjectId", "kind": "primitive", "type": "Int64",
        "nullable": true, "required": false, "canWrite": true, "doc": "Project id." }
    ]
  }
}
```

Schema `kind` is `primitive`, `enum`, `object`, `array`, `dictionary`, or `opaque`.
Object fields use CLR property names; `jsonName` appears only when an explicit
`[JsonPropertyName]` is present. `enum` nodes include `enumValues`; collection nodes
use `element` (and dictionaries also use `key`). Interfaces/abstract types are marked
`open` because concrete implementations may carry more shape. The schema reflection
never follows framework/infrastructure object graphs indefinitely: depth, property,
and total-node truncation are explicit in the JSON. The catalog intentionally keeps
all action parameters with their binding-source classification, including non-wire
`Special`/`Services` entries such as `CancellationToken` and method-injected services;
downstream generators project that complete catalog onto the wire surface.

## Auth labels

Auth label precedence is:

1. overlay `auth`;
2. host `AuthDetector` — for custom permission filters or host-global policy facts;
3. built-in metadata detection when `DetectAuthMetadata` is true;
4. `unknown`.

Built-in detection recognizes `IAuthorizeData` endpoint metadata and MVC
`IAuthorizationFilter`/`IAsyncAuthorizationFilter` instances, including globally
registered `AuthorizeFilter` instances materialized into endpoint metadata.
`AllowAnonymous` is reported as `open`. The built-in positive label remains `jwt`
for catalog compatibility; read it as "authorization detected", not as proof that
the configured authentication scheme is JWT. Custom action filters such as a
permission filter are not guessed — wire `AuthDetector` or overlay entries explicitly.

## Overlay file

```json
{
  "endpoints": {
    "GET /api/v2/report/overview": {
      "group": "reports",
      "note": "amounts are in yuan; subject: global|merchant:{id}|outlet:{id}",
      "auth": "open",
      "example": { "totalAmount": 52334754.25, "orderCount": 3863533 }
    }
  },
  "extra": [
    { "method": "WS", "path": "/ws/v2", "group": "realtime",
      "summary": "order push", "note": "send {\"type\":\"heartbeat\"} → ack" }
  ]
}
```

Keys are `"METHOD /path"`. `example` payloads drive both the rendered docs page and
**example-driven type inference** in the client generator.

## Client generation

`apigen.mjs` is shipped in the NuGet package at `tools/apigen.mjs`; the package also
imports a `PubSoftApiGenPath` MSBuild property through `buildTransitive`. Consumers
therefore do not need a PubSoft source checkout or a separate npm dependency:

```xml
<Target Name="GenerateApiClient">
  <Exec Command="node &quot;$(PubSoftApiGenPath)&quot; http://localhost:5090/docs/catalog -o src/api/api-client.ts" />
</Target>
```

Direct invocation is also possible from the restored package (the exact version is
the consumer's resolved package version):

```bash
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apigen.mjs \
  http://localhost:5090/docs/catalog -o src/api/api-client.ts
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apigen.mjs \
  http://localhost:5090/docs/catalog --lang cs --name Acme -o AcmeClient.cs
```

TS emits `api.getXxx(...)` typed via `example` inference (no example → `Promise<unknown>`).
C# emits a `HttpClient`-based `<Name>Client`. When example inference produces
response types, those payloads become `record` types and the file also emits a
source-gen `<Name>JsonContext`; endpoints without examples read as `JsonElement?`.
Typed response reads are source-generated, while `object?` body serialization remains
reflection-dependent. The generator currently keys precise types off overlay examples;
catalog schemas are documentation data and are not yet a replacement for those examples. It emits only
wire inputs: `Special`/`Services` parameters are omitted, `Query`/`Body`/`Path` are
supported, and any other binding source (for example `Header`, `Form`, `FormFile`,
`Custom`, or ambiguous `ModelBinding`) fails generation instead of silently producing
a wrong client. ASP.NET route constraints such as `{id:long}` are normalized out of
generated wire paths; path arguments are typed from catalog metadata and URL-encoded.
In the TypeScript client, object-valued query inputs are recursively emitted in
ASP.NET model-binding key shape (`input.ProjectId`, `input.Ids[0]`,
`input.Nested.Label`) rather than as one scalar object value; the C# client accepts
an already wire-shaped query dictionary. Requires Node >= 18; accepts a catalog URL
or a saved `catalog.json`.
Since the catalog is DevelopmentOnly by default, generate against a dev host or pass
`--header 'Authorization: …'` when the endpoint is gated. PubSoft contributors can
still use the canonical source copy at `scripts/apigen.mjs`.

## Agent handoff generation

`apihandoff.mjs` projects machine-readable API documentation into deterministic artifacts
for UI-design agents and LLM consumption. It is deliberately offline: no extra runtime
endpoint is required, and the host can review/redact the files before they leave the
service boundary.

```xml
<Target Name="GenerateApiHandoff">
  <Exec Command="node &quot;$(PubSoftApiHandoffPath)&quot; --catalog http://localhost:5090/docs/catalog --edge-openapi http://localhost:5090/edge/openapi.json --out artifacts/api-handoff" />
</Target>
```

Either input may be a URL or a saved JSON file, and at least one input is required:

```bash
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apihandoff.mjs \
  --catalog catalog.json --out artifacts/api-handoff
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apihandoff.mjs \
  --catalog catalog.json --edge-openapi edge-openapi.json \
  --out artifacts/api-handoff --no-examples
```

Output files:

- `api-facts.json` — transport-level facts only. HTTP endpoints remain `kind=http`;
  Edge methods remain `kind=edgeRpc` with `method`, `gatewayPath`, optional `pseudoPath`,
  and factual accepted schemes. HTTP `input.parameters` omit non-wire `Special`/`Services`
  entries while preserving genuine binding-source labels. Object/enum schemas are
  deduplicated by deterministic structural hash ids. HTTP CLR-property wire names carry
  `wireNameSource` because camelCase is usually inference, not a framework-wide guarantee.
- `ui-handoff.json` — a resource-oriented projection for UI agents: inferred list
  filters, table columns, forms, low-confidence `*Id` relation hints, and explicit
  confidence/evidence metadata.
- `api-handoff.md` — a low-noise markdown summary suitable for prompts. It explicitly
  instructs consuming models not to invent unknowns.

The output is deterministic for identical inputs (no wall-clock timestamp). Unknowns are
first-class: HTTP auth remains `label-only` because the catalog does not know the enforcing
scheme semantics, HTTP `requiredSource=catalog-metadata` is catalog/model metadata rather
than proof of serializer-level rejection, and Edge RPC response `data` remains `unknown`
because the envelope is unconstrained. Use `--wire-naming camelCase|preserve|unknown` to control HTTP CLR-property
wire-name inference and `--no-examples` to omit every example payload. The generator
requires Node >= 18. PubSoft contributors can use the canonical source copy at
`scripts/apihandoff.mjs`; `scripts/verify-apihandoff.sh` is the fixture gate.

## Options

| Option | Default | Meaning |
|---|---|---|
| `CatalogPath` | `/docs/catalog` | JSON catalog endpoint path |
| `PagePath` | `/docs` | Embedded docs page path; null disables the page |
| `Title` | `API Docs` | Document title |
| `OverlayPath` | null | Overlay JSON path, absolute or content-root-relative |
| `GroupBy` | first two path segments | Navigation grouping rule |
| `ExtraEndpoints` | empty | Manual WS/non-controller entries |
| `RequireAuthorization` | false | Require endpoint authorization for catalog/page |
| `DevelopmentOnly` | true | Map nothing outside Development |
| `DetectAuthMetadata` | true | Use built-in endpoint/filter auth metadata detection |
| `AuthDetector` | null | Host detector for custom permission/auth facts |
| `IncludeTypeSchemas` | true | Emit bounded parameter/response reflection schemas |
| `MaxSchemaDepth` | 2 | Maximum nested object levels, root = 1 |
| `MaxSchemaProperties` | 32 | Maximum properties per object node |
| `MaxSchemaNodes` | 128 | Total schema node budget per parameter/response root |
| `IncludeNonActionEndpoints` | false | Include non-controller endpoints in the catalog |

## Residual Host Responsibilities

- Keep overlay examples truthful and review them like contracts; stale examples produce
  stale generated clients.
- Implement `AuthDetector` when the host uses custom permission filters outside the
  endpoint authorization metadata pipeline; otherwise those endpoints honestly remain
  `unknown`.
- Gate non-development exposure deliberately. The catalog reveals route and type shape,
  not just hand-written descriptions.
- Provide standard OpenAPI separately if external tooling interoperability or browser
  try-it-out is a real requirement; this package deliberately does not cover either.
- Configure JSON serializer/model-binding behavior in the host. Reflection schemas are
  CLR documentation models, not a promise about every custom runtime conversion.
- Treat generated handoff artifacts as sensitive API-surface exports. Review/redact them
  before sending them to external LLM providers, use `--no-examples` where appropriate,
  and do not let a consuming model fill `unknown` values with guesses. Use `--header` for
  credentials rather than embedding tokens in input URLs; source input strings are recorded
  in artifact provenance.

## Public API surface

- `PubSoft.AspNetCore.Docs`: `ApiDocExtraEndpoint` `ApiDocsCatalogService`
  `ApiDocsExtensions` `ApiDocsOptions`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftApiDocs` |
| `MapPubSoftApiDocs` |

**(options & records)**

`AuthDetector`, `CatalogPath`, `DetectAuthMetadata`, `DevelopmentOnly`, `Example`, `Group`, `GroupBy`, `IncludeNonActionEndpoints`, `IncludeTypeSchemas`, `MaxSchemaDepth`, `MaxSchemaNodes`, `MaxSchemaProperties`, `Method`, `OverlayPath`, `PagePath`, `RequireAuthorization`, `Summary`, `Title`

<!-- pubsoft:api-surface:end -->
