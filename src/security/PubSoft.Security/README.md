---
purpose: package-level hosting guide for PubSoft.Security
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-11
---

# PubSoft.Security

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/security/PubSoft.Security/README.zh-CN.md)

Generic security primitives, zero package dependencies — password hashing, PII masking, HMAC replay protection, and a bounded in-process rate limiter.

## Password Hashing

```csharp
var hash = PasswordHasher.Hash(password);                 // PBKDF2-HMAC-SHA256, random salt
var result = PasswordHasher.VerifyAndRehash(password, storedHash);
if (result.Succeeded && result.ReplacementHash is { } next)
    SaveUpgradedHash(next);                               // host persists in its own transaction
```

PBKDF2-HMAC-SHA256 with a random 16-byte salt and 600,000 default iterations. `VerifyAndRehash` also verifies supported legacy formats (unsalted SHA-256, low-work-factor hashes) and returns `ReplacementHash` so callers can transparently upgrade stored values — persist it in the same transaction as the sign-in update. The helper does not load users, update a security stamp, or count failed attempts.

## PII Masking

`DataMaskingService` masks values for logs and diagnostics with validated visible-length options. It is not anonymization and never substitutes for access control; a configured visible region that would expose an entire short input masks the whole input instead.

## HMAC Replay Protection

`HmacSignatureValidator` verifies `method`/`path+rawQuery`/`timestamp`/`nonce`/`bodyHash` signatures with constant-time comparison. The nonce is reserved via `INonceStore` **only after** the signature verifies; `MemoryNonceStore` is bounded and process-local — multi-instance deployments register a distributed implementation (`PubSoft.Security.Redis`). Expired nonces are swept on writes at a five-minute cadence as well as at capacity, so a burst of short-lived entries does not linger until the hard cap.

## Rate Limiting

`RateLimiter` is a bounded single-process sliding-window limiter with atomic per-identifier accounting. It uses the standard weighted approximation `previous_window * (1 - elapsed/window) + current_window` over per-identifier frames and admits a request only when that request still fits the weighted quota — boundary double-bursts are rejected without storing per-request timestamps. A rejection's `ResetTime` is the exact decay-based earliest admission — solved across frame rollover when the in-frame count alone overfills the quota — so `Retry-After` is precise rather than a conservative frame end. Not cluster-wide — use a gateway or reviewed distributed implementation for shared quotas. Invalid identifiers and capacity exhaustion fail closed.

## Refresh Token Families

`RefreshTokenFamilyService` rotates opaque refresh tokens within a family: each presented token is consumed atomically and a successor is issued, keyed by SHA-256 hash — raw tokens never persist. The hash-only successor record is persisted before the presented token is consumed, so a successor-save failure leaves the original token retryable instead of making that retry look like reuse. Presenting an already-consumed token is treated as a leak signal and revokes the **entire family** (`RefreshRotationVerdict.ReuseDetected`); revoked families fail closed on any further rotation. If consume then reports reuse/revocation, or the process crashes between the two store operations, an unreturned successor record can remain until its expiry; its raw token is unknown, reuse revocation still prevents it from being usable, and the residue is bounded by the token TTL. A crash after a successful consume remains a distributed exactly-once boundary — rotation cannot be replayed because raw successor tokens are never stored. Families carry an absolute `FamilyMaxLifetime` deadline independent of per-token `TokenLifetime`; `RevokeSubjectAsync` revokes all known families of a subject (logout everywhere). Revocation markers are themselves bounded: custom store callers must keep their `until` deadline at or beyond the family expiry of every live token, or a revoked family can become usable again when the marker expires first. `AddPubSoftMemoryRefreshTokenFamily` registers the bounded in-process store — single-instance only; register a shared `IRefreshTokenFamilyStore` (e.g. `PubSoft.Security.Redis`) for multi-instance deployments, and note that in-process state does not survive restarts.

## Token Denylist

`ITokenDenylist` is the revocation source of truth: `DenyAsync` records a token id (`TokenDenyIds.ForToken` = SHA-256 of the raw token, or a caller-chosen stable id such as jti) until the token's own expiry, and `IsDeniedAsync` answers per-request revocation checks. Entries self-clean at expiry — the denylist never outlives the tokens it denies. Expired residue is reclaimed by a write-cadence sweep (at most one full pass per five minutes, amortized over writes; no background threads) plus the capacity-triggered sweep, so idle pressure does not wait for the hard cap. `AddPubSoftMemoryTokenDenylist` registers the bounded in-process implementation — single-instance only; register a shared implementation (e.g. `PubSoft.Security.Redis`) for multi-instance deployments. Key namespaces are caller-chosen conventions with distinct revocation semantics: the token hash denies one exact token; a raw `jti` value denies one issuance; a prefixed subject key such as `sub:42` denies every token presenting that subject — including tokens minted after the entry, which the hash shape can never cover. The ASP.NET bearer adapters (`PubSoft.Authentication.Jwt.AspNetCore`) check the hash always and the claim-derived families when explicitly enabled; pick one prefix scheme per deployment and use it consistently on the deny and check sides. **Subject keys are permanent-ban semantics**: a denied `sub:42` also kills tokens minted after the entry, so the subject can never authenticate again until the entry expires — the right shape for account deletion, the wrong shape for password change, account disable, or logout-everywhere, where freshly minted post-revocation sessions must live. Those shapes belong to revocation epochs (below), never to subject deny entries. Note: in-process revocation state does not survive restarts — a revoked access token can revive for its remaining TTL after a restart unless a shared/durable store is used.

