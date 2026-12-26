---
purpose: package-level hosting guide for PubSoft.Core
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Core

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/core/PubSoft.Core/README.zh-CN.md)


`PubSoft.Core` contains framework-neutral value types and helpers for common application code. It does not define HTTP response handling, persistence, or business-specific validation policy.

## API Stability

Every public type in this package carries `[ApiLevel]` metadata. The `Stable` island covers the response/result envelopes, ID-generation contract and default Snowflake implementation, allow-list gate primitives, bounded-jitter/cost metadata, registration-metadata attributes, and `DomainException`; these surfaces may evolve additively but not break within the major version. `Guard`, `Money`, `Gender`, and the specification types remain `Preview` while their shape and ownership boundaries converge. `PUBSOFT067` mechanically prevents a stable type here from exposing a less-stable or unrated PubSoft type in its public signature.

## Result Values

Use `Result<T>` when an operation returns an expected failure as data rather than throwing for it:

```csharp
Result<int> parsed = int.TryParse(input, out var value)
    ? Result<int>.Ok(value)
    : Result<int>.Fail("invalid_number", "The value is not an integer.");

Result<string> label = parsed.Map(number => $"Item {number}");
```

`Map` and `Bind` propagate an existing error and reject a null selector. Exceptions thrown by a selector are not converted into failures. Accessing `Value` on a failed result throws `InvalidOperationException`; inspect `IsOk` or use `Unwrap` when a fallback is appropriate. Error codes and messages are caller-defined and are not automatically localized or sanitized.

## Money

`Money` stores a signed `long` count of minor units (`Fen`), avoiding binary floating-point arithmetic:

```csharp
var amount = Money.FromYuan(12.34m);
Money fee = amount.AllocatePercent(2.5m);
decimal yuan = amount.ToYuan();
```

`FromYuan` and `AllocatePercent` round midpoint values away from zero. `AllocateBps` truncates fractional minor units toward zero and does not validate a business-specific basis-point range. Addition, subtraction, unary negation, and integer multiplication are checked and throw `OverflowException` rather than wrapping. Currency identity and allocation remainder policies are outside this type.

## Guards and Specifications

`Guard` provides small throwing checks. `NotEmpty` rejects null, empty, or whitespace-only strings but returns the original string without trimming. `Phone` only checks that a value contains at most 16 digits; it does not validate a country-specific phone format. Failed checks throw `DomainException`.

Derive `Specification<T>` to collect criteria, includes, ordering, grouping, and optional paging for a repository or query adapter. `ApplyPaging` rejects negative skip/take before changing the paging state; zero is valid. The specification records expressions but does not execute or translate them. The consuming adapter owns provider translation and query limits.

## Allow-List Gates

`IpAllowList` matches IPs against single-address and CIDR entries (`new IpAllowList(["203.0.113.10", "198.51.100.0/24"])` — TEST-NET examples); IPv4-mapped IPv6 is normalized, malformed entries throw at construction. `JsonAllowList` matches strings ordinally against a JSON array column (`["app-1","app-2"]`) — the storage shape registries already use; malformed JSON throws. Both take an explicit `GateEmptyPolicy` (`Allow`/`Deny`, default deny) — empty-list semantics are never implicit, because precedent deployments disagree: a credential allow-list historically meant "empty = allow all" for compatibility, while channel policies mean "empty = all denied". `GateResult` carries one gate's outcome (`Allowed` + denial `Reason`) for serial pipelines where the first denial wins.

## IDs and Response Shapes

`SnowflakeIdGenerator` generates JavaScript-safe 53-bit IDs using a 2024-01-01 UTC epoch, a 5-bit worker ID (0–31), and a 7-bit per-millisecond sequence. Inject a `TimeProvider` for deterministic tests. The clock must not move backwards, and the timestamp must remain within the generator's supported window. Assign worker IDs uniquely to concurrently active generators sharing an ID space; the generator's lock only coordinates calls on that one instance. Exhausting all 128 sequence values in the final supported millisecond throws instead of wrapping.

DI registration goes through `AddPubSoftIdGenerator` (`PubSoft.DependencyInjection`): `services.AddPubSoftIdGenerator(workerId)` registers a shared `SnowflakeIdGenerator` as `IIdGenerator` with eager 0–31 range validation, `services.AddPubSoftIdGenerator(o => o.WorkerId = …)` takes options, and `services.AddPubSoftIdGenerator(configuration)` binds `PubSoft:IdGenerator:WorkerId` and fails closed when the key is missing — a worker id is never guessed, because two replicas sharing one collide silently under load. Hosts that replace Snowflake entirely register their own `IIdGenerator` instead (TryAdd yields).

`ApiResponse<T>` and `ApiResponse` are mutable response-shape DTOs: code `0` represents success, and `Fail` rejects code `0`. They do not set HTTP status codes, define a global error-code registry, or enforce serialization conventions. `PagedResultDto<T>` carries a mutable item list and total count without imposing paging semantics.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `PubSoft.Core`: `ApiLevelAttribute` `ApiResponse` `ApiResponse<T>` `ApiStability` `BoundedCostAttribute` `BoundedJitter` `DomainException` `GateEmptyPolicy` `GateResult` `Gender` `Guard` `IIdGenerator` `ISpecification<T>` `IpAllowList` `JsonAllowList` `Money` `PagedResultDto<T>` `Result<T>` `ResultError` `SnowflakeIdGenerator` `Specification<T>` `RegistersServicesAttribute` `RequiresServicesAttribute`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**(options & records)**

`Allowed`, `Criteria`, `GroupBy`, `HelpLink`, `HResult`, `IsPagingEnabled`, `Items`, `Message`, `OrderBy`, `OrderByDescending`, `Reason`, `ScheduledStable`, `Source`, `StatusCode`, `TotalCount`, `TraceId`

<!-- pubsoft:api-surface:end -->

