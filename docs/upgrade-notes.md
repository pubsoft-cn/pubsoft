---
purpose: Per-version upgrade friction notes for downstream consumers.
audience: PubSoft consumers upgrading between versions.
owner: PubSoft maintainers
last-reviewed: 2026-12-21
---

# Upgrade Notes

## Version streams

| Stream | Where | For |
|---|---|---|
| `0.1.0-alpha.*` | nuget.org + internal feed | external consumers, releases |
| `0.1.0-dev.yyyymmdd[.n]` | internal feed only | internal iteration; never on nuget.org |

Consumers on `dev.*` need the internal feed in `packageSources` **and** a `packageSourceMapping` entry for `PubSoft.*`. A global `*` mapping to nuget.org silently filters the internal feed: restore then reports NU1102 "version not found" without saying the package was filtered by source mapping. Check the mapping before assuming the package was not published.

Right after a push, an NU1102 may also be stale-cache jitter: retry with `dotnet restore --no-cache` before debugging anything else.

## 0.1.0-alpha.32

- **Breaking (compile-time): registration and pipeline extension entry points flattened to exact package-name namespaces.** DI registration and pipeline extensions previously lived in a mix of package-root and sub-namespace homes (about 15% irregular), forcing consumers to memorize per-package exceptions. They now uniformly live in the exact package-name namespace — e.g. the OAuth provider registrations moved from `PubSoft.OAuth` into `PubSoft.Authentication.OAuthProviders`, and the ASP.NET registration helpers sit directly in `PubSoft.AspNetCore`. Implementation types keep their internal organization; only the extension entry points moved. Migration is mechanical: where the build reports a missing extension method, replace the importing using with the package-name namespace of the package you are consuming. Every per-type move is recorded as a suppression entry in that project's `CompatibilitySuppressions.xml`, which doubles as the authoritative breaking-move manifest for binary middle layers.
- **Behavioral fix: per-exception status codes and machine-readable error codes now survive the exception pipeline.** `DomainException` gains an optional `Code` property, and both exception-mapping paths honor it together with the per-exception `StatusCode`. Previously `GlobalExceptionHandler` silently dropped the exception-level status code, flattening every domain error to a single shape — consumers who implemented workarounds for the flattened shape should re-evaluate them, and clients can now branch on the stable `Code` vocabulary instead of parsing message text.
- **Additive adoption recommended: `DevSurfaceGuard` startup probe.** Hand-rolled `/dev/*` endpoints that bypass the `MapDevelopmentOnly*` helpers are structurally reachable in production — a silent scaffold-leak accident class. Wire `DevSurfaceGuard.Enforce(app, app.Environment, builder.Configuration)` after all endpoint mapping and before `app.Run()`: outside Development, any endpoint under the dev surface fails the host at startup unless explicitly opted in via `PubSoft:DevEndpoints:Enabled`; Development logs the surface as informational; opted-in environments emit a verify-intent warning so a forgotten opt-in does not masquerade as a decision. Grep your host for `/dev/` endpoints before shipping — anything ungated is a finding.

## 0.1.0-alpha.31

- **Breaking behavioral: permission module auto-registration fails closed.** Hosts calling `AddPermissionModuleAutoRegistration()` previously got log-and-continue registration against the first registered sink. Startup now aborts when no sink is registered or registration fails, and every registered sink is invoked in dependency-injection order. In an embedded identity topology, register the client-provisioning hosted service before the auto-registration service (hosted services start in DI registration order, and `HostOptions.ServicesStartConcurrently` removes that guarantee), or make the sink ensure the client row inside `RegisterAsync`. Standalone hosts whose request-path enforcement does not read the registration surface (claims-carried tokens) may opt into `FailureMode = Warn` deliberately — with monitoring plus a restart/retry/reconciliation path, because the registrar runs once at startup.
- **Sink implementers: client-scoped batches fail closed until the context overload is implemented.** The legacy module-list overload keeps receiving empty-client batches through the default adapter, so existing sinks remain binary compatible. Override `RegisterAsync(PermissionModuleRegistrationContext, …)` before enabling client-scoped discovery; otherwise client-scoped batches throw rather than being persisted into the wrong namespace.
- **Behavioral: discovered `AvailableFlags` now include requirement bits.** Flags referenced only through `RequirePermission` usage merge into the discovered module keyspace instead of being absent from administration surfaces.

