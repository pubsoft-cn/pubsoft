---
purpose: package-level hosting guide for PubSoft.Tokens
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Tokens

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Tokens/README.zh-CN.md)


`PubSoft.Tokens` obtains service tokens through `HttpClient`, caches them through `ICache`, and can add them to a named API client. It does not decide how a caller's identity maps to a service credential or whether an API operation is safe to replay.

## Registration

Register an `ICache` implementation and one or more named credentials. The example uses the process-local cache and is intended for development or a single process. Production hosts should register their approved cache and load endpoint credentials from a secret manager rather than source-controlled configuration.

```csharp
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Tokens;

services.AddPubSoftMemoryCache();
services.AddPubSoftTokens(options =>
{
    options.Credentials["billing-api-v1"] = new TokenCredential
    {
        Url = tokenEndpoint,
        Method = "POST",
        Body = JsonSerializer.Serialize(new
        {
            grant_type = "client_credentials",
            client_id = clientId,
            client_secret = clientSecret
        }),
        TokenPath = "access_token",
        ExpiryPath = "expires_in",
        Expiry = TimeSpan.FromMinutes(10),
        RefreshBefore = TimeSpan.FromMinutes(1),
        Timeout = TimeSpan.FromSeconds(5)
    };
});

services.AddHttpClient("billing-api")
    .AddTokenHandler("billing-api-v1");
```

POST bodies are sent as JSON. `TokenPath` and `ExpiryPath` are dot-separated JSON paths; dynamic expiry is read in seconds and never extends beyond configured `Expiry`. Token endpoint calls have their own `Timeout`. Credentials travel to `Url`, so non-loopback `http` endpoints are rejected at options validation; loopback stays exempt for local development and a per-credential `AllowInsecureUrl` opt-in covers deliberate exceptions. Keep credentials and token responses out of logs, and do not put secrets in URL user-info or query strings. The provider logs fixed failure events/status codes without attaching transport or JSON exceptions, since exception details can include endpoint URIs or response-derived data.

Token endpoints that authenticate the caller itself (client assertions, registry-specific headers) are covered by `TokenCredential.ConfigureRequest` — an optional hook applied after `Headers` are set and before the request is sent. It is set programmatically (configuration binding cannot produce delegates); for `private_key_jwt`-style auth, sign inside the hook with `PubSoft.Authentication.Jwt`'s `ClientAssertion.Sign`.

The host must register `ICache` before resolving the token provider. `AddTokenHandler`'s dependencies resolve lazily at first request; the handler registers a `StartupCheck` so hosts that opt into `AddPubSoftStartupValidation` (from `PubSoft.DependencyInjection`) surface a missing `ITokenProvider` at startup instead. Cache keys derive from the credential key, not the URL or client identity. Give each application/cache namespace a distinct credential key; when changing the identity represented by a key, version the key or remove its old cached token. Refresh is single-flight within each provider process; registering an `IDistributedLock` also coordinates refresh across instances, as described below. The token client's default HTTP handler does not follow redirects, so a 3xx response fails closed instead of forwarding credential-bearing requests; hosts that replace the primary handler must preserve this policy.

If a credential is selected but no non-empty token can be obtained, `TokenDelegatingHandler` throws `HttpRequestException` without sending the protected request. With no credential selected at all, the handler passes the request through unchanged; do not rely on that behavior for an endpoint that requires authentication.

## Configuration-driven registration

`AddPubSoftTokens(configuration)` (section name `Tokens` by default) binds the full wiring from configuration — the one-line replacement for hand-constructed credential literals:

```jsonc
{
  "Tokens": {
    "Credentials": {
      "billing-api-v1": {
        "Url": "https://identity.example.com/oauth/token",
        "Method": "POST",
        "Headers": { "X-Client-Id": "client-a", "X-Client-Secret": "…" },
        "Body": "grant_type=client_credentials",
        "TokenPath": "access_token",
        "ExpiryPath": "expires_in",
        "RefreshBefore": "00:01:00",
        "Timeout": "00:00:05"
      }
    },
    "Handler": { "DefaultCredentialKey": "billing-api-v1" }
  }
}
```

```csharp
services.AddPubSoftTokens(configuration);   // or (configuration, "Identity") for a custom section
```

Registration fails closed at assembly time — not first request — when the section yields zero credentials, when `Handler:DefaultCredentialKey` names no configured credential, or when an explicitly configured value is unparseable (a malformed `Timeout` is a misconfiguration, not a default). Endpoint reachability is a runtime concern and there is **no fallback semantics**: when the endpoint refuses or is unreachable the fetch fails, and a host that wants self-signed migration posture chooses that registration explicitly in its own composition root — the library never silently substitutes one trust model for another. `TokenCredential.ConfigureRequest` (client assertions and other signed caller authentication) stays programmatic-only because configuration cannot produce delegates; hosts needing it keep the programmatic registration for that credential. Binding uses explicit reads — the reflection configuration binder is not referenced, keeping the package AOT-safe. Secrets still belong in a secret manager rather than source-controlled configuration; configuration binding changes *where the wiring lives*, not where secrets should.