## Subject Revocation Epochs

`ISubjectRevocationEpochStore` is the session-revocation counterpart of the denylist: `SetEpochAsync` records a revocation instant for a derived subject key (same `prefix + exact claim value` family as subject deny entries, e.g. `sub:42`), and the bearer adapters reject any token whose `iat` is at or before the stored epoch. Tokens minted **after** the epoch — the re-login — live. This is the security-stamp semantic behind password change, account disable, and logout-everywhere: revocation is a timestamp comparison, not a permanent ban. Epoch writes are monotone — a backwards write is a no-op because moving the epoch backwards would resurrect already-killed tokens. Markers expire: keep `expiresAt` at or beyond the longest refresh-family lifetime of the subject, or the epoch can lapse while pre-epoch refresh chains still circulate. A token carrying no parseable `iat` cannot prove it is post-epoch and is rejected whenever an epoch exists for its subject — epoch checks never fail open. `AddPubSoftMemorySubjectRevocationEpochStore` registers the in-process implementation — single-instance only, and epochs do not survive restarts; register a shared/durable implementation (`PubSoft.Security.Redis`, `PubSoft.Security.EntityFrameworkCore`) for production.

Revoking access tokens is only half of session revocation: pre-epoch refresh families would keep minting post-epoch access tokens and defeat the epoch. Pair every epoch write with `RefreshTokenFamilyService.RevokeSubjectAsync` for the same subject inside the host's revocation flow (password change, disable, forced logout) so long-lived refresh chains die with the access tokens. Minting is coherent out of the box: `JwtSigning.CreateAccessToken` owns and always emits `iat` as an RFC 7519 NumericDate — callers cannot inject their own.

## Boundaries

Invalid input, exhausted capacity, or unavailable stores all fail closed. Keys and credentials never appear in logs or exceptions. ASP.NET Core middleware surfaces (HMAC middleware, IP rate limiting, security headers) live in `PubSoft.AspNetCore`. Security model details: [docs/security-cryptography.md](../../../docs/security-cryptography.md).

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `RefreshTokenFamilyServiceCollectionExtensions` `TokenDenylistServiceCollectionExtensions`
- `PubSoft.Security`: `ISubjectRevocationEpochStore` `MemorySubjectRevocationEpochStore` `DataMaskingOptions` `DataMaskingService` `HmacSignatureEncoding` `HmacSignatureHeaders` `HmacSignatureOptions` `HmacSignatureResult` `HmacSignatureValidator` `HmacTimestampUnit` `INonceStore` `IRefreshTokenFamilyStore` `ITokenDenylist` `MemoryNonceStore` `MemoryRefreshTokenFamilyStore` `MemoryTokenDenylist` `PasswordHasher` `PasswordVerificationResult` `RateLimitResult` `RateLimiter` `RateLimiterOptions` `RefreshConsumeResult` `RefreshRotationResult` `RefreshRotationVerdict` `RefreshTokenFamilyOptions` `RefreshTokenFamilyRecord` `RefreshTokenFamilyService` `RefreshTokenIssue` `TokenDenyEntry` `TokenDenyIds`
- `PubSoft.Security.RateLimiter`: `RateLimitStats`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftMemoryRefreshTokenFamily` |
| `AddPubSoftMemorySubjectRevocationEpochStore` |
| `AddPubSoftMemoryTokenDenylist` |
| `AddPubSoftRefreshTokenFamilyService` |

**(options & records)**

`ActiveIdentifiers`, `AppId`, `BankCardMaskChar`, `BankCardSuffixVisibleDigits`, `Consumed`, `EmailMaskChar`, `EmailPrefixVisibleChars`, `Enabled`, `Error`, `ExpiresAt`, `FamilyExpiresAt`, `FamilyId`, `FamilyMaxLifetime`, `GeneralMaskChar`, `IdCardMaskChar`, `IdCardPrefixVisibleDigits`, `IdCardSuffixVisibleDigits`, `IsAllowed`, `IssuedAt`, `IsValid`, `LimitByIpAddress`, `LimitByUserId`, `MaxAppIdLength`, `MaxIdentifiers`, `MaxNonceLength`, `MaxSubjectLength`, `MaxTimestampSkewSeconds`, `MaxTokenLength`, `NewToken`, `PhoneMaskChar`, `PhoneSuffixVisibleDigits`, `Reason`, `RejectionReason`, `RemainingRequests`, `ReplacementHash`, `RequestsPerWindow`, `ResetTime`, `SignatureEncoding`, `Subject`, `Succeeded`, `TimestampUnit`, `Token`, `TokenExpiresAt`, `TokenHash`, `TokenId`, `TokenLifetime`, `TotalIdentifiers`, `TotalRequests`, `Verdict`, `WindowSize`

<!-- pubsoft:api-surface:end -->