- **Schema migration is mandatory for every existing audit persistence consumer — independent of capture intent.** `AuditLogRecord` gains nullable `RequestBody`/`ResponseBody` `text` columns, and EF `INSERT` statements carry every mapped column whether or not capture is enabled. Deploying against an unmigrated schema does not break business requests, but every audit insert fails and rows stop accumulating — the only signal is one `Audit finalization failed` warning per request. Adding nullable columns is backward compatible with the old binary, so the safe order is: apply the host-owned migration first, then deploy the upgrade. Capture itself remains opt-in (`CaptureRequestBody`/`CaptureResponseBody` default off): migration adds the columns, never new data.
- **Behavioral: evidence-free successful requests stay suppressed unless the endpoint opts in.** The new `[AuditRowRequired]`/`RequireAuditRow()` metadata exists for RPC-style operations whose evidence does not live in the EF tracker; nothing changes for endpoints that do not declare it.

- **Behavioral: the docs catalog embeds bounded CLR type schemas by default.** `schema`/`responseSchema` payloads expose CLR type/property/enum names with explicit truncation markers. Review non-development exposure with that sensitivity in mind, or set `IncludeTypeSchemas = false`; auth labels for host custom filters honestly remain `unknown` unless mapped through `ApiDocsOptions.AuthDetector`.
- **Breaking behavioral: Edge OpenAPI paths are namespaced by default.** New hosts now expose the document at `/edge/openapi.json` and Swagger UI at `/edge/docs` instead of `/openapi.json` and `/docs`, avoiding collisions with `PubSoft.AspNetCore.Docs` and host-owned OpenAPI surfaces. Explicit `Edge:OpenApi:DocumentPath`/`UiPath` configuration is unaffected; update reverse-proxy rules and client documentation bookmarks that relied on the old defaults.
- **Behavioral: Edge OpenAPI schemas are corrected rather than renderer-compatible guesses.** Credential-in-body is described through `x-edge-auth` instead of invalid `apiKey in: body` security schemes, params `required` now means serializer-required wire presence, nullable metadata is emitted, schema ids are collision-safe, and examples are deterministic. Consumers scraping the document should migrate to `x-edge-methods`/`x-edge-auth` rather than relying on standard security-scheme inference.
- **Behavioral: `apigen.mjs` is strict about wire parameters.** Framework-injected `Special`/`Services` parameters no longer appear as generated query inputs. Generation supports only `Query`/`Body`/`Path`; catalogs carrying `Header`, `Form`, `FormFile`, `Custom`, or ambiguous `ModelBinding` parameters now fail with the offending endpoint instead of emitting a client with the wrong wire shape. ASP.NET route constraints such as `{id:long}` are normalized out of generated wire paths, with path arguments typed from catalog metadata and URL-encoded. TypeScript object-valued query inputs are recursively serialized into ASP.NET model-binding keys rather than one scalar object value. Mark query/body/path parameters explicitly where that is their real contract; endpoints needing other binding mechanisms still require a hand-written or extended client. `apihandoff.mjs` likewise omits non-wire parameters from transport facts while preserving genuine binding-source labels.

