---
purpose: package-level hosting guide for PubSoft.Authorization
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-18
---

# PubSoft.Authorization

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/security/PubSoft.Authorization/README.zh-CN.md)


`PubSoft.Authorization` provides framework-independent permission metadata, lookup, and evaluation against host-supplied grants. It does not authenticate callers, store grants, or resolve user roles. `PubSoft.AspNetCore` adds an opt-in Minimal API endpoint filter; it is not global middleware and does not enforce MVC controllers.

## Define and Register Permissions

Implement `IPermissionDefinitionProvider` and pass providers to `PermissionDefinitionRegistry` at application composition time:

```csharp
using PubSoft.Authorization;

public sealed class UserPermissions : IPermissionDefinitionProvider
{
    public IReadOnlyList<PermissionDefinition> GetDefinitions() =>
    [
        new PermissionDefinition
        {
            ModuleKey = "users",
            Flags = PermissionFlags.Query | PermissionFlags.Create,
            DisplayName = "Users",
            ApiPaths = ["GET /api/users", "POST /api/users"],
            FrontendRoutes = ["/users", "/users/:userId"]
        }
    ];
}

var catalog = new PermissionDefinitionRegistry([new UserPermissions()]);
var matches = catalog.GetByApiPath("GET", "/api/users");
```

The registry validates module keys, non-zero known flag bits, extension metadata, duplicate module/flag keys, path syntax, and duplicate paths, then snapshots definitions and route collections. API patterns use `METHOD /path`; frontend and API templates accept a whole path segment as `:name` or `{name}`. Lookup is segment-count exact, ignores HTTP method casing and trailing path slashes, and compares literal path segments ordinally. Query strings and fragments are not part of lookup paths.

`PermissionModuleRegistry` aggregates module providers and resolves display names/descriptions. Metadata attributes such as `PermissionModuleAttribute`, `RequirePermissionAttribute`, `RequireCustomPermissionAttribute`, `RequireExtPermissionAttribute`, and `PermissionExemptAttribute` are framework-independent annotations; this package does not scan assemblies or enforce them. Requirement attributes reject empty flag sets at construction so a misconfigured endpoint cannot become a vacuous allow.

## MVC Module Discovery and Registration

`AddPermissionModuleDiscovery()` scans MVC action descriptors. By default it understands the upstream attribute protocol: module/client dimensions come from `RequirePermissionAttribute`, `RequireCustomPermissionAttribute`, and `RequireExtPermissionAttribute` first; `PermissionModuleAttribute` supplies a module pin plus display metadata when no requirement attribute is present; `RouteModuleMap` is the longest-segment-prefix fallback. Discovered standard requirement bits are unioned into `AvailableFlags`, and custom permission names enter `CustomPermissions`; extension flag values have no catalog surface on `DiscoveredPermissionModule`. Resolver hooks remain available for host-specific metadata, and `ClientCodeResolver` covers custom/pin/route resolution when a host carries client scope outside the upstream attributes.

```csharp
services.AddPermissionModuleDiscovery(options =>
{
    options.RouteModuleMap["api/reports"] = "reports";
});
services.AddScoped<IPermissionModuleRegistrationSink, ReportPermissionModuleSink>();
services.AddPermissionModuleAutoRegistration();
```

`DiscoveredPermissionModule.ClientCode` carries the client namespace (empty = legacy/default namespace, matched exactly rather than as a wildcard). The auto-registrar creates a service scope, resolves scoped sinks such as DbContext-backed implementations, batches modules by client code, and invokes every registered sink in dependency-injection order. Registration failure — including enabling auto-registration without any sink — aborts startup by default because a missing module keyspace silently degrades permission administration. `SinkResolution = First` is retained only for compatibility with the original single-sink behavior.

`FailureMode` is a topology decision, not a blanket non-production label. Keep `Fail` when registration is in the correctness or availability path — typical for process-local embedded sinks and for per-request grant-provider topologies where identity unavailability already fails enforcement. `Warn` can be a deliberate long-term production posture only when request-path enforcement does not read the registration surface (for example claims-carried token topologies), the host accepts stale or missing administration metadata, and registration failures raise alerts and are repaired. In every topology, `Warn` means startup no longer proves that the module keyspace was persisted. The registrar runs once during startup; `Warn` does not create eventual consistency by itself, so the host needs a restart, retry, or reconciliation path.

Hosted services start sequentially in dependency-injection registration order unless the host opts into **HostOptions.ServicesStartConcurrently**. In embedded identity topologies where the sink requires a provisioned client row, register the client-provisioning hosted service before `AddPermissionModuleAutoRegistration()`; otherwise the registrar correctly fails closed because provisioning has not run. Do not combine this ordering dependency with concurrent hosted-service startup. A stronger host-owned alternative is an ensure-then-register sink that provisions or verifies the client row inside `RegisterAsync` with its own idempotent transaction boundary, removing the hosted-service ordering dependency entirely.

