# Changelog

All notable changes to PubSoft packages. Format follows [Keep a Changelog](https://keepachangelog.com/);
versioning follows semver during the 0.x alpha line — breaking changes are called out explicitly.

## [0.1.0-alpha.35] — 2027-01-01

### Breaking
- **External-login bindings are app-scoped.** `IdentityUserLogin` carries typed `AppId`/`UnionId`; the EF mapping replaces the `(TenantId, LoginProvider, ProviderKey)` unique index with `(TenantId, LoginProvider, AppId, ProviderKey)` and adds a `(TenantId, LoginProvider, UnionId)` correlation index. Existing tables require a host-owned migration using the empty-string `AppId` legacy/unknown sentinel; provider keys remain app-scoped openids and union ids are correlation keys only.
- **Edge sessions are bound to their issuing client.** `EdgeSession` persists typed `ClientId`/`AppId`; presenting a sessionKey under another envelope clientId now fails with `edge.session-client-mismatch`. Sessions serialized before these fields existed will need re-login after upgrade.
- **Audit operation metadata requires a host-owned audit schema migration.** `AuditLogRecord` gains nullable `EntryPoint`/`OperationName`/`CorrelationId` columns plus operation/correlation indexes; EF includes mapped columns in every insert, so migrate `PubSoftAuditLogs` before deploying the upgraded sink. HTTP auditing also keeps W3C `TraceId` distinct from the framework request correlation id; consumers that relied on the old `TraceId` fallback for non-W3C request ids must query `CorrelationId` instead.
- **Outbox controlled requeue requires a host-owned outbox schema migration.** `OutboxMessage` gains `RequeueCount`, `LastRequeuedAt`, and `LastRequeueReason`; existing `PubSoftOutboxMessages` tables must gain those columns before the upgraded provider is deployed.

### Security
- **OAuth credential transport is hardened and bounded.** Credential-bearing query values are encoded per parameter, typed provider clients remove the default URI-logging pipeline, GitHub userinfo uses a bearer header, token POSTs declare JSON affinity, and process-wide WeChat/WeCom token caches are bounded at 256 distinct application keys. Vendor-required query credential flows remain explicitly documented as secret-bearing transport surfaces.
- **EF subject-revocation epochs converge under concurrent forward writes.** The alpha.34 EF store could mistake a newly inserted lower-epoch row for an ahead-or-equal row and lose a racing later revocation epoch; monotone epoch writes now actually match the documented contract.

### Added
- **Edge client-policy topology.** `EdgeClientPolicy` and `IEdgeClientPolicyProvider` separate client registration, allowed credential scheme sets, signing material, and lifecycle state. Public clients can be `[none, session]` without a secret; trusted clients can be `[hmac]` with secret material. Effective admission is the intersection of client policy and handler declaration, and MD5 remains doubly explicit.
- **Remote client-policy fetch path.** `RemoteEdgeSignKeyOptions.FetchClientPolicies` is the target-shape registry bundle while legacy `FetchKeys` remains operational for migration; the provider adapts legacy single-pin entries, rejects invalid bundles into the last-good-pool posture, and redacts signing material in diagnostics.
- **Explicit unknown-client migration mode.** `EdgeGatewayOptions.UnknownClientBehavior` defaults to `LegacyOpen` for alpha compatibility and can be switched to `Reject` after client inventory; MD5 is never opened by the legacy mode.
- **Server-authoritative login application exposure.** `EdgeContext.AppId` exposes the appId stored in the session so payment/channel flows do not trust caller-supplied appIds or reverse-parse session keys.
- **Entrypoint-agnostic audit operation execution.** `AuditOperationExecutor` owns initialization, failure marking, exactly-once finalization, and pre-ack snapshot writes for message/job/CLI units of work, with an explicit best-effort/fail-operation sink policy. Because executor use is an explicit opt-in, operation metadata is evidence by default (`AlwaysEmitOperationAudit` can restore evidence-free-success suppression for high-volume operations). `AuditRequestContext`, EF persistence, query filters, and the ASP.NET audit projection now carry first-class `EntryPoint`/`OperationName`/`CorrelationId` metadata instead of overloading HTTP fields.
- **Consumed-message context and inbox health primitives.** Built-in AMQP/MQTT subscribers have context-handler overloads exposing durable message id, aggregate key, correlation id, event type, and payload while keeping tenant trust host-owned. `InboxConsumerStatusTracker` records low-cardinality process-local consumer outcomes, and the EF provider exposes durable per-tenant inbox watermarks.
- **Outbox dead-letter operator surface.** `IOutboxDeadLetterOperations` provides metadata-first dead-letter pages, backlog counts, separate payload inspection, and controlled single-row requeue with a mandatory operator reason and an atomic DeadLetter-to-Pending transition. Operator authorization and business audit remain host-owned.
- **Machine-token key migration runbook.** The symmetric-key encoding matrix, rollout order, and public golden vectors are documented for shared HS256 machine-token deployments; no dual-decode or Base64-looking heuristic is introduced.
- **First-class API-level metadata on `PubSoft.Core`.** Public types now carry Stable/Preview/Experimental annotations, and PUBSOFT067 enforces the tier algebra so stable types cannot expose unrated or less-stable PubSoft types.

### Changed
- **Explicitly disabled audit scopes are inert after lifecycle validation.** Once initialized, an `Enabled = false` scope treats capture/failure mutators as no-ops and finalizes to null; uninitialized or finalized misuse still fails fast. Auditing can now be deliberately disabled without turning instrumentation calls into operation failures.
- **Behavioral breaking change: outbox worker tenant isolation no longer depends on model discovery order.** Claim, completion, and failure transitions explicitly restrict rows to the current tenant partition; host scope does not claim tenant rows and tenant scope does not claim host or foreign rows. Worker topology is therefore deployment-critical (single ambient scope without a provider; catalog enumeration excludes the host partition by default), and the worker now logs that topology once at startup.

### Fixed
- **Package README contract examples are repaired.** OAuth provider contract snippets now match the compiled public API, package API-surface blocks are generated from the authoritative shipped ledgers, and localized READMEs link to the canonical block instead of copying a second generated truth.
- **In-memory coordination metadata is cardinality-bounded.** `MemoryCache` bounds in-flight factory writeback coordination at 512 entries, `MachineTokenProvider` bounds cached tokens at 1024 distinct credential keys, and `LoadBalancer` bounds tracked hosts at 1024. Cache reads and token issuance remain available at saturation; a new distinct load-balancer host at capacity now fails closed instead of growing memory without bound.
- **MQTT outbox correlation metadata is propagated.** `MqttOutboxDispatcher` now emits the shared `x-outbox-correlation-id` transport metadata, closing the contract gap with AMQP and with the correlation contract documented by the outbox package.

### Build
- **Release artifact immutability gates.** Release tags must match both `PubSoftVersion` and the tagged commit; packing pins deterministic timestamps and CI-normalized source paths; consumer smoke can verify the exact prepacked artifacts that will be published; NuGet pushes preflight remote flat-container NuGet content hashes and abort the whole wave on same-version different-content instead of trusting `409`/skip-duplicate semantics.
- **Alpha-based internal dev versions.** `pack-dev.sh` now creates `<last-released-alpha>.dev...` versions with commit/run/random entropy, keeping internal waves below the next alpha in SemVer order; bare `0.1.0-dev.*` versions are outside the supported lineage.
- **Post-release version-slot mechanization.** `post-release.sh` rotates API ledgers, bumps the validation baseline, and moves the root version to the next prerelease slot so main cannot silently repack the just-published version.

## [0.1.0-alpha.34] — 2026-12-26

### Breaking
- **Symmetric key configuration encoding unified across signing and validation** — `JwtSigning.ResolveSymmetricKeyBytes` defines one contract: `base64:` prefix decodes to key material, bare values are raw UTF-8 key text. Machine-token signing adopts it (previously Base64-only — breaking for encoded values, now needing the prefix), bearer validation adopts it (bare semantics unchanged — additive). One logical shared secret now passes through both sides unchanged.
- **AMQP outbox `Mandatory` default flipped to false.** Outbox events are pub-sub broadcasts where zero subscribers is normal; the previous default produced futile retry death loops and dead-letter noise for exactly that normal state. Direct-routing topologies must now opt in explicitly — audit before upgrading.

### Security
- **Subject revocation epochs: first-class session revocation across all bearer paths.** `ISubjectRevocationEpochStore` (memory/Redis/EF implementations) records a revocation instant per subject key; the new `CheckRevocationEpoch` option rejects tokens whose `iat` is at or before the epoch while post-epoch re-login passes — the password-change/disable/logout-everywhere semantic that permanent-ban subject denylist entries can never express. Monotone writes make backwards epochs a no-op; concurrent forward writes converge on the later epoch. Epoch checks never fail open: a token without a parseable `iat` is rejected whenever an epoch exists for its subject.
- **Minted tokens now carry `iat` as an RFC 7519 NumericDate** — `JwtSigning.CreateAccessToken` owns the issuance-time claim and rejects caller-supplied `iat`, because caller-controlled issuance time would rewrite revocation ordering.
- **Dual JWT preserves exact wire claim names and no longer infers dialect aliases.** Inbound remapping is disabled on both dual schemes, closing the silent mismatch where standard `role` tokens never satisfied `IsInRole` while `sub`/tenant claims were rewritten to long .NET URIs. Role authorization can newly start matching after upgrade — audit issuer claim emission and `[Authorize(Roles=...)]` usage before deploying; subject/tenant resolution must be configured against exact wire claim names. `roles`/`unique_name`/long-URI claims are preserved as data, never treated as aliases.
- **Dual JWT local issuer/audience fail at registration when missing or malformed** — a misconfigured host no longer boots "healthy" while rejecting every local token at runtime; the silent-401 accident class now surfaces as a startup exception.
- **Shared symmetric key `kid` pinning for Dual JWT** via `Jwt:SymmetricKeyId` — mismatched-kid tokens are rejected even with a valid signature when pinned; the unpinned legacy posture is unchanged but now stated loudly through a `jwt-local-symmetric-key-id` startup warning.

### Added
- **Client capability matrix (`PubSoft.ClientCapabilities` family)** — fail-closed per-client action/dimension authorization for machine-facing surfaces: evaluator with built-in cache discipline (60s snapshots, negative caching, write-path invalidation), ASP.NET Core enforcement in MVC filter and minimal-API forms with configurable caller identity resolution and machine-track posture, EF Core persistence with host-migrated table and write-time validation.
- **Permission module descriptor export and attestation** — format v1 wire contract with shared canonical content hash: `MapPubSoftPermissionModuleDescriptor` exports the document for control-plane import/curation, and push registration carries the same hash on `PermissionModuleRegistrationContext.ContentHash` so drift between attested and curated content is mechanically detectable.
- **Per-scheme `NameClaimType`/`RoleClaimType` for Dual JWT** (`Jwt:` and `AuthServer:` sections, defaults `name`/`role`, empty values fail registration) — issuers emitting application roles under `roles` opt in explicitly instead of relying on dialect guessing.
- **Per-scheme token revocation for Dual JWT** via `Jwt:CheckDenylist`/`AuthServer:CheckDenylist` — validated tokens are hash-checked against `ITokenDenylist` per request, closing the revoked-but-unexpired window; fail-closed at registration and per request.
- **Revocation key derivation for all bearer `CheckDenylist` paths** — `DenylistCheckJti` (per-issuance) and `DenylistSubjectClaimType`/`DenylistSubjectKeyPrefix` (whole-subject, covering tokens minted after the denial entry); hand-rolled `OnTokenValidated` revocation wrappers can be deleted in favor of first-class configuration.
- **New package `PubSoft.Auditing.AspNetCore`: audit query endpoints** — strict-parsing tenant-fail-closed list/detail minimal APIs over EF audit persistence, sensitive-payload suppression by default, static per-endpoint cross-tenant posture, host-owned authorization via endpoint conventions; plus `AuditLogQueryService.GetAsync` detail fetch and `AddPubSoftAuditQuery` read-side registration in the EF package.
- **Alias-aware `IIdGenerator` assembly for auditing and outbox** — `AddPubSoftEfCoreAuditPersistence`/`AddPubSoftOutbox` now reuse a host-registered concrete `SnowflakeIdGenerator` as the interface implementation automatically (never created, never a guessed worker id); an explicit interface registration always wins, and when nothing is registered resolution fails with assembly guidance pointing at `AddPubSoftIdGenerator` instead of a bare DI error. Eliminates the hand-copied same-instance bridge every host used to wire.
- **Configuration-driven token credential registration** — `AddPubSoftTokens(configuration)` binds credentials and handler defaults in one line (`{section}:Credentials:{key}` + `{section}:Handler`), replacing the hand-constructed credential literals every host copies; zero credentials, a dangling default key, or a malformed explicit value fail closed at assembly time, binding uses explicit reads so the package stays AOT-safe, and there is no fallback semantics — self-signed migration posture remains an explicit host choice.

### Changed
- **Dependency wave merged into the release (dependabot PRs #33-#42):** the OpenTelemetry family raised to 1.22.0 (core, hosting extensions, OTLP exporter, AspNetCore/Http instrumentation — the surface `PubSoft.Monitoring.OpenTelemetry` assembles); `Microsoft.IdentityModel.Tokens`/`System.IdentityModel.Tokens.Jwt` raised to 8.26.0 in lockstep — the pair shares internal contracts and carries the bearer validation paths; `StackExchange.Redis` to 3.6.0 and `RabbitMQ.Client` to 7.3.1. Consumers restore the raised floors transitively.

## [0.1.0-alpha.33] — 2026-12-24

### Breaking
- **Registration and pipeline extensions moved into consumer-implicit namespaces** (`Microsoft.Extensions.DependencyInjection` / `Microsoft.AspNetCore.Builder`): composition roots now need zero PubSoft usings — migration direction is deletion, not addition.
- **Capability packages rehomed their EF-backed implementations.** Audit persistence moves to the new `PubSoft.Auditing.EntityFrameworkCore`; EF-backed permission/role-scope/refresh-token-family/denylist stores move to the new `PubSoft.Security.EntityFrameworkCore`; EF outbox persistence completes its split into `PubSoft.Messaging.Outbox.EntityFrameworkCore`; `PubSoft.EntityFrameworkCore` itself slims down to provider-neutral primitives. Affected hosts add the corresponding package references.
- **OAuth provider types completed their move into the package-name namespace** — replace `using PubSoft.OAuth;` with `using PubSoft.Authentication.OAuthProviders;`. Registration-requirement attributes likewise flattened from `PubSoft.Registration` into `PubSoft.Core`.
- Detailed per-type migration guidance lives in `docs/upgrade-notes.md` (unreleased sections); every moved type is CP0001-recorded in the owning package's suppression ledger.

### Security
- **Behavioral tightening: raw forwarding headers no longer influence client-IP partitioning.** `IpNormalizer.GetRemoteIp` and gateway rate-limit partitions now use only the canonical, proxy-processed `Connection.RemoteIpAddress`; spoofed `X-Forwarded-For`/`X-Real-IP` values cannot mint fresh per-IP buckets. Hosts must process forwarding headers through trusted-proxy middleware before IP consumers.
- **Behavioral tightening: generic OAuth success requires a non-empty provider identity.** Code exchange and user-info results fail closed when an access token exists but the provider returns no `OpenId`; non-2xx provider JSON responses are never parsed as identity payloads.
- **Scheduled HTTP egress blocks well-known NAT64 destinations.** `64:ff9b::/96` is treated as non-public transition space, closing the IPv4-in-NAT64 SSRF bypass path.
- **Framework exception details are no longer echoed to clients.** `GlobalExceptionHandler` preserves intentionally user-safe `DomainException.Message`, but argument/invalid-operation/key-not-found/custom-mapped exceptions now return generic category messages; malformed Edge envelopes no longer echo `JsonException` parser details.
- **Client-assertion extra claims no longer become machine-principal attributes.** The built-in verifier ignores self-asserted additional claims, and scalar JWT validation rejects duplicate JSON members or multi-valued claim types instead of silently keeping the first value.
- **Edge MD5 requires explicit per-client opt-in.** Unpinned clients can no longer select the legacy `md5` scheme; only an `IEdgeSchemePolicy` pin to `md5` preserves legacy interoperability.
- **Remote credential failures use a separate negative-cache TTL.** `CacheMinutes` now applies to positive results, while failures are capped by `NegativeCacheSeconds` (default 60 seconds; zero disables negative caching).
- **PUBSOFT002 is non-exemptable.** Inline `pubsoft:exempt PUBSOFT002` comments no longer suppress forbidden-identifier findings.

## [0.1.0-alpha.32] — 2026-12-22

### Breaking
- **Registration and pipeline extension entry points flattened to exact package-name namespaces.** The previous mix of package-root and sub-namespace homes (about 15% irregular) is gone; where the build reports a missing extension method, replace the importing using with the package-name namespace of the consumed package. Per-type moves are recorded in each project's `CompatibilitySuppressions.xml`.

### Fixed
- **Per-exception status codes and machine-readable error codes now survive the exception pipeline.** `DomainException` gains an optional `Code` property honored by both exception-mapping paths together with the per-exception `StatusCode`; clients can branch on the stable `Code` vocabulary instead of parsing message text.

### Added
- **`DevSurfaceGuard` startup probe.** Hand-rolled `/dev/*` endpoints bypassing the `MapDevelopmentOnly*` helpers fail host startup outside Development unless explicitly opted in via `PubSoft:DevEndpoints:Enabled`; Development logs the surface as informational, and opted-in environments emit a verify-intent warning.

## [0.1.0-alpha.31] — 2026-12-21

### Breaking
- **Permission module auto-registration is fail-closed by default.** `AddPermissionModuleAutoRegistration` now aborts host startup when no `IPermissionModuleRegistrationSink` is registered or registration fails, and invokes every registered sink in dependency-injection order rather than only the first. The previous log-and-continue single-sink behavior requires an explicit opt-in through `PermissionModuleAutoRegistrationOptions` (`FailureMode = Warn`, `SinkResolution = First`); `Warn` is a topology decision, valid only when request-path enforcement does not depend on the registration surface and failures are monitored with a restart/retry/reconciliation path.
- **Edge OpenAPI default paths are namespaced.** The document now defaults to `/edge/openapi.json` and Swagger UI to `/edge/docs` rather than `/openapi.json` and `/docs`, so Edge documentation can coexist with `PubSoft.AspNetCore.Docs` and host-owned OpenAPI surfaces. Explicit `Edge:OpenApi:DocumentPath`/`UiPath` configuration is unaffected.
- **Persisted audit storage requires a schema migration ahead of this upgrade.** `AuditLogRecord` gains nullable `RequestBody`/`ResponseBody` columns that EF includes in every `INSERT` regardless of capture configuration, so an unmigrated `PubSoftAuditLogs` schema rejects every audit write while business requests continue normally. Apply the host-owned migration before deploying — adding nullable columns is backward compatible with the previous binary.

### Security
- **Refresh-token rotation no longer strands retriable clients behind a false reuse detection.** The successor's hash-only record is persisted before the presented token is consumed, so a successor-store failure leaves the original token retryable; consumed-token replay is also short-circuited before another successor write. The remaining bounded residue and exactly-once crash boundary are documented explicitly.
- **Redis refresh-family writes and subject revocation are consistency-hardened.** Cross-slot save steps are idempotently retried with bounded backoff and expired records are rejected; subject revocation treats `sub:` as an accelerative index and reconciles it against bounded token-record scans (using cluster topology so each primary is scanned once), with loud budget failure and metrics for retry exhaustion/recovered families. The residual concurrent issuance-vs-revocation race is documented as a revocation-epoch design boundary rather than hidden.
- **Structured log context now has central credential-key redaction.** `LogEntry` snapshots replace values under normalized credential-shaped keys (`password`, `secret`, `token`, API/sign/session keys, authorization/cookie, verification codes, tickets, and related suffixes) with `***` for every sink. Free-form message/exception text remains a documented host responsibility.
- **RSA bearer-key screening no longer treats every private-export exception as proof of public material.** Direct `RsaSecurityKey` candidates must now export a valid public half explicitly, while exportable private material remains rejected; the unavoidable non-exportable-private-provider ambiguity is documented instead of hidden.

### Added
- **JWKS fetch-failure observability metric.** The bearer-side JWKS provider increments `pubsoft.authentication.jwt.jwks.fetch_failures` (meter `PubSoft.Authentication.Jwt.AspNetCore`) on every endpoint fetch failure, so endpoint-health alerting no longer has to distinguish failures from genuine empty key sets by resolution outcome alone.
- **Per-package CycloneDX SBOMs on GitHub releases.** Release pipelines now generate one machine-readable CycloneDX document per shipped package (pinned tool version, count-matched against the packed artifacts) and attach them to the GitHub release, giving downstream consumers ready-made component documentation for supply-chain due diligence (EU CRA Annex I).
- **Fixed-window Edge sessions.** `AddEdgeInMemoryFixedWindowSession`, `AddEdgeFixedWindowSession<TStore>`, and `EdgeSessionManager.SlidingRenewalEnabled` let hosts disable sliding renewal when session lifetime must remain bounded by a fixed backend token lifetime; existing sliding registrations remain source/binary compatible.
- **Client-aware permission module discovery and registration.** Discovered modules carry `ClientCode` and are batched per exact client namespace into `PermissionModuleRegistrationContext`; a new default-implemented sink overload keeps legacy sinks binary compatible for empty-client batches while failing closed on client-scoped ones. `RequirePermission` requirement bits merge into discovered `AvailableFlags`, and `AddPubSoftPermissionDefinitionStartupCheck` validates the permission definition registry at startup instead of first use.
- **Opt-in audit body capture, filtering, and evidence-row controls.** `AuditMiddlewareOptions` can capture redacted, length-capped textual request/response excerpts (off by default; sensitive paths store a suppression marker, sensitive JSON fields are masked, compressed or binary bodies are skipped) and can exclude infrastructure path prefixes entirely. Persistence stores the excerpts in new `text` columns; the new `AuditLogQueryFilter` object is the binary-stable query shape and adds change-kind, HTTP-method, and path-prefix filters. RPC-style endpoints declare `[AuditRowRequired]`/`RequireAuditRow()` so operations produce audit rows even when the EF tracker observed nothing.
- **Bounded CLR type schemas and honest auth labels in the API docs catalog.** Complex parameters and declared response types carry budgeted reflection schemas (`schema`/`responseSchema` with kinds, fields, enum values, XML docs, and explicit truncation markers), the embedded page renders them, and hosts map custom permission filters onto honest auth labels through `ApiDocsOptions.AuthDetector` — unknown stays unknown instead of being guessed.
- **Deterministic multi-source agent handoff generation.** `apihandoff.mjs`, packaged at `tools/apihandoff.mjs` in `PubSoft.AspNetCore.Docs` and exposed as `$(PubSoftApiHandoffPath)`, projects the HTTP docs catalog plus optional Edge OpenAPI into `api-facts.json`, `ui-handoff.json`, and prompt-ready `api-handoff.md`. Transport kinds stay distinct (`http` vs `edgeRpc`), structural types are deduplicated, inference carries confidence/evidence, and unknowns remain explicit instead of being filled by a model.

### Changed
- **Edge OpenAPI now describes the real contract.** Credential-in-body uses the `x-edge-auth` extension rather than invalid `apiKey in: body` security schemes; `required` means serializer-required wire presence; nullable metadata is emitted; schema component ids remain unique and OpenAPI-compatible across cross-assembly name collisions; generated examples are deterministic.
- **API client/handoff generation is binding-source aware.** `apigen.mjs` no longer emits framework-injected `Special`/`Services` parameters (for example `CancellationToken` or method-injected services) as query inputs; it supports `Query`/`Body`/`Path` binding sources only and fails closed for others rather than silently producing misleading clients. ASP.NET route constraints such as `{id:long}` are normalized out of generated wire paths, with path arguments typed from catalog metadata and URL-encoded. TypeScript object-valued query inputs are recursively serialized into ASP.NET model-binding keys instead of one scalar object value. `apihandoff.mjs` omits those non-wire parameters from HTTP transport facts while retaining genuine binding-source labels.
- **Coverage governance is branch- and package-aware.** The shared coverage gate now unions Cobertura branch data conservatively, requires global line/branch floors of 70%/60%, and applies a 65% line floor to security-critical packages. CI also mirrors the local commit/content-governance script instead of leaving package documentation checks pre-push-only.

### Fixed
- **PUBSOFT003 no longer double-reports one materialization.** `Array.AsReadOnly(...Where(...).ToArray())` and nested local functions produce one diagnostic at the use site; analyzer regression coverage now includes lookup-type positives, constructor snapshots, exemptions, additional-file forbidden-pattern scans, and Windows test-path exclusion.

## [0.1.0-alpha.30] — 2026-12-14

### Breaking
- **Re-soft-deleting an already-deleted row now throws.** The false-success no-op UPDATE made idempotent-looking retry flows silently meaningless - a second removal returning success implied a state transition that never happened. Flows that legitimately re-apply removal must check deletion state first.
- **Parameterless `UsePubSoftAudit()` inherits the `AddPubSoftAudit` configuration** instead of silently winning with all-default flags. An explicit mount that appeared to be a no-op marker actually reset capture decisions - hosts auditing nothing while believing otherwise were the common outcome. Mounts passing explicit options are unchanged.

### Security
- **Silent misconfiguration now fails loudly at startup across four integration seams.** The audit persistence startup validator rejects unmapped audit entities and `ISaveChangesHook` registrations the pipeline cannot receive, naming the exact fix; the canonical services-side permission registration validates accessor/tenant/grant wiring at startup rather than surfacing it as a first-request 500; JWT startup diagnostics warn on a symmetric key without `KeyId` - the half-configured kid pinning that produced valid-signature 401s; physical purge requires explicit `ExecuteDeleteAsync` so bulk-delete cannot ride a casually broad query.
- **Compile-time enforcement wave embedded in the shipping nupkgs.** Four misuse classes that previously surfaced at runtime - or never - are now consumer-build warnings: DbContext hook interception passthrough and base-call discipline (PUBSOFT063/064), audit entity mapping coverage (PUBSOFT065), and permission module key consistency (PUBSOFT066). The analyzer assemblies travel inside the Core/AspNetCore nupkgs, so enforcement arrives with restore and does not depend on anyone reading documentation.

### Added
- **`UsePubSoftMemberScope` middleware establishes the ambient member scope from the authenticated claim.** Hand-rolled per-host middleware - where claim-source drift between write-attribution and read-filtering breeds silent cross-tenant confusion - is replaced by a framework component with the same-source rule compiled in.
- **Development-only minimal-endpoint mapping.** `MapDevelopmentOnlyGet`/`MapDevelopmentOnlyPost` give minimal-API hosts the structural gating controllers already had: outside the Development environment or an explicit `PubSoft:DevEndpoints:Enabled` opt-in the routes are never registered, so a deployed dev-token endpoint cannot exist rather than merely being discouraged.
- **Canonical services-side permission registration** (`AddPubSoftPermissionAuthorization` on `IServiceCollection`) assembles the full chain in one call - the endpoint filter's service dependency can no longer be half-registered.

### Changed
- **Microsoft extensions dependency group raised to 10.0.16** across the central pins (dependabot wave).

## [0.1.0-alpha.29] — 2026-12-12

### Breaking
- **The misleading fine-grained `EdgeErrorCodes` alias constants are deleted.** Twenty-two constants (`MethodRequired`, `SignatureInvalid`, `NonceReused`, `SessionKeyExpired`, ...) collapsed onto the coarse wire values - `NonceReused`, `SessionKeyExpired` and `SignatureInvalid` were indistinguishably `"10401"` - so branching on them never actually distinguished anything. The names fabricated a granularity the wire did not carry. `EdgeErrorCodes` now holds exactly one constant per distinct coarse value, and programmatic detail travels in the new stable `EdgeSubCodes` vocabulary (below). Wire payloads are unchanged: top-level `code` values are identical and `subCode` is additive and omitted when null, so only source referencing the deleted aliases fails to compile. Branch on `EdgeSubCodes` - or `EdgeRpcException.SubCode` client-side - instead.
- **`EdgeRpcException` constructor re-shaped** (suppressed as CP0002). The exception now captures the machine-readable detail layer: `SubCode`/`SubMessage` are read from the wire instead of dropped. Consumers only catching the exception are unaffected; direct constructions must use the expanded optional-argument form.

### Security
- **Edge pre-authentication resource boundaries.** Per-IP aggregate rate ceilings now sit above the per-client partitions so rotating forged clientIds cannot multiply quota; tracked-partition cardinality is bounded with an overflow collapse bucket, and the failure limiter applies the same anti-partitioning model. Request envelopes are size-capped (`MaxEnvelopeBytes`, default 1 MiB) before parsing - oversize fails with 10413 - and rate limiting and the gateway share a single parse instead of deserializing the body twice.
- **Remote edge sign-key retrieval is genuinely bounded.** `RefreshOnMissTimeout` now constrains the actual fetch rather than only shaping the cache-miss path, and an initial registry outage surfaces as an observable `Degraded` status instead of a silent empty key pool.
- **Remote AuthServer JWKS fetches are single-flight with negative caching.** Concurrent expiry no longer stampedes the identity provider, fetches obey `FetchTimeoutSeconds`, and failures are cached briefly so a down JWKS endpoint cannot turn every request into a synchronous remote wait.
- **Transitive `Microsoft.Bcl.Cryptography` floored to 10.0.16** against CVE-2026-128145 (GHSA-jhxf-6qff-p2jg), a high-severity JSON/CBOR validation DoS in the 10.0.2 line entering through Microsoft.IdentityModel.Tokens; no patched parent exists, so central transitive pinning carries the floor into every affected nuspec and consumers restore the patched version as well.
- **`AesEncryptor` zeroes derived key material after use**, and its entropy contract is now explicit: input must be high-entropy random key material - single-round SHA-256 length-normalization has no salt or work factor, so low-entropy passwords are offline-bruteforceable. New designs should use `AesGcmEncryptor`.
- **Memory security-state stores sweep expired entries on a write cadence.** The nonce store, token denylist, and refresh-token family store previously reclaimed expired entries only lazily at the capacity ceiling; writes now amortize a full sweep at five-minute intervals with no background threads. Loud-failure semantics are preserved - a store genuinely full of live entries still throws rather than silently dropping revocations.

### Added
- **Machine-readable edge error sub-codes.** Every gateway error now carries a stable `subCode` from the new `EdgeSubCodes` vocabulary - lowercase dotted names in the reserved `edge.*` namespace - so clients can distinguish an expired session (re-login and retry) from a replayed nonce (a security signal), or total from failure rate limiting, without parsing human-readable messages. The model follows the open-platform `sub_code` convention and is documented in the Edge README with a per-code remediation table; business handlers are directed to maintain their own sub-code vocabulary as published API contract.
- **`TestTimeProvider` controls timers.** `CreateTimer`/`Task.Delay(..., timeProvider)` can now be tested without wall-clock sleeps - timers fire synchronously as `Advance`/`SetUtcNow` passes their due time - and Edge session expiry validation plus the rate limiter accept a host-injected `TimeProvider` so tests and production share one clock.

### Fixed
- **Runtime correctness and concurrency wave.** Rate-limit accounting can no longer leak into detached buckets; audit client and actor facts are now captured late-bound; Snowflake sequence-exhaustion state is preserved; refresh-token family failure paths are retry-safe; Edge rate-limit queueing is bounded; and Edge session renewal can no longer resurrect revoked sessions.
- **The nuspec verification gate accepts centrally pinned transitive elevations.** It predated transitive pinning and rejected every promoted pin as undeclared - silently breaking all packs since the CVE floor landed. Ungoverned nuspec dependencies and dropped declarations still fail the build.
- **Repo audit gates honor their own contracts.** Test-path exclusions now apply in the forbidden-pattern analyzer without merging user-supplied regexes, and the documentation/coverage audit tools surface reflection failures instead of swallowing them.

### Changed
- **Integration tests run against an ephemeral compose lifecycle** (Redis/MySQL/AMQP/MQTT) in both local verification and CI, and tag releases are gated on the isolated AMQP chaos-recovery harness.
- **The push-time gate now mirrors the per-push CI pack and packed-consumer steps.** Nuspec verification and package-validation API compat only execute inside pack, so without the mirror both failure classes were CI-first discoveries - this wave alone shipped two of them (the pinned-transitive nuspec rot, the intentional edge API removals).
- **Forbidden-identifier scanning is pattern-free and committed**, with the pattern list injected through repository variables instead of committed content.

## [0.1.0-alpha.28] — 2026-12-09

### Breaking
- **JWT issuer/key APIs are crypto-agile rather than RSA-shaped.** Issuer ring entries now use `IJwtPublicSigningKeyMaterial`; `JwtSigning` issue/validate/JWKS export overloads and `ClientAssertion.Sign` use algorithm-neutral interfaces; `ClientAssertionPublicKey` is an immutable public-JWK snapshot rather than an `RSAParameters` record. Consumers using documented DI/high-level flows generally only recompile; direct RSA-shaped construction must migrate to the interfaces. The compatibility suppressions record the intentional alpha API breaks.
- **Dual AuthServer audience validation is required by default.** `AuthServer:Audience` must be configured exactly; registrations that previously omitted it now fail instead of accepting tokens issued for other APIs. The only compatibility escape hatch is the explicit dangerous `AuthServer:AllowUnvalidatedAudience = true` opt-in.

### Added
- **ML-DSA-44/65/87 JWT issuance, validation, key rotation, and AKP JWKS export.** Keys resolve by exact `kid` + `alg`; malformed AKP keys, cross-algorithm confusion, private/symmetric JWK material, undefined JWK extension members, and unsupported platforms fail closed. Linux ML-DSA support requires OpenSSL 3.5+ and must be probed at runtime rather than inferred from the target framework.
- **Configuration-bound issuer key rings support mixed RSA/ML-DSA rotation.** `AddPubSoftJwtIssuerKeyRing` binds both `Keys` and `MlDsaKeys` sections and validates the complete ring fail-closed at registration.
- **Explicit asymmetric algorithm policy and startup posture.** Bearer and Dual AuthServer JWKS lanes remain RS256-only by default and accept ML-DSA only through explicit allow-lists. Startup diagnostics expose the exact allow-lists plus the runtime `MLDsa.IsSupported` probe; hosted `MapPubSoftJwks()` logs the public key count and published algorithms at map time.
- **JWT post-quantum migration guide** (`docs/jwt-pqc-migration.md` / `.zh-CN.md`) covering the staged RS256-only → mixed RS256+ML-DSA-65 → ML-DSA-only rollout, issuer/consumer ordering, token/header size validation, platform support probing, and ML-DSA retirement order.

### Security
- **Public JWK validation is strict across static, remote, and client-assertion consumers.** RSA/AKP keys reject private members, symmetric `k`, and undefined extension members instead of silently ignoring them.
- **Remote AuthServer JWKS retrieval is bounded and hardened.** Responses are capped at 256 KiB and 64 unique keys, duplicate key ids fail closed, caller cancellation is propagated, user info/fragments are rejected, and fetch-failure logs redact query/user-info/fragment material.
- **Issuer ring active-key resolution is ordinal and fail-closed.** `ActiveKeyId` must exactly match one configured key; custom dictionary comparers can no longer produce a null active key or a different key-id spelling.
- **Machine-token per-credential signing-key overrides are zeroized after signing.** Temporary key material imported for a credential-specific override is disposed immediately after token creation rather than leaving cloned key bytes for garbage collection.

### Changed
- **Remote OIDC RSA compatibility remains explicit but tolerant of omitted optional `alg` metadata.** The consumer derives RS256 from the RSA key type as before; new publishers should still emit explicit `alg`. Static JWKS remains strict.
- **Dependency floor updates.** Microsoft.IdentityModel.Tokens/System.IdentityModel.Tokens.Jwt are 8.25.0; StackExchange.Redis is 3.5.0. Consumers with custom Redis interface decorators or hand-written fakes should review the upstream 3.5.0 interface additions before upgrading test doubles.
- **Release engineering hardening.** Public API ledger rotation now applies `*REMOVED*` entries as removals instead of copying them into shipped ledgers, RS0024/RS0050 are compile-time errors in local and CI builds, source-generated `EdgeEnvelopeJsonContext` members are declared in the shipped public API ledger, and the post-release NuGet indexing probe has bounded curl timeouts.

## [0.1.0-alpha.27] — 2026-12-03

### Breaking
- **Symmetric JWT keys are Base64-encoded key material.** `JwtSigning.ImportSymmetricKey(keyId, string)` documented itself as both 'from text' and 'base64'; it consumed the string as raw UTF8 text, so the 256-bit floor measured characters rather than key entropy. The string overload now decodes Base64 and measures the decoded key bytes (32-128, per RFC 2104 section 3 the minimum is the hash output length). Hosts with legacy text keys must re-encode: `Convert.ToBase64String(Encoding.UTF8.GetBytes(text))` - note this changes the effective key bytes, so previously issued tokens will not validate; rotate keys when upgrading.
- **Alipay response signature verification is mandatory and fails closed.** Verification used to be skipped whenever the response lacked a `sign` field or the channel had no `PlatformPublicKeyPem` configured - a stripping attack or configuration omission silently produced an unverified payment flow. Missing platform key (`NO_PLATFORM_KEY`) and missing signature (`SIGN_MISSING`) now throw.
- **`OutboxAuditSnapshotSink<TDbContext>` constructor changed** (suppressed as CP0002). The audit-outbox sink now writes through an isolated context instance built from the same options, mirroring the EF sink: saving the audit-outbox row can no longer commit foreign tracked changes left behind by a failing request. The sink is constructed from `DbContextOptions<TDbContext>` + `IServiceProvider`; DI registration through `AddPubSoftAuditOutbox` is unaffected.
- **MQTT subscribers/publishers now pin protocol version 5.0.** `WithSessionExpiryInterval` is a v5-only feature - without the pin, persistent-session options were silently inert. Brokers restricted to MQTT 3.1.1 will refuse the connection; all supported brokers in the integration matrix already speak v5.
- **MQTT options validate at construction.** Malformed `BrokerUri` schemes (must be `mqtt`/`mqtts`) and negative reconnect delays now throw immediately instead of surfacing as obscure connection-loop behavior.
- **`JwksKeyProvider` constructor changed** (suppressed as CP0002). The provider now receives `IHttpClientFactory` and creates the named JWKS client only on cache misses. A singleton-captured `HttpClient` pinned the factory handler chain and defeated DNS/connection rotation. DI registration through `AddPubSoftDualJwtAuthentication` is unaffected; direct constructions must pass the factory.

### Changed
- **Explicit middleware mounts now take precedence over auto-mounts.** Previously the auto-mounted instance (prepended at the pipeline head with the `Add*`-time options) ran first and the explicit `UsePubSoftAudit`/`UsePubSoftRequestSaveChanges` mount was skipped as a duplicate - the host's explicit configuration was dead letter. The auto-mounted instance now detects the explicit mount and passes requests through, so the documented "explicit Use controls ordering and options" story is actually true.
- **Circuit breaker completions are ownership-aware.** `TryAcquireLease` returns a lease carrying the state generation; completions from stale leases (state transitioned since acquisition) are ignored instead of corrupting the accounting of a newer probe. State-capacity exhaustion is now fail-closed (`State.Unavailable`) instead of silently tracking nothing. `TryAcquire`/`RecordSuccess`/`RecordFailure` remain as compatibility wrappers.
- **Redis hardening wave.** Lock leases below 1 ms are rejected (a sub-millisecond `PX` rounds to a non-expiring key); lock options are snapshotted at construction; `SetMany` enforces the same serialized-size cap as single-key writes; the Redis health check observes cancellation.
- **Outbox tenant-scoped poll failures are recorded.** An exception inside one tenant's dispatch no longer evades the iteration failure accounting; the first failure is reported to the status tracker per iteration.
- **Retention cleanup refuses dirty contexts.** `InboxRetentionCleanup` throws when the supplied context tracks pending changes - batch deletes must never commit unrelated request state.
- **Cache/monitoring correctness wave.** `MemoryCache` single-flight registration and capacity checks are now atomic under the lock; health checks returning undefined enum statuses report `Unhealthy`; OpenTelemetry registration snapshots options so post-registration mutation cannot corrupt the pipeline.
- **RateLimiter is a real sliding-window limiter.** The implementation previously reset a fixed per-identifier window while the contract said sliding. It now uses the standard weighted approximation `previous_window * (1 - elapsed/window) + current_window` and admits a request only when that request still fits the weighted quota, preventing boundary double-bursts without storing per-request timestamps. Rejection `ResetTime` reports the exact decay-based earliest admission - solved across frame rollover when the in-frame count alone overfills the quota - so 429 `Retry-After` is precise rather than the conservative frame end.
- **`AddPubSoftRequestSaveChanges` now mounts the middleware itself.** A single registration wires both service and pipeline through an `IStartupFilter`, so the feature can no longer be forgotten in `Configure` and silently no-op. `UsePubSoftRequestSaveChanges` remains for explicit ordering; mounting through both paths is safe - the middleware runs once per request.

### Fixed
- **AMQP connection recovery is delegated to the client's automatic recovery.** `AmqpOutboxDispatcher` no longer races the RabbitMQ recovery loop with handwritten reconnection: while the connection is down, publishes fail fast and the outbox retries against the same channel instance once recovery heals it, recorded exchange topology included. The only remaining manual rebuild is a channel that died independently on an open connection, which automatic recovery never restores; connection recovery events prevent the socket-open/channel-still-recovering window from being misclassified as independent death, replaced and partially created resources are always disposed, and automatic/topology recovery is pinned on explicitly.
- **AMQP inbox recovery is delegated to the client's automatic recovery.** `AmqpInboxSubscriber` no longer tears down and rebuilds the whole connection when the channel drops: connection-level loss is healed in place by the client - topology and consumer subscription included, redeliveries resume on the same channel instance. The handwritten backoff loop now covers only initial subscription establishment and the one case recovery never restores, a channel dying independently on a healthy connection, which is rebuilt on the same connection. Connection recovery events prevent the socket-open/channel-still-recovering window from being misclassified as independent channel death; replacement consumers are committed before dead-channel disposal so cleanup failure cannot discard a live subscription. Initial establishment rolls back partially created channel/connection resources before the backoff retry. A consumer cancelled broker-side on a healthy channel (queue deleted, management cancel) is resubscribed in place - recreating the queue when `DeclareTopology` is on - instead of idling silently, and graceful shutdown now actually reaches the consumer-cancel step.
- **Empty permission requirements fail at construction.** `RequirePermissionAttribute` rejects `PermissionFlags.None` and undefined flag bits instead of creating a requirement that either passes vacuously or can never be granted.
- **EF denylist contract matches its idempotent behavior.** Repeated revocation of the same token id is documented as an upsert, consistent with the memory and Redis implementations; revocation retries do not fail after revocation has already won.

### Added
- **`AddPubSoftAudit` auto-mounts the audit middleware** under the same single-call model, taking `AuditMiddlewareOptions` through the registration overload. `AuditMiddleware` also gained a double-mount guard so Add+Use write one row per request.
- **Fail-loud pairing checks on `Use*`.** Mounting request save-changes or audit middleware without the registered services now logs a startup warning naming the missing types instead of silently degrading to a no-op - the audit-side check shipped in alpha.26 is now shared pipeline infrastructure (`PipelineRegistrationGuard`).
- **Compile-time Add/Use pairing analysis.** `PubSoft.AspNetCore` ships `PubSoft.ConsumerAnalyzers` inside the nupkg: PUBSOFT039 warns when a `Use*`/pipeline extension marked `[PubSoft.Registration.RequiresServices]` is invoked without a matching registration anywhere in the compilation - either a `[RegistersServices]`-annotated `Add*` call or a direct `AddScoped`/`AddSingleton`/`AddTransient` (and `TryAdd*`) registration. Host wrappers can carry the same attributes to keep the pairing visible.

## [0.1.0-alpha.26] — 2026-12-01

### Breaking

- **`IOutboundContractRegistry` gains a `Register` member** (suppressed as CP0006). Implementations of the interface must add the explicit-registration method; consumers that only resolve the built-in registry are unaffected. Manual registration is the AOT-safe alternative to assembly scanning.
- **AMQP/MQTT inbox subscribers: the recommended construction for scoped processors changed.** A new `IServiceScopeFactory` overload creates a DI scope per delivery so receipt and handler share one scoped DbContext; passing a scoped `IInboxMessageProcessor` to the original overload captures it in the singleton subscriber (fails under `ValidateScopes`, otherwise pins the context for the process lifetime). The original overload remains for singleton-safe processors.
- **Machine tokens for unconfigured credential keys are refused by default.** `MachineTokenProvider` no longer signs valid tokens with empty claims for unknown keys - the silent fallback manufactured credentials the host never configured. Hosts depending on the legacy behavior must opt in explicitly via `MachineTokenOptions.AllowUnconfiguredCredentials`.
- **DingTalk delivery requires both HTTP success and the vendor errcode.** Non-2xx webhook responses now fail even when the body parses as `errcode: 0` - a proxy or upstream failure can no longer suppress retries of undelivered notifications.
- **Malformed token expiry data fails the fetch.** `HttpTokenProvider` treats non-positive or non-numeric `expires_in` values as failed fetches instead of caching the token under the static fallback lifetime - a dead token is no longer kept in use.
- **Credential-bearing HTTP clients no longer follow redirects.** OAuth providers, the WeChat token provider, and the Teams/DingTalk webhook channels disable automatic redirect following (`DisableAutoRedirects`): redirect responses surface as inspectable 3xx results instead of being silently replayed - with credentials - at whatever origin the redirect points to. Endpoints that legitimately redirect must now be configured with their final URL.
- **Redis lock keys must not contain braces.** Keys or prefixes containing `{`/`}` corrupt the Cluster hash tag that pins lock and fence counters to one slot; they are now rejected loudly instead of silently weakening mutual exclusion.
- **Capacity bounds now fail or degrade explicitly.** `MemoryStateStore` throws once 4096 entries are exceeded (use the EF Core store in production); scheduler overlap guards skip runs fail-closed when 1024 distinct dynamic job names are exceeded; circuit breaker/regex cache/in-flight factory caches degrade to memoryless or uncoordinated behavior past their caps instead of growing without limit. See package READMEs for the exact semantics.
- **OAuth provider endpoints returning non-success HTTP status now fail loudly** instead of the error body being parsed as a potentially-empty success payload.
- **Edge signed requests now enforce single-use nonces.** Hmac/Md5 requests must carry a `nonce`; replaying a nonce inside the signature window is rejected (`10401`). Hosts must register `INonceStore` (e.g. `MemoryNonceStore` or a distributed implementation) - signature verification fails closed when no store is registered.
- **Member scope writes fail closed when no member is bound.** With member scoping active but no current member, persisted entities are rejected even when their `MemberId` is null - previously `null == null` silently passed the guard and emitted ghost rows.
- **`EfCoreAuditSnapshotSink<TDbContext>` constructor changed** (suppressed as CP0002). Audit persistence now writes through an isolated context instance instead of the request-scoped one: saving an audit record can no longer commit foreign tracked changes left behind by a failing request.

### Fixed
- **RabbitMQ 4.3+ poison deliveries now converge.** The AMQP subscriber switched from `basic.nack` to `basic.reject` on the requeue path - starting with RabbitMQ 4.3, `nack(requeue)` no longer counts toward a quorum queue's delivery limit, so poison messages could redeliver unboundedly despite `x-delivery-limit`. `reject` counts on every supported broker version. New `AmqpInboxOptions.QueueType`/`DeliveryLimit`/`DeadLetterExchange`/`DeadLetterRoutingKey` declare the convergent topology.
- **JWKS documents are bounded per client.** `JwksClientAssertionKeyOptions.MaxKeysPerDocument` (default 64) fails closed before parsing - a single hostile JWKS can no longer burn RSA-verification CPU or fill a cache slot with thousands of keys.
- **Redis fencing survives renewal and errors.** Extending a lease now also extends a finite-retention fence counter TTL (previously the counter could expire mid-hold and the next token regressed); the acquire script increments the counter before writing the lease so a polluted counter can no longer strand an ownerless lease; cancelling `AcquireAsync` releases any lease Redis actually acquired instead of leaving it to expire.
- **Cached single-flight waits honor caller cancellation.** `MemoryCache.GetOrSetAsync` detaches a cancelled caller without killing the shared factory, and the factory registration now lives exactly as long as the task - a cancelled waiter can no longer spawn a second factory for the same key.
- **Client-assertion replay protection covers the full acceptance window.** The nonce store now receives `exp + ClockSkew` so a still-valid assertion inside the skew window is verified instead of dying at the nonce step, and the jti cannot replay until the whole window closes.
- **OAuth response bodies are capped while streaming.** All provider calls use `ResponseHeadersRead` with a chunked byte cap - oversized responses no longer buffer fully before the limit is checked.
- **In-flight notification suppression is honestly distinguishable.** Duplicates suppressed while the first send is still in flight now report `suppressed-inflight` instead of `suppressed` - completing outbox-style intents on `Success` no longer confuses "delivery unknown" with "already delivered".
- **Encryption migration honesty triple-fix.** Composite/missing-primary-key entities with encrypted columns are reported (`UnsupportedEncryptedColumns`) instead of silently skipped; the compare-and-set guard compares bytes (collation-aware equality no longer overwrites concurrent case-variant writes while counting false success); an active-key failure during rotation-ciphertext production halts the migration loudly instead of being swallowed as an undecryptable value.
- **Scheduler state stores no longer lose concurrent writes.** Expired-entry removal is conditional/atomic in both the in-memory store (pair-matched removal) and the EF Core store (single conditional `DELETE` statement) - a fresh value written concurrently with expiry observation is never deleted.
- **Inbox `ProcessedAt` means completion.** The dedup receipt is still inserted before the handler runs (admission token), but the timestamp is updated to the completion time inside the same transaction - retention windows are no longer silently shortened by handler duration.
- **Bounded response reads are real.** `ReadAsStringBoundedAsync`/`ReadAsByteArrayBoundedAsync` cap the stream while reading (declared-length pre-check plus per-chunk accounting); applied to webhook channels, the Alipay token response, and the WeChat token endpoint - which also no longer reports success for empty tokens.
- **Permission grant reads use one consistent snapshot** and re-validate client codes ordinally in memory - case-insensitive database collations can no longer widen authorization across client codes.
- **Permission administration refuses dirty units of work.** The grant manager throws when the shared context tracks foreign pending changes instead of silently committing them inside the permission transaction.
- **Outbox lease ownership is verified after claiming.** Rows re-claimed by another worker between the atomic lease update and the batch read are excluded instead of being processed under a foreign lease.

### Added
- **Reflection-free fast paths for AOT/trimmed hosts.** Domain events: `DomainEventOptions.RegisteredHandlersOnly` dispatches through compiled typed invokers registered via `AddPubSoftDomainEventHandler` - struct events included, no `MakeGenericType`. Outbound: `IOutboundContractRegistry.Register` plus `OutboundContractFieldSet` delegate getters replace attribute scanning and `GetValue`; `ApiContractMetadata.RequiredValidator` replaces attribute validation; `AddOutboundEngine()` wires DI without scanning. Mapping: `Map(source, mapper)`/`MapList(source, mapper)` explicit-delegate overloads, and `Convert<S,D>` converters now serve the full-mapping path; the expression-compiled defaults are honestly annotated `RequiresDynamicCode`. See `docs/aot-feasibility` for the per-API JIT-only vs AOT-path table.
- **Controller activation startup check** (`PubSoft.AspNetCore`). `AddPubSoftControllerActivationCheck` activates every discovered controller inside the validation scope at startup, closing the ValidateOnBuild blind spot: controllers live outside the service registry, so missing constructor dependencies otherwise surface only on first request - or never for rarely-hit endpoints.
- **Audit pipeline registration warning**. `UsePubSoftAudit` now logs a loud startup warning when the middleware is in the pipeline but `IAuditScope`/`IAuditSnapshotSink` are not registered - previously auditing degraded to a silent no-op.

## [0.1.0-alpha.25] — 2026-11-30

### Added
- **Binary integrity probe** (`PubSoft.AspNetCore`). `ProbeBinaryIntegrity` force-JITs the implementation methods behind critical contracts at startup, so middle-layer assemblies mismatched against the loaded PubSoft binaries fail the deployment instead of surfacing `MissingMethodException` inside request paths.
- **Binary-compatibility gates.** Pack-time package validation now diffs every package against the last published release; intentional breaks must be named in committed `CompatibilitySuppressions.xml` entries. Shipped API ledgers rotate after each release so removal of published API trips RS0017 at compile time, and every release publishes a machine-generated breaking-change manifest in its GitHub release notes. See `docs/version-wave-protocol.md`.

## [0.1.0-alpha.24] — 2026-11-28

### Breaking
- **Outbox event contract keys are mandatory.** `IOutboxPublisher.PublishAsync` requires the explicit `eventType` argument — the CLR full-name fallback is removed. Audit snapshot events use the stable key `pubsoft.auditing.snapshot.v1`; consumers matching CLR type names must migrate or drain the outbox first.
- **MQTT inbox acknowledgement is manual.** `MqttInboxSubscriber` acknowledges only after inbox admission plus handler completion; handler failures now redeliver instead of being silently dropped.
- **Logging sink failure behavior.** Repeatedly throwing sinks are quarantined with doubling backoff instead of retried every batch; skipped batches drop. Monitor via `GetSinkStates()`.

### Added
- `IOutboxEventSerializer` seam for explicit JSON policy and source-generated metadata on trimmed/AOT hosts.
- `EfCoreTransactionExecutor` — fail-closed single-DbContext transaction primitive with explicit commit-verification probes.
- `OutboxWorkerStatusTracker` — low-cardinality worker status snapshot (poll lifecycle, consecutive failures, batch outcomes) for host health wiring.
- Edge client source-generated envelope context + `JsonTypeInfo` response seam; `EdgeAuthScheme` wire names pinned byte-identical across paths.
- `LogSinkQuarantineOptions`/`LogSinkState` diagnostics.
- Rolling failure-ratio circuit-breaker mode (opt-in), bounded retry jitter, bounded `Retry-After` honoring within the total timeout budget.
- `BoundedJitter` + `ReconnectJitterRatio` (default 0.2) on AMQP/MQTT inbox reconnects.
- Analyzer wave 3: PUBSOFT059-062 (`GC.Collect`, vacuous rows-affected checks, ignored `TryParse`, discarded fire-and-forget tasks).

### Security
- Redis refresh-token family consumption fixed for Redis Cluster: the family key is passed explicitly to the atomic consume script; missing token records can no longer be recreated by a consume race.

## [0.1.0-alpha.23] — 2026-11-26

### Fixed
- Configuration-binding and environment-alert resend gaps closed from business feedback.
- Durability and correctness gaps closed from the full-surface defect review.
- RabbitMQ CI node boots as the rabbitmq user so it survives prelaunch.

### Changed
- CI: tiered gates, shared coverage gate, AMQP integration coverage; pre-push gate mirrors the CI integration-test environment.

## [0.1.0-alpha.22] — 2026-11-25

### Added
- Notification and alerting robustness wave; alert rule recipients and template code pass-through.
- AMQP inbox subscriber completing the AMQP consume path.
- Readable scheduler configuration binding with startup lint.

### Fixed
- HTTP probe health checks run in parallel.
- Config parse and HTTP failure diagnostics surfaced.
- String-enum alert rule deserialization in `AlertJsonContext`.

## [0.1.0-alpha.21] — 2026-11-20

### Added
- W3C correlation propagation and `PubSoft.Tracing` span exporter.
- Audit rows stamped with the ambient W3C trace id.
- Native AOT consumer smoke covers `PubSoft.Tracing`.

### Fixed
- Hot-path allocations trimmed in signing, logging and JWKS paths.
- Audit hardening rounds: lifecycle, bounds, fencing monotonicity, strict JWKS bounds, caller-owned key lifetime, indexable keyword.

### Security
- Transitive `Logging.Abstractions` pinned via direct references.

## [0.1.0-alpha.20] — 2026-11-18

### Added
- Fenced executor and periodic worker over distributed locks.
- Configuration-driven cache provider selection.
- AMQP outbox dispatcher with publisher-confirm delivery.
- EF paging extension and wired slow-query interceptor.
- Edge sign-key pool status surface for readiness.
- Startup validation checks with detailed options errors and non-empty config read.

### Fixed
- Machine token signing-key validation measures UTF-8 byte length.

## [0.1.0-alpha.19] — 2026-11-14

### Changed
- Dependency servicing wave: Microsoft 10.0.15 + StackExchange.Redis 3.4.35.

### Fixed
- Allow-list README examples use documentation prefixes instead of private networks.

## [0.1.0-alpha.18] — 2026-11-14

### Added
- Allow-list gate primitives with explicit empty policy.
- Configure-request hook on token credentials; caller-auth configure hook on the remote client credential verifier.
- JWKS client-assertion key provider.
- Remote edge sign-key provider with registry refresh and local fallback.

### Changed
- Analyzer wave 2 (PUBSOFT056-058) plus IDE0005/CA53xx quality gates.

### Fixed
- HTTP factory-client disposal, exported-types guard, ordinal string compare.

## [0.1.0-alpha.17] — 2026-11-11

### Added
- Portable EF security stores with isolated consumer smoke.
- Refresh family rotation and token denylist with memory/Redis/EF stores.
- Client credential upgrades: remote verifier and RS256 assertions.
- JWT issuer signing keyring with hosted JWKS endpoint.

### Security
- Audit wave: fail-closed scoped delete and audit query, migrator compare-and-swap, diagnostics isolation.

### Fixed
- Migrator keyset pagination; audit capture-flags startup warning.

## [0.1.0-alpha.16] — 2026-11-10

### Breaking
- `AuditMiddlewareOptions` capture flags (`CaptureClientIp`/`CaptureUserAgent`/`CaptureActor`) default off — see upgrade notes for the silent forensic-data-loss warning.
- `AesGcmEncryptor.Decrypt` throws `PubSoftDecryptionException` (a `CryptographicException` subclass); exact-type catches must migrate.

### Added
- Metadata-bound encryption column migrator.
- Typed decryption failures, key rotation, config registration and startup probe.
- Startup diagnostics pipeline with upgrade notes.
- Dual version stream (`alpha.*` releases / `dev.*` internal iterations).

### Changed
- Review-hardening analyzers PUBSOFT045-054 + DocsTool unified ledger CLI; doc governance sweeps.

### Fixed
- `Use*` middleware null-options startup crash (PUBSOFT055).
- External review round: key validation, OAuth appid, rate-limit races.

## [0.1.0-alpha.14] — 2026-11-14

### Breaking
- **Persisted IDs are `long` Snowflake, not `Guid`.** `AuditLogRecord.Id`,
  `AuditEntityChangeRecord.Id`/`AuditLogId`, `OutboxMessage.Id`,
  `InboxReceipt.MessageId`, `IOutboxPublisher.PublishAsync` (now `Task<long>`),
  and every `IOutboxStore`/`IInboxMessageProcessor` signature moved from
  `Guid` to `long`. `LeaseToken` remains `Guid` — it is a fencing nonce, not
  an identifier.
- **EF audit persistence and the outbox now require an `IIdGenerator`**
  registration (`services.AddPubSoftIdGenerator(workerId)`). Both resolve it
  at DI build and fail closed when absent — no silent `Guid.NewGuid()`
  fallback exists anywhere on the persisted-id path.
- `EfCoreOutboxPublisher<T>` / `EfCoreAuditSnapshotSink<T>` constructors take
  `IIdGenerator` as a required dependency.
- `SchedulerEngine` constructor gained an `IDistributedLock?` parameter for
  multi-replica mutual exclusion.

### Added
- `IIdGenerator` (`PubSoft.Core`) — client-side `long` id strategy seam;
  `SnowflakeIdGenerator` is the built-in 53-bit JS-safe implementation.
- `AddPubSoftIdGenerator` (`PubSoft.DependencyInjection`) — three
  registrations: explicit `workerId`, options delegate, and
  `PubSoft:IdGenerator:WorkerId` config binding. Missing/invalid worker id
  throws at registration; `TryAdd` yields to a host-provided generator.
- `LegacyIdMap` + `ConfigurePubSoftLegacyIdMaps()` — Guid→long migration
  shim: unique `(EntityType, LegacyId)` → `NewId` mapping, retireable after
  cutover.
- `ConfigEncryptionKeyRing` + `EncryptionKeyRingOptions` — built-in
  config-driven `IEncryptionKeyRing` (`ActiveKeyId` + `Keys:{id}=base64`);
  KMS-backed implementations still plug in through the contract.
- `IClientSignatureVerifier` + `ClientSignatureRequest`
  (`PubSoft.AspNetCore`) — signed client-credential seam: when the
  `X-Signature` header is present the host-registered verifier owns the
  signing protocol end to end (request material + body stream, not a hash);
  unsigned requests keep the plaintext `IClientCredentialVerifier` path.
- `AddCurrentSubjectAuditActor` — bridges `ICurrentSubjectAccessor` into
  `AuditActorContext` so resolved subjects flow into audit records with no
  mapping code.
- `SchedulerOptions.DistributedLocking` + `DistributedLockLease` — every due
  job acquires `pubsoft:sched:{jobName}` via the host `IDistributedLock`;
  enabled-but-unregistered skips all jobs (fail-closed).
- `RedisHealthCheck` + `AddPubSoftRedisCheck` — PING + latency probe for
  `/health` endpoints, mirroring `EfCoreHealthCheck`.
- `IdentityUserLogin` + `ConfigurePubSoftIdentityUserLogins()` — external
  login bindings (`LoginProvider`/`ProviderKey` → user) with a unique
  `(TenantId, LoginProvider, ProviderKey)` index and `ExtJson` extras.
- `HmacSignatureEncoding`/`HmacTimestampUnit` — `HmacValidationOptions`
  gains encoding (LowerHex/Base64) and timestamp-unit (Seconds/Milliseconds)
  profiles so both the `ClientSigner` wire format and hex/second peers
  validate.
- Per-cid/per-client JWT signing keys, configurable JWT claim dialect,
  identity lockout + `ExtJson`, EF encrypted-string conversion,
  `IEncryptionKeyRing` seam, audit `Detail` mapping.

### Changed
- All persisted `long` PKs enforce `ValueGenerated.Never`
  (`ApplySnowflakeIdConventions`) — EF never back-fills an identity/NEWID.
- `IdentityUser` lockout fields and `ExtJson` extension column added to the
  identity schema surface.
- Machine-token issuers validate per-cid signing keys when a
  `IClientSigningKeyProvider` resolves one.

### Docs / tooling
- `PUBSOFT037` — source `///` docs must be ASCII/English; zh-CN content
  ships through the `lib/{tfm}/zh-CN/` satellite IntelliSense pipeline
  (VS picks the file matching its UI language).
- `PUBSOFT038` — every public/protected member requires `///` docs; gated
  per package via `PubSoftDocDiscipline=full`. All 42 packages swept to
  zero violations (~1.5k members documented).
- `docs/host-integration-checklist.md` gains an *Identity generation*
  section; 11 package READMEs synced in both languages; docs index now
  lists governance + checklist entries.

## [0.1.0-alpha.11] — 2026-11-05

### Changed
- `EfCoreHealthCheck<TDbContext>`: base/abstract context types are now rejected at
  registration (`ArgumentException`) instead of failing health checks forever —
  pass the concrete `AddDbContext`-registered type. `IDbContextFactory<T>`-based
  contexts are supported.
- `IPubSoftModule`: `OnInitializationAsync`/`OnShutdownAsync` added (sync hooks
  bridge for compatibility); `ModuleOrchestrator` is async-first.
- `AddPubSoftMachineTokens`: `ITokenProvider` also registered as keyed service
  `"machine"` — resolve via `[FromKeyedServices(MachineTokenProvider.ServiceKey)]`
  when multiple providers coexist.

### Added
- `WebModuleContext` + `UsePubSoftModulesAsync` — web-host module lifecycle glue;
  `StartPubSoftModulesAsync` covers generic hosts.
- `MachineTokenOptions.IsValid` — issuer/audience/key-id hygiene, lifetime cap,
  256–1024-bit signing-key validation at startup.

### Docs / tooling
- Three-tier documentation governance + templates + change-trigger matrix.
- `LLMS.txt` AI-integration index; pre-commit gate scripts
  (`check-commit.sh`, `check-doc-drift.sh`, `verify-before-push.sh`).