- **Behavioral tightening: direct RSA bearer keys must export a valid public half.** `RsaSecurityKey` candidates passed directly to bearer validation were previously accepted whenever private-key export threw — treated as proof of public-only material. Screening now requires an explicit valid public-half export, so keys from providers that can export neither half are rejected instead of admitted on ambiguous evidence. Standard JWKS/certificate-chain validation is unaffected; if you pass provider keys directly, verify the public half exports before upgrading.
- **Behavioral: structured log context values under credential-shaped keys now render as `***` in every sink.** The redaction applies to normalized keys (`password`, `secret`, `token`, API/sign/session keys, `authorization`/`cookie`, verification codes, tickets, and related suffixes). Dashboards, alerts, or dev tooling reading those context values no longer resolve them; free-form message text is unchanged.
- **Adoption recommended: fixed-window Edge sessions and new security metrics.** Hosts whose backend token lifetime must bound session lifetime can now register fixed-window sessions first-class (`AddEdgeInMemoryFixedWindowSession`/`AddEdgeFixedWindowSession<TStore>` or `SlidingRenewalEnabled = false`) instead of private store surgery — sliding renewal remains the default, so upgrading alone changes nothing. Three new metrics are worth wiring into alerting: `pubsoft.security.redis.refresh_token.save_retry_exhausted`, `pubsoft.security.redis.refresh_token.subject_index_recovered_families`, and `pubsoft.authentication.jwt.jwks.fetch_failures`.

## 0.1.0-alpha.30

- **Breaking: re-soft-deleting an already-deleted row throws.** Flows relying on idempotent re-removal previously got a false-success no-op; they now fail loudly. If removal can legitimately be re-applied, check the deletion state first or catch the exception deliberately - do not blanket-swallow it, the throw is the guard working.
- **Breaking behavioral: parameterless `UsePubSoftAudit()` inherits configured options.** Hosts that mounted audit explicitly with no arguments previously ran on all-default capture flags regardless of their `AddPubSoftAudit` configuration. If your capture behavior changes after upgrade, your explicit mount was silently misconfigured all along - pass the options you actually intend.
- **Behavioral: startup validation may now fail hosts that were silently broken.** The audit persistence validator rejects unmapped audit entities and unreceivable `ISaveChangesHook` registrations; the canonical permission registration validates the accessor/tenant/grant chain at startup. A host failing to boot after upgrade was misconfigured before - it just never told you. Each failure message names the exact missing registration.
- **Compile-time: embedded analyzers emit new warnings (PUBSOFT063-066).** The enforcement travels inside the nupkgs, so upgrading alone can surface warnings in consumer builds: DbContext interception discipline, audit mapping coverage, permission module keys. All are Warning severity and all describe real latent misconfiguration - prefer fixing over suppressing; where a suppression is genuinely correct, use the standard `#pragma`/`SuppressMessage` paths so the decision stays visible in review.
- **JWT startup diagnostics warn on symmetric keys without `KeyId`.** Half-configured kid pinning previously produced valid-signature 401s that resisted diagnosis. Set `KeyId` explicitly or acknowledge the warning - silent ignore re-creates the trap.
- **Additive adoption recommended: `UsePubSoftMemberScope` and `MapDevelopmentOnly*`.** If your host hand-rolls member-scope middleware, replace it - the framework middleware eliminates claim-source drift between write attribution and read filtering. If you map dev-token or diagnostic endpoints on minimal APIs, move them behind `MapDevelopmentOnlyGet`/`MapDevelopmentOnlyPost` so production deployments structurally cannot expose them. Grep your host for `/dev/` endpoints before shipping - anything ungated is a finding.
- **Dependency floor: Microsoft extensions group is 10.0.16.** Central-pinning consumers should keep pace; no code changes required.

## 0.1.0-alpha.29

