---
purpose: Client capability matrix primitives - fail-closed per-client action/dimension authorization for machine-facing surfaces.
audience: integrating host developers, reviewers
owner: PubSoft maintainers
last-reviewed: 2026-12-26
---

# PubSoft.ClientCapabilities

Fail-closed client capability matrix: credentials (who the caller is) live in the issuer's client registry; capabilities (what the caller may do) live in the target domain — authentication centralized, authorization decentralized.

> Doc pair required: this file (en) + `README.zh-CN.md` (zh-CN, same section order).

## Scope and Guarantees

This package answers one question: **may the caller application identified by a client code perform this action (optionally narrowed by resource dimensions) in this domain?** It exists because machine tokens must carry pure identity, not authorization semantics — a token whose claims self-declare permissions makes the signing key both the identity root and the omnipotent authorization root, and the target domain can never narrow what another team's application may do to it.

Enforced semantics, in evaluation order — the first denial wins:

1. **No registered grant denies** — whitelists are explicit; zero-seed is the correct migration posture.
2. **A disabled grant denies** — kill-switch without deleting the registration.
3. **An empty action list denies everything** — the zero-seed discipline is structural, not procedural.
4. **An unlisted action denies** — matching is ordinal; the action vocabulary (`wallet.consume`, `pay.refund`) is a contract, and the entry `*` admits any action as the conscious platform-aggregator posture, never a default.
5. **Configured dimensions narrow resources** — a dimension absent from the grant is unconstrained; a dimension present with an empty list denies everything (fail-closed); a configured dimension the request supplies no value for denies (the caller cannot prove it is in scope); `*` admits any value for that dimension.

**Cache discipline is built in, not documented as homework**: grant snapshots — including negative results — cache for 60 seconds by default, and write paths invalidate the affected client's entry on mutation. Matrix changes propagate within minutes because long caching dulls the security response. The cache is an optimization, never part of the trust chain: a cache outage falls through to the store at unchanged security posture. **Multi-replica deployments require a shared distributed cache lane.** Write-path invalidation travels through the registered `ICache`: with a shared backing store every replica observes the removal, while independent per-instance memory caches each keep their own snapshot until expiry — revocation degrades from seconds to the full cache lifetime with no operational signal. Memory-cache lanes are single-instance topologies only. Even on a shared cache invalidation is best-effort — a failed removal lapses within the lifetime and is logged as a warning — so treat revocation as a seconds-scale propagation semantic bounded by the cache lifetime, never an instantaneous one.

**Denials carry structured evidence** — which client, which action, why — because the debugging cost of a money-moving gate must be paid down at design time.

This package is the technology-agnostic core: contracts, pure evaluation, and the cache-wrapping evaluator. ASP.NET Core enforcement lives in `PubSoft.ClientCapabilities.AspNetCore`; EF Core persistence in `PubSoft.ClientCapabilities.EntityFrameworkCore`.

## Setup

```csharp
services.AddPubSoftMemoryCache();                                  // or the Redis cache
services.AddPubSoftEfCoreClientCapabilityStore<MyDbContext>();     // storage provider
services.AddPubSoftClientCapabilities();                           // evaluator + cache discipline

// service-level evaluation - the shape dimension-rich checks always take,
// because dimension values live in request DTOs and domain ownership relationships:
var decision = await evaluator.CheckAsync(clientCode, "wallet.refund",
    new Dictionary<string, string?> { ["merchant"] = merchantId.ToString() });
if (!decision.IsAllowed)
    return Deny(decision.Denial!.Reason);   // evidence text is operator diagnostics, not end-user copy
```

## Options

| Option | Default | Meaning |
|---|---|---|
| `ClientCapabilityOptions.CacheLifetime` | 60s | Grant snapshot cache lifetime. Matrix changes propagate within minutes by design — do not raise without an explicit operational reason. |
| `ClientCapabilityOptions.CacheKeyPrefix` | `pubsoft:client-capabilities:` | Cache key prefix shared with write-path invalidation. |

`ClientCapabilityGrant` fields: `ClientCode` (association key, never credentials), `IsEnabled`, `Actions` (ordinal vocabulary, `*` wildcard), `Dimensions` (named allow-lists, absent = unconstrained), `Remark`.

