---
purpose: package-level hosting guide for PubSoft.Auditing.AspNetCore
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Auditing.AspNetCore

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Auditing.AspNetCore/README.zh-CN.md)

Minimal-API query endpoints over [PubSoft.Auditing.EntityFrameworkCore](../PubSoft.Auditing.EntityFrameworkCore/README.md) audit persistence — strict query parsing, tenant fail-closed scoping, sensitive-payload suppression by default. Authorization is never presumed: the mapper returns a convention builder and the host attaches its own policy.

## Scope and Guarantees

What the endpoints enforce:

- **Strict parsing** — typed parameters that fail to parse answer 400 with an explicit message; keywords longer than `MaxKeywordLength` answer 400; inverted time ranges answer 400. Nothing degrades into a silent partial query.
- **Tenant fail-closed** — rows are scoped to the ambient tenant context. A tenantless context yields empty results unless the endpoint was statically mapped with `IncludeAllTenants` — cross-tenant reads are a per-endpoint deployment decision, never a query parameter, so clients cannot toggle them from outside. Detail lookups answer 404 for cross-tenant rows, indistinguishable from missing rows: existence never leaks across tenants.
- **Sensitive-payload suppression** — `detail`, `requestBody`, `responseBody`, and entity-change `propertiesJson` are absent from the wire unless `ExposeSensitivePayloads` is explicitly enabled per endpoint. Payload captures can carry business data; the safe side is the default. The same decision governs keyword search: under suppression the keyword filter never searches `detail` — a caller who cannot read payloads must not hold a boolean extraction oracle over them.
- **no-store** — both endpoints emit `Cache-Control: no-store`; audit data is never cacheable.
- **Fail-closed assembly** — mapping without `AddPubSoftAuditQuery<TDbContext>()` throws at map time, not at first request.

What is deliberately delegated to the host: **all authorization**. The endpoints are anonymous at the routing layer until the host attaches a policy. The package ships no permission-bit or account-tier model — see Residual Host Responsibilities.

## Setup

```csharp
builder.Services.AddPubSoftAuditQuery<MyDbContext>();   // read side, EF package

app.MapPubSoftAuditLogs<MyDbContext>("/myapp/audit-logs")
   .RequireAuthorization("audit-readers");             // host-owned policy
```

A platform-admin surface (tenantless callers reading across tenants) is a separate mapping with its own policy:

```csharp
app.MapPubSoftAuditLogs<MyDbContext>("/platform/audit-logs", options =>
       options.IncludeAllTenants = true)
   .RequireAuthorization("platform-admins");
```

Composite hosts map one pattern per domain context — each domain's rows stay in their own store:

```csharp
app.MapPubSoftAuditLogs<IdentityDbContext>("/identity/audit-logs").RequireAuthorization("audit-readers");
app.MapPubSoftAuditLogs<OrdersDbContext>("/orders/audit-logs").RequireAuthorization("audit-readers");
```

## Query surface

`GET {pattern}` — paged list, query parameters (all optional):

| Parameter | Type | Meaning |
|---|---|---|
| `entityType` | string | exact entity-type match (through change rows) |
| `changeKind` | enum name | `Created`/`Updated`/`Deleted`, case-sensitive |
| `subjectId` | string | exact acting-subject match — the stored subject claim value, not necessarily numeric |
| `success` | `true`/`false` | outcome filter |
| `startedAfter` / `startedBefore` | ISO-8601 | time range; inverted ranges answer 400 |
| `category` / `action` / `targetType` / `traceId` / `httpMethod` / `pathPrefix` | string | exact matches; `pathPrefix` is a prefix match on the request path |
| `entryPoint` / `operationName` / `correlationId` | string | exact matches; `correlationId` is an opaque upstream token separate from W3C `traceId` |
| `keyword` | string | `pathPrefix`-style match over path/target-name/detail, capped at `MaxKeywordLength` (default 200) — longer answers 400 |
| `keywordMatch` | enum name | `Substring` (default, unindexable) or `Prefix` (indexable) |
| `skip` / `take` | integer | offset paging, clamped to 0-10000 / 1-100 |
| `includeTotalCount` | `true`/`false` | default true; false skips the exact count and `totalCount` reports -1 |

`GET {pattern}/{id}` — detail including entity changes; 404 when missing or cross-tenant.

Wire contract: JSON camelCase; null fields are omitted entirely. `changeKind` serializes by name. `totalCount` is -1 when counting was skipped. The detail shape adds `detail`/`requestBody`/`responseBody`/`entityChanges[].propertiesJson` **only** when `ExposeSensitivePayloads` is on — otherwise those properties are absent.
## Options

| Option | Default | Meaning |
|---|---|---|
| `ExposeSensitivePayloads` | `false` | emit payload captures on detail responses — enable only behind operator-scoped authorization |
| `IncludeAllTenants` | `false` | tenantless callers read across all tenants — map as a separate privileged endpoint, never per-request input |
| `MaxKeywordLength` | 200 | longer keywords rejected with 400; bounded 16-1024 |

## Residual Host Responsibilities

- **Authorization is entirely yours.** Map nothing without `.RequireAuthorization(...)`. Audit rows leak operational detail — endpoints must never be anonymously reachable.
- **Payload capture discipline is upstream of this package.** What lands in `Detail`/`RequestBody`/`ResponseBody` is decided at capture time (redaction, caps); `ExposeSensitivePayloads` only controls wire exposure of whatever was captured.
- **Retention and archival** are configured on the persistence layer, not here.
- **Subject resolution** — the endpoints return stored subject ids/names verbatim; resolving them against a user directory is a host concern.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `MapPubSoftAuditLogs` |

**(options & records)**

`Action`, `Category`, `ChangedAt`, `ClientIp`, `CorrelationId`, `Detail`, `DurationMilliseconds`, `EntityChanges`, `EntityId`, `EntityType`, `EntryPoint`, `ExposeSensitivePayloads`, `FailureCode`, `HttpMethod`, `IncludeAllTenants`, `IsAdministrator`, `Items`, `MaxKeywordLength`, `OperationName`, `PropertiesJson`, `RequestBody`, `RequestPath`, `ResponseBody`, `StartedAt`, `StatusCode`, `SubjectId`, `SubjectName`, `Success`, `TargetId`, `TargetName`, `TargetType`, `TenantId`, `TotalCount`, `TraceId`, `UserAgent`

<!-- pubsoft:api-surface:end -->