- **Breaking: the fine-grained `EdgeErrorCodes` alias constants are deleted.** Twenty-two aliases collapsed onto the coarse wire values (`NonceReused`/`SessionKeyExpired`/`SignatureInvalid` were indistinguishably `"10401"`), so branching on them never worked. Wire payloads are unchanged - top-level `code` values are identical and `subCode` is additive. Migration: use the coarse constants (`BadRequest`/`Unauthorized`/...) for categories and branch programmatically on the new stable `EdgeSubCodes` vocabulary (`edge.session-invalid`, `edge.nonce-reused`, ...), client-side via `EdgeRpcException.SubCode`. The full per-code remediation table is in the Edge README.
- **Breaking (direct construction only): `EdgeRpcException` constructor re-shaped** (CP0002-suppressed). Catch-only consumers are unaffected; direct constructions use the expanded optional-argument form carrying `subCode`/`subMessage`.
- **Behavioral: edge rate limiting is anti-partitioned.** Per-IP aggregate ceilings now sit above per-client partitions - traffic that rotates many clientIds from one IP no longer multiplies quota, and over-capacity identity cardinality collapses into a shared overflow bucket. Legitimate hosts behind shared egress/NAT should review `PerIpPermitLimit`/`PerIpFailurePermitLimit` and the partition capacity options against their real client cardinality.
- **Behavioral: edge envelopes are size-capped before parsing.** `EdgeGatewayOptions.MaxEnvelopeBytes` defaults to 1 MiB; oversized requests fail with `10413`/`edge.payload-too-large`. Raise the cap deliberately if you legitimately serve larger envelopes.
- **Security behavior: remote edge sign-key and JWKS retrieval are bounded.** `RefreshOnMissTimeout` constrains the actual fetch; an initial registry outage now reports `Degraded` through `IEdgeSignKeyPoolStatus` - wire it into readiness if you have not. JWKS fetches are single-flight with failure negative-caching, so identity-provider outages degrade differently: expired entries serve stale-while-revalidate shaped by the existing lifetime rules rather than synchronously waiting per request.
- **Behavioral: nonce presence is validated before signature verification.** A signed-scheme request missing its nonce now reports `edge.missing-nonce` instead of the misleading `edge.invalid-signature` the canonicalization mismatch produced. Top-level code stays `10401` either way.
- **Security contract: `AesEncryptor` input must be high-entropy key material.** This was always the design contract and is now documented explicitly - single-round SHA-256 length-normalization is not a password KDF. If you pass human/memorable strings, migrate to `GenerateSecretKey()`-grade keys stored in secret management, or move to `AesGcmEncryptor` for new designs. Existing ciphertexts remain decryptable; the derivation is unchanged.
- **Dependency floor: transitive `Microsoft.Bcl.Cryptography` is pinned to 10.0.16** (CVE-2026-128145) and the pin is promoted into the affected nuspecs, so consumers restore the patched version automatically. No action required; consumers central-pinning their own graph should keep the floor.

## 0.1.0-alpha.28

- **Breaking: JWT issuer/key APIs are crypto-agile rather than RSA-shaped.** Issuer ring entries now use `IJwtPublicSigningKeyMaterial`; `JwtSigning` issue/validate/JWKS export overloads and `ClientAssertion.Sign` use the algorithm-neutral interfaces; `ClientAssertionPublicKey` is an immutable public-JWK snapshot rather than an `RSAParameters` record. Consumers using the documented DI/high-level flows generally only recompile; direct RSA-shaped construction must migrate to the interfaces. The exact compatibility suppressions are intentional alpha API breaks.
- **Behavioral: bearer/Dual asymmetric algorithms remain RS256-only by default.** ML-DSA-44/65/87 must be explicitly added to `AllowedAsymmetricAlgorithms`/`AllowedAlgorithms`. Keys are resolved by exact `kid` + `alg`; cross-algorithm reuse, private/symmetric JWK material, undefined JWK extension members, malformed AKP keys, and implicit fallback fail closed.
- **Breaking behavior: Dual AuthServer audience validation is required by default.** `AuthServer:Audience` must be configured exactly; registrations that previously omitted it now fail instead of accepting tokens issued for other APIs. The only compatibility escape hatch is the explicit dangerous `AuthServer:AllowUnvalidatedAudience = true` opt-in.
- **Security behavior: remote AuthServer JWKS retrieval is bounded and hardened.** Responses are capped at 256 KiB and 64 unique keys, duplicate key ids fail closed, caller cancellation is propagated, user info/fragments are rejected, and fetch-failure logs redact query/user-info/fragment material.
- **Behavioral: issuer ring `ActiveKeyId` uses ordinal exact matching.** Directly constructed key-ring dictionaries with non-ordinal comparers can no longer make the active key resolve to null or match a different key id spelling.
- **Additive: ML-DSA issuance, validation, and AKP JWKS are available on capable runtimes.** Linux requires OpenSSL 3.5+; do not infer support from the target framework. Follow the staged rollout, token-size validation, and retirement order in [JWT Post-Quantum Migration](jwt-pqc-migration.md) before enabling it.
- **Behavioral/compatibility: remote OIDC JWKS still accepts RSA keys with omitted optional `alg` metadata.** The consumer derives RS256 from the RSA key type as before; new publishers should still emit explicit `alg`. Static JWKS remains strict.
- **Additive:** bearer startup diagnostics now expose the exact asymmetric allow-list and, when ML-DSA is enabled, the runtime `MLDsa.IsSupported` probe as `jwt-asymmetric-algorithms`/`jwt-mldsa-platform` entries. Dual AuthServer registration exposes the corresponding `jwt-authserver-*` entries, and hosted `MapPubSoftJwks()` logs the public key count and published algorithms at map time.
- **Dependency compatibility: StackExchange.Redis is 3.5.0.** PubSoft itself does not implement the Redis interfaces or use the changed Sentinel/pub-sub/transaction paths, and its Redis integration suite passes. Consumers with their own `IConnectionMultiplexer`/`IDatabase*`/`IServer` decorators or hand-written fakes must add the new interface members; `HashSlot("key")` can also become ambiguous on C# 12 or earlier. See the upstream 3.5.0 upgrade notes before upgrading consumer test doubles.