## Residual Host Responsibilities

- **Grant registration is zero-seed by design** — pre-seed rows for every legitimate caller before enabling enforcement; a missing row is an architecture decision point, not a default.
- **Matrix rows are architecture dependency declarations** — registering `support-service → wallet.refund` declares a cross-service dependency; treat the registry as the governance surface it is.
- **Dimension value extraction is domain logic** — the evaluator consumes explicit values; extracting merchant ids from DTOs, routes, or ownership relationships is the host's service-layer code. The `own`-style ownership semantics (caller may touch only resources it owns) are domain logic this package deliberately does not model.
- **Caller identity authenticity** — the matrix trusts the client code it is handed; establishing that identity authentically (JWT claims, Edge envelope verification) is the authentication layer's job.
- **Store implementation** — the contract is storage-agnostic; use the EF provider or implement `IClientCapabilityGrantStore` over your own persistence.
- **Multi-tenancy** — grants key on client code alone. Tenant-scoped capability matrices are a future evolution if adoption proves the need.
- **Cache-failure operations** — a cache outage is correct but slow: evaluation falls through to the store at unchanged security posture, yet every evaluation pays the cache client's failure cost (connection-timeout-scale latency per request on a dead Redis). Alert on the rate of `cache failed ... evaluating against the store directly` warnings — not on a latency inflection, which arrives late and undifferentiated.

## Adoption and Operations Patterns

### Migrating bit-flag permission estates with exact parity

Estates where machine-facing authorization rode a module × bit-flag permission vocabulary (flag bits on module keys, `RequirePermission`-style enforcement) can migrate without behavioral change:

1. **Translate mechanically** — each bit becomes one action vocabulary entry `{moduleKey}.{flagName}` (`inventory.query`, `inventory.modify`). An endpoint that required flags `Query|Create` on module `inventory` now requires the actions `inventory.query` and `inventory.create` together: admit only when every required action is granted.
2. **Explode existing grant rows** — expand each stored flag byte into the corresponding action list when seeding matrix rows. The seed is behaviorally identical by construction: no endpoint changes, no caller-visible difference.
3. **Verify parity before cutover** — run the translation side-by-side against the legacy gate on a probe matrix (granted/denied per bit combination) before deleting the legacy path.
4. **Dimension depth is out of scope for the bridge** — bit-flag estates encode action-level grants; ownership-style resource narrowing stays service-layer evaluation either way.

Do not reinvent the translation per estate — the design space is mechanical, and divergent inventions are semantic drift.

### Management-surface CRUD invariants

The management API is host-owned (see Residual Host Responsibilities), but its shape is not free design space — adopters converged on six invariants:

1. **Route convention** — `api/{domain}/client-capabilities`; one uniform governance location per domain.
2. **No invented verbs** — list / get / upsert / enable / disable / delete is the complete shape.
3. **Self-governance deadlock prevention** — machine-track callers must never administer the matrix. A management surface that accepts machine credentials is a self-issuing authorization root: any machine could grant itself capabilities. Gate the management surface on the user plane and exclude machine callers explicitly.
4. **Write-side pre-validation** — reject malformed configuration at write time (empty client codes, blank actions, oversize payloads); a gate discovering them at request time fails the wrong caller at the wrong moment.
5. **Know the propagation semantics** — write-path invalidation reaches every instance sharing the same distributed cache; per-instance memory caches invalidate locally only, and rows converge within the configured TTL. Operators must know which posture they run before the first emergency disable.
6. **Lifecycle verification as a go-live gate** — upsert → enforcement admits and denies correctly → disable → enforcement flips → delete, verified live against the running host, not unit-tested into false comfort.

## Public API surface

Generated from the package public API surface — regenerate via the DocsTool sync.

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftClientCapabilities` |

**(options & records)**

`Action`, `Actions`, `CacheKeyPrefix`, `CacheLifetime`, `ClientCode`, `Denial`, `Dimensions`, `IsAllowed`, `IsEnabled`, `Reason`, `Remark`

<!-- pubsoft:api-surface:end -->