Client-aware sinks implement the context overload. The legacy module-list member remains part of the interface for binary compatibility; implement it by rejecting client-scoped rows and delegating empty-namespace rows to the context overload:

```csharp
public sealed class ReportPermissionModuleSink : IPermissionModuleRegistrationSink
{
    public Task RegisterAsync(
        IReadOnlyList<DiscoveredPermissionModule> modules,
        CancellationToken cancellationToken = default)
    {
        if (modules.Any(module => module.ClientCode.Length != 0))
            throw new InvalidOperationException("Client-scoped modules require the context registration overload.");
        return RegisterAsync(new PermissionModuleRegistrationContext { Modules = modules }, cancellationToken);
    }

    public Task RegisterAsync(
        PermissionModuleRegistrationContext context,
        CancellationToken cancellationToken = default)
    {
        // Persist context.Modules in the context.ClientCode namespace.
        return Task.CompletedTask;
    }
}
```

A legacy-only sink that does not override the context overload can still receive empty-client batches through the default interface adapter. Client-scoped batches fail closed for that sink; this prevents an old implementation from silently writing client-specific modules into the wrong namespace.

All-sink fan-out is not transactional: a failing sink does not roll back writes already performed by another sink. If multiple writes are one logical operation, encapsulate them in a single host-owned composite sink with the required transaction boundary.

The persistence transaction, idempotence rule, module-row ownership, and meaning of the empty client namespace remain host responsibilities. Provider-declared modules stay in the empty namespace even when client-specific rows for the same module key are discovered; the sink owns merge/fan-out semantics. A sink that replaces rather than upserts module rows must account for the client-scoped batching contract.

`AddPubSoftPermissionDefinitionStartupCheck()` resolves `PermissionDefinitionRegistry` once inside a startup scope. Use it when no other startup path already constructs the registry; duplicate or invalid definitions then abort host startup instead of surfacing on first use.

## Descriptor Export and Attestation

The permission surface leaves the host through two channels that share one wire contract (format v1):

- **push** — the auto-registrar batches discovered modules into host-implemented sinks at startup;
- **pull** — the descriptor endpoint exports the same surface as a content-hashed document for control-plane import and curation pipelines.

```csharp
services.AddPermissionModuleDiscovery();
services.Configure<PermissionModuleDescriptorOptions>(o => o.ServiceName = "demo-app");

app.MapPubSoftPermissionModuleDescriptor(
        "/api/permission-modules/descriptor",
        o => o.ServiceName = "demo-app")
    .RequireAuthorization("ops");
```

`GET` on the mapped pattern answers the document: `formatVersion`/`service`/`generatedAt`/`contentHash`/`modules` as bare camelCase JSON. Entries whose discovered client code is empty resolve to the configured service name, so the wire never carries the internal empty-namespace sentinel. `contentHash` is `sha256:<lowercase hex>` over the canonical serialization of the module set — ordering-independent, treating null and empty collections as equivalent. `PermissionModuleDescriptorCanonicalizer` is the single canonicalizer both producer and consumer must share; reimplementing the canonical form on either side makes hashes silently never match. The canonical byte shape is itself a compatibility contract, pinned by a cross-implementation reference vector in the test suite.

The hash is the attestation anchor that closes across both channels. Every push registration batch carries the same value on `PermissionModuleRegistrationContext.ContentHash`, computed over the identical canonical projection — a control plane can therefore compare push-attested content against curated imports, and a mismatch is drift. Attestation degrades honestly rather than guessing: when modules need client-code resolution but no service name is configured, the hash cannot be canonical, so registration proceeds unattested (`ContentHash = null`) with a startup warning instead of binding provenance to a fabricated identity.

The endpoint is anonymous at the routing layer and the package never presumes a permission model — attach authorization through the returned convention builder. The document is low-sensitivity metadata but still a reconnaissance surface; do not expose it unauthenticated in production. Mapping fails closed at startup when `ServiceName` is missing or `AddPermissionModuleDiscovery` was never registered. The scan itself is controller-metadata based, so the endpoint requires MVC controller infrastructure.

The control-plane side — import validation, diff/extra reporting, curation membership, provenance event storage — is deliberately not part of this package: registry governance is a business responsibility. What this package guarantees is that both export channels produce byte-identical canonical content, so any control plane built on the contract can trust the hash as a cross-channel anchor.

## Opt-In Minimal API Enforcement

Register the trusted subject accessor and host-owned grant/context services, then apply `AddPubSoftPermissionAuthorization()` to a route handler or route group. Only endpoints with `RequirePermissionAttribute`, `RequireCustomPermissionAttribute`, or `RequireExtPermissionAttribute` metadata are evaluated:

```csharp
app.MapGet("/api/users", ListUsers)
    .WithMetadata(new RequirePermissionAttribute("users", PermissionFlags.Query))
    .AddPubSoftPermissionAuthorization();
```