## 0.1.0-alpha.27

- **Breaking: symmetric JWT keys are Base64-encoded key material.** `JwtSigning.ImportSymmetricKey(keyId, string)` now decodes Base64 and measures the decoded bytes; previously it consumed raw UTF8 text, so the 256-bit floor measured characters rather than entropy. Re-encode legacy text keys (`Convert.ToBase64String(Encoding.UTF8.GetBytes(text))`) - note this changes the effective key bytes, so previously issued tokens stop validating; plan a key rotation when upgrading.
- **Breaking: Alipay response signature verification is mandatory.** Missing `PlatformPublicKeyPem` (`NO_PLATFORM_KEY`) or a missing `sign` field (`SIGN_MISSING`) now throw instead of silently skipping verification. Configure the platform public key before upgrading; channels that never set it were already unverified - they now fail visibly.
- **Breaking: MQTT pins protocol version 5.0 and validates options at construction.** Brokers restricted to MQTT 3.1.1 refuse the connection (persistent-session options were silently inert without the pin). Malformed `BrokerUri` schemes and negative reconnect delays now throw immediately rather than surfacing as connection-loop behavior.
- **Breaking (direct construction only): two constructor changes, both CP0002-suppressed.** `JwksKeyProvider` now takes `IHttpClientFactory`; `OutboxAuditSnapshotSink<TDbContext>` is built from `DbContextOptions<TDbContext>` + `IServiceProvider`. DI registration (`AddPubSoftDualJwtAuthentication`, `AddPubSoftAuditOutbox`) is unaffected.
- **Behavioral: AMQP connection recovery is delegated to the client.** While the connection is down, publishes fail fast (the outbox retries) instead of handwritten reconnection racing the client's recovery; subscriber consumers heal in place including topology. No action required - except note that `ReconnectDelay` now only governs initial establishment and independent-channel rebuilds, not routine disconnects.
- **Behavioral: RateLimiter is a true sliding window.** Fixed-window boundary double-bursts are gone; quotas may admit fewer requests than the old implementation at window edges, and 429 `Retry-After` values are exact rather than conservative. Re-tune quotas that were calibrated against the boundary burst.
- **Behavioral: explicit middleware mounts now win over auto-mounts.** If you both `Add*` and `Use*` the audit/request-save-changes middleware, the `Use*`-time ordering and options now actually apply (previously the auto-mounted instance ran first with the Add-time options). Hosts that unknowingly relied on the inverted precedence should review their pipeline order.
- **Additive:** `AddPubSoftAudit`/`AddPubSoftRequestSaveChanges` auto-mount their middleware through `IStartupFilter`; `Use*` without the services logs a startup warning; PUBSOFT039 compile-time analysis warns on missing Add/Use pairings.

## alpha.23 -> alpha.26 correctness hardening waves