## Per-Request Overrides

Credential and header settings may be overridden on an individual request:

```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, "/invoices")
    .SetTokenCredentialKey("billing-api-v1")
    .SetTokenHeaderName("Authorization")
    .SetTokenHeaderPrefix("Bearer ");
```

Without explicit opt-in, a 401 response is returned and no token refresh/replay is attempted. For an operation whose endpoint is confirmed safe to repeat, opt in on that request:

```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, "/invoices")
    .EnableTokenUnauthorizedRetry();
```

The handler invalidates the cached token and retries at most once. When opted in, it buffers the request content in memory to make the retry possible. Only use this for operations whose application semantics are idempotent, and keep replayable request bodies bounded. If refreshing fails, the original 401 is returned and no second request is sent.

## Distributed Refresh Coordination

Single-flight refresh is process-local by default. When an `IDistributedLock` is registered in the container (the Redis caching package registers `RedisDistributedLock`), `HttpTokenProvider` automatically coordinates refresh across instances: the winner holds the lock through the endpoint fetch and cache write, while contenders wait and then read the winner's cache write. Contenders that wait a full lease without a fresh token appearing fail closed (null) rather than duplicate-fetching. Without a distributed lock, each process refreshes independently.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `TokenServiceCollectionExtensions`
- `PubSoft.Tokens`: `HttpTokenProvider` `ITokenProvider` `MachineTokenCredential` `MachineTokenOptions` `MachineTokenProvider` `TokenCredential` `TokenDelegatingHandler` `TokenHandlerOptions` `TokenManagerOptions` `TokenRequestOptions`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftMachineTokens` |
| `AddPubSoftTokens` |

**(options & records)**

`AllowInsecureUrl`, `AllowUnconfiguredCredentials`, `Audience`, `Claims`, `ConfigureRequest`, `Credentials`, `DefaultCredentialKey`, `DefaultHeaderName`, `DefaultHeaderPrefix`, `Expiry`, `ExpiryPath`, `Headers`, `InnerHandler`, `Issuer`, `KeyId`, `Lifetime`, `Method`, `RefreshBefore`, `SigningKey`, `Timeout`, `TokenPath`

<!-- pubsoft:api-surface:end -->

## Verification

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~TokenTests
bash scripts/verify-package-consumer.sh
```

Tests cover token caching, dynamic expiry, concurrent refresh within one process, in-process distributed-lock coordination across provider instances, redirect refusal, endpoint timeout/cancellation, fail-closed missing tokens, endpoint exception log redaction, and the request-level 401 opt-in. They do not validate a production secret manager, shared cache isolation, Redis/multi-process lock behavior, or endpoint idempotency.

## Self-signed machine tokens

`MachineTokenProvider` issues HS256 access tokens locally (via `PubSoft.Authentication.Jwt`) and caches them per credential key until `Lifetime - RefreshBefore` — the standard machine-to-machine credential when no external STS is involved. The token cache has a fixed distinct-key capacity; at capacity token issuance still succeeds but the new key is not cached. Compose with `TokenDelegatingHandler` for outbound `HttpClient` Bearer injection.

```csharp
// Binds Jwt:Issuer / Jwt:Audience / Jwt:SecretKey (SigningKey is accepted as an alias)
// plus optional KeyId, Lifetime, RefreshBefore, and Credentials; validated at startup.
services.AddPubSoftMachineTokens(configuration);
```

Issuer and audience are compared ordinally (case-sensitive) against the validator's
`ValidIssuer`/`ValidAudience`, so signers and validators must read the same configured
values — never hardcode literals on one side. The signing key must hold 256–1024 bits
of key material; keep production keys in a secret manager, not source-controlled config.

Key text follows the shared configuration-encoding contract (`JwtSigning.ResolveSymmetricKeyBytes`):
a `base64:` prefix decodes the remainder as Base64 key material — the lossless shape for
full-entropy binary keys — while a bare value is the raw UTF-8 key text itself. Bearer
validation (`Jwt:SecretKey` in `PubSoft.Authentication.Jwt.AspNetCore`) resolves the same
contract, so one logical shared secret passes through signing and validation unchanged —
the example below is correct wiring, not a trap.

For the migration matrix, rollout order, and public golden vectors, see [Machine-token symmetric-key migration](../../../docs/machine-token-key-migration.md).

For explicit options instead of configuration binding:

```csharp
services.AddPubSoftMachineTokens(o =>
{
    o.Issuer = "orders"; o.Audience = "inventory";
    o.SigningKey = configuration["Jwt:SecretKey"]!;
    o.Credentials["inventory"] = new MachineTokenCredential { Claims = { ["caller_type"] = "Machine" } };
});
```
When both an HTTP provider and machine tokens coexist, resolve the local issuer deterministically via keyed DI: `[FromKeyedServices(MachineTokenProvider.ServiceKey)]` (`"machine"`).