The filter returns 401 if no subject resolves from the configured trusted issuer, 403 if the resolved tenant does not exactly match `ITenantContext.TenantId`, and 403 if any declared requirement is not granted. On success it continues to the handler. Endpoints without permission metadata continue unchanged. `PermissionExemptAttribute` and `IAllowAnonymous` take precedence over requirement metadata in both the endpoint filter and the MVC filter — an exempt endpoint passes without permission checks even if requirement attributes are also present. Endpoints without any requirement metadata continue unchanged. Authentication middleware, tenant selection/authorization, permission definitions, and grant provider registration remain host responsibilities.

## Explicit Grant Evaluation

Implement `IPermissionGrantProvider` to return the subject's effective grants for the exact subject and tenant scope. Role membership, grant aggregation, and storage remain in that provider:

```csharp
var evaluator = new PermissionAuthorizationService(catalog, grantProvider);
bool allowed = await evaluator.IsGrantedAsync(
    subjectId: 42,
    tenantId: 7,
    moduleKey: "users",
    requiredFlags: PermissionFlags.Query,
    cancellationToken);
```

`PermissionGrant` snapshots one module's standard flags, extension bitmask, and custom permission names. `IsGrantedAsync`, `IsCustomPermissionGrantedAsync`, and `IsExtensionPermissionGrantedAsync` all require a known module/permission declaration and explicit matching grants. Grants are merged only for the exact client, module, and exact nullable tenant scope; host grants do not flow into tenant scope, nor tenant grants into host scope. Standard requirements require every requested bit. Custom names compare ordinally; extension requirements require every requested bit to be declared and granted. Invalid subject/tenant IDs and unknown or undeclared permissions return `false`; provider exceptions propagate and are never treated as an allow.

There is no implicit administrator bypass. The provider must return effective grants according to the host's explicit role/subject assignment rules; callers must pass a subject and tenant scope established by a trusted authentication/tenant boundary.

## Derived Requirements

`PermissionRequirementDeriver` can map HTTP methods and POST action-name words to a `PermissionFlags` value, and can resolve a module from an explicit key, a longest route-prefix map, or a unique controller-name suffix. These are catalog conveniences with heuristic inputs. Pin module keys and requirements explicitly where the application needs stable semantics; do not rely on name derivation as a security boundary.

Permission grant persistence/replacement transactions, role membership, anonymous endpoint behavior, and policy precedence remain host decisions. The evaluator has no admin bypass and does not decide tenant-switch authorization. The Minimal API filter enforces only explicit permission metadata and does not infer requirements from routes or controllers.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.AspNetCore.Builder`: `PermissionModuleDescriptorEndpointRouteBuilderExtensions`
- `Microsoft.Extensions.DependencyInjection`: `PermissionDefinitionStartupCheckExtensions` `PermissionModuleDiscoveryExtensions`
- `PubSoft.Authorization`: `AutoPermissionOptions` `DiscoveredPermissionModule` `IPermissionDefinitionProvider` `IPermissionGrantProvider` `IPermissionModuleProvider` `IPermissionModuleRegistrationSink` `PermissionAuthorizationService` `PermissionDefinition` `PermissionDefinitionRegistry` `PermissionExemptAttribute` `PermissionFlags` `PermissionGrant` `PermissionModuleAttribute` `PermissionModuleAutoRegistrar` `PermissionModuleAutoRegistrationOptions` `PermissionModuleDescriptorCanonicalizer` `PermissionModuleDescriptorDocument` `PermissionModuleDescriptorEndpointOptions` `PermissionModuleDescriptorEntry` `PermissionModuleDescriptorOptions` `PermissionModuleDescriptorProjection` `PermissionModuleDiscovery` `PermissionModuleDiscoveryOptions` `PermissionModuleRegistrationContext` `PermissionModuleRegistrationFailureMode` `PermissionModuleRegistrationSinkResolution` `PermissionModuleRegistry` `PermissionRequirementDeriver` `RequireCustomPermissionAttribute` `RequireExtPermissionAttribute` `RequirePermissionAttribute`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftPermissionDefinitionStartupCheck` |
| `MapPubSoftPermissionModuleDescriptor` |

**(options & records)**

`ApiPaths`, `AvailableFlags`, `ClientCode`, `ClientCodeResolver`, `ContentHash`, `CustomPermissions`, `CustomPermissionsExtractor`, `Description`, `DisplayName`, `EnforceDerived`, `ExtFlag`, `FailureMode`, `Flags`, `FormatVersion`, `FrontendRoutes`, `GeneratedAt`, `IsExtPermission`, `ModuleKey`, `ModuleKeyResolver`, `Modules`, `PinAvailableFlagsResolver`, `PinDescriptionResolver`, `PinDisplayNameResolver`, `PinSortOrderResolver`, `Service`, `ServiceName`, `SinkResolution`, `SortOrder`

<!-- pubsoft:api-surface:end -->