- **Breaking: unconfigured machine credential keys are refused.** Hosts relying on empty-claim tokens for unknown keys must set `MachineTokenOptions.AllowUnconfiguredCredentials = true` - preferably configure the keys properly instead.
- **Breaking: DingTalk non-2xx responses now fail.** Verify webhook availability in staging; deliveries previously reported as successful through failing proxies will now surface as failures and retry.
- **Breaking: malformed `expires_in` fails the token fetch.** Token endpoints returning non-positive or string-typed expiry values were already broken in practice - they now fail visibly instead of being cached.

- **Breaking: credential-bearing clients no longer follow redirects.** If a webhook or OAuth endpoint legitimately redirects, configure its final URL - the redirect is no longer followed automatically (this is what prevents credential replay to attacker-controlled origins).
- **Breaking: Redis lock keys must not contain `{` or `}`.** Hosts passing brace-containing keys must rename them; such keys never had correct Cluster co-slot behavior.
- **Behavioral: capacity bounds are now enforced.** Memory state store, scheduler overlap guards, circuit breaker host tracking and cache internals cap their growth - see the changelog for exact caps and degradation modes; workloads relying on unbounded growth will now fail or degrade explicitly.

- **Breaking: Edge signed requests enforce single-use nonces.** Hmac/Md5 requests must carry a `nonce`; replays inside the signature window are rejected. Register `INonceStore` in the host (e.g. `MemoryNonceStore` for single-node, or a distributed implementation for multi-node gateways) - signature verification fails closed when no store is registered. Edge clients already send nonces when using recent SDK versions; verify older custom clients include the field.
- **Breaking: member-scope writes fail closed when no member is bound.** Flows that previously relied on writing `MemberId = null` rows while member scoping was active must either bind the member context or explicitly operate outside member scope.
- **Breaking: `EfCoreAuditSnapshotSink` constructor changed.** Direct construction is unusual (DI registration via `AddPubSoftEfCoreAuditPersistence` is unaffected); the behavioral change matters more - audit writes no longer commit foreign tracked changes, so flows that accidentally depended on that side effect must save their own unit of work.

- **Breaking: outbox event contract keys are now mandatory.** `IOutboxPublisher.PublishAsync` requires the explicit `eventType` argument - the CLR full-name fallback is gone. Consumers matching inbox routing on CLR type names must migrate to the stable keys (audit snapshots use `pubsoft.auditing.snapshot.v1`) or drain the outbox before upgrading.
- **Breaking (behavioral): MQTT inbox acknowledgement is now manual.** `MqttInboxSubscriber` disables MQTTnet auto-ack and acknowledges only after inbox admission plus handler completion. Handler failures now cause broker redelivery instead of silent loss - consumers that relied on the previous drop-on-failure behavior must handle redeliveries (inbox dedup makes them safe).
- **Edge envelope wire format pinned.** `EdgeAuthScheme` members serialize as `hmac`/`session`/`none`/`md5` regardless of serializer naming policy; the new source-generated envelope path is byte-identical to the reflection path. Consumers parsing scheme names case-insensitively are unaffected.
- **Logging sink failure behavior changed.** A sink throwing on consecutive batches is now quarantined with doubling backoff instead of retried every batch; skipped batches are dropped. Hosts depending on every-batch retry for a flaky sink should monitor `GetSinkStates()`.
- Redis refresh-token family consumption fixed for Redis Cluster: missing token records can no longer be recreated by a consume race.
- HTTP resilience: 429/408 retries remain opt-in; valid `Retry-After` is honored as a floor within the total timeout budget; rolling failure-ratio circuit mode is opt-in.
- AMQP/MQTT reconnect delays now carry +-20% bounded jitter by default (`ReconnectJitterRatio`, set 0 for the previous fixed cadence).

## post-alpha.16 hardening (external audit wave)

- **Scoped delete tightens (R1).** Under a tenant/member scope, deleting an entity whose `TenantId`/`MemberId` is null now throws like any other out-of-scope write - previously null scope ids bypassed the delete guard and scoped callers could hit host-shared rows.
- **Audit query fail-closed (R2).** `AuditLogQueryService.GetListAsync` no longer treats a missing tenant context as platform admin: cross-tenant reads now require the explicit `includeAllTenants: true` parameter (new optional arg - signature-compatible, semantics change).
- **Encryption migrator hardened (R5/R6).** `MigrateAsync` returns `EncryptionMigrationReport` (was `Task<int>`); undecryptable values are skipped and counted, never silently re-encrypted as plaintext - `treatUndecryptableAsPlaintext` remains as a dangerous opt-in; updates compare-and-swap on the original value so concurrent writers are skipped.
- **Diagnostics cannot crash startup (R7).** `EncryptionStartupDiagnostics` converts every probe failure into an Error entry; `StartupDiagnosticsHostedService` isolates provider exceptions into per-provider Error entries.
- `StartupDiagnosticsCollector.ToJson()` now serializes via System.Text.Json (R3) - control characters in provider details stay parseable.

## alpha.15 -> alpha.16

- **Breaking (silent): `AuditMiddlewareOptions` capture flags default off.** `CaptureClientIp`, `CaptureUserAgent`, `CaptureActor` were added in alpha.15 as privacy-first opt-ins and default to `false`. `new AuditMiddlewareOptions()` therefore writes audit rows without ClientIp/UserAgent/Subject - a silent forensic-data loss for upgrading consumers. `UsePubSoftAudit` now logs a startup warning when all three flags are off; set the flags explicitly to restore capture.
- `UsePubSoftCorrelationId()`/`UsePubSoftAudit()` forwarded a possibly-null options object to `UseMiddleware` and crashed host startup (alpha.15). Fixed in alpha.16 with the SecurityHeaders null-guard pattern; PUBSOFT055 flags the pattern.
- `AesGcmEncryptor.Decrypt` now throws `PubSoftDecryptionException` (a `CryptographicException` subclass carrying `Reason`/`KeyId`). `catch (CryptographicException)` still matches; `Assert.Throws<CryptographicException>` in tests and exact-type checks do not.

## alpha.13 -> current

- `System.IdentityModel.Tokens.Jwt` floor raised to **8.23.0**. Consumers pinning lower in CPM hit NU1109 until their pin is raised.
- `PubSoft.Edge.Host` is not a real package id (never shipped). Remove stale `PackageVersion` entries; CPM does not warn on unused declarations.
- CPM does warn on missing declarations (NU1010): every `PackageReference` needs a `PackageVersion` entry.
- New public surface: `AddPubSoftStartupDiagnosticsHostedService` (logs posture at startup), `MapPubSoftStartupDiagnostics` (JSON endpoint, opt-in). Package-level posture providers ship in `PubSoft.AspNetCore` (process-local nonce store), `PubSoft.Caching.Redis` (missing multiplexer), `PubSoft.Authentication.Jwt.AspNetCore` (empty audience).

## Audit persistence migration (audit-store retirement path)

PubSoft already ships the full EF audit-persistence stack inside `PubSoft.EntityFrameworkCore` — a dedicated `Auditing.EntityFrameworkCore` package is not required.

| existing audit-store piece | PubSoft replacement |
|---|---|
| AuditLog table | `AuditLogRecord` — superset fields (Id Snowflake, TenantId, StartedAt, HttpMethod, RequestPath, ClientIp, UserAgent, SubjectId/Name, IsAdministrator, Success, StatusCode, FailureCode, DurationMilliseconds, Category, Action) |
| EntityChange table | `AuditEntityChangeRecord` + `AuditChangeCaptureHook` (captures before SaveChanges) |
| write service | `EfCoreAuditSnapshotSink` — writes snapshot + changes atomically |
| archive/cleanup | `AuditRetentionCleanup`, `ArchiveStartedBeforeAsync` |
| schema/mapping | `ConfigurePubSoftAuditPersistence` — UTC ticks, ValueGenerated.Never |
| query | `AuditLogQueryService` |

Wiring:

```csharp
services.AddPubSoftEfCoreAuditPersistence<YourDbContext>();
// DbContext.OnModelCreating:
modelBuilder.ConfigurePubSoftAuditPersistence();
```

Stays host-side: DTO/controller/query endpoints and any per-service bus publishing.
