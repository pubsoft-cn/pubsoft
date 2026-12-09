---
purpose: Operational migration guide for crypto-agile JWT signing and explicit ML-DSA adoption.
audience: PubSoft host operators and integrating developers planning post-quantum JWT migration.
owner: PubSoft maintainers
last-reviewed: 2026-12-09
---

# JWT Post-Quantum Migration Guide

**English** | [简体中文](jwt-pqc-migration.zh-CN.md)

This guide covers migration of PubSoft-issued and PubSoft-validated JWT signatures from RSA-only operation to an explicitly controlled RS256/ML-DSA migration posture. It does **not** claim that transport security, external OAuth providers, or Chinese commercial-cryptography compliance are solved by this library change.

## Scope and non-goals

In scope:

- issuer-side RSA/ML-DSA key rings;
- AKP public JWKS publication and consumption;
- `private_key_jwt` client assertions;
- static JWKS, remote OIDC metadata, and Dual JWT validation;
- explicit migration-period algorithm allow-lists.

Out of scope or host/platform responsibilities:

- TLS hybrid key exchange such as `X25519MLKEM768` for HTTPS/MQTTS/AMQPS;
- Alipay or third-party OAuth provider signature migration;
- KMS/HSM custody of private keys;
- SLH-DSA and composite signatures (not currently a stable/default JOSE or .NET commitment);
- Chinese NGCC/commercial-cryptography compliance, which requires a separate future algorithm track.

HS256 is not a post-quantum replacement for public-key signatures. It remains useful only where a shared-secret trust model is explicitly intended.

## Platform capability floor

ML-DSA support is a runtime/platform capability, not merely a .NET target-framework capability.

- Use .NET 10 or later.
- On Linux, use a runtime environment with OpenSSL 3.5 or newer. OpenSSL 3.0.x is not sufficient for the ML-DSA path used by .NET.
- Do not infer support from the operating system name or target framework. Probe the runtime:

```csharp
if (!System.Security.Cryptography.MLDsa.IsSupported)
    throw new PlatformNotSupportedException("ML-DSA is unavailable on this host.");
```

PubSoft fails closed when ML-DSA key creation or an explicitly allowed ML-DSA validation algorithm is configured on an unsupported platform. It does not silently downgrade to RSA or HS256. Bearer registration exposes `jwt-asymmetric-algorithms` and `jwt-mldsa-platform` startup-diagnostics entries. Dual JWT AuthServer registration exposes the corresponding `jwt-authserver-algorithms` and `jwt-authserver-mldsa-platform` entries, plus a `jwt-authserver-audience` warning when the host explicitly disables `aud` validation. Hosted `MapPubSoftJwks()` also writes a map-time startup log listing the public key count and published algorithms, so operators can verify whether AKP keys are actually exposed during rollout.

## Token and JWKS size planning

ML-DSA signatures are much larger than RSA-2048 signatures. Plan proxy, ingress, WAF, and mobile-network validation before rollout.

| JOSE algorithm | Public key | Signature | Approx. base64url signature bytes in a JWT |
|---|---:|---:|---:|
| RS256 with RSA-2048 | 256 bytes modulus component | 256 bytes | ~343 |
| ML-DSA-44 | 1,312 bytes | 2,420 bytes | ~3,227 |
| ML-DSA-65 | 1,952 bytes | 3,309 bytes | ~4,412 |
| ML-DSA-87 | 2,592 bytes | 4,627 bytes | ~6,170 |

The signature is only one compact-JWT segment; header and payload add more bytes. Measure the real token shape used by the host and test the actual reverse-proxy/header limit (commonly 8 KiB or 16 KiB). Multi-key JWKS rollover also increases document size and cache memory. The repository's ML-DSA tests pin the exact encoded signature sizes for all three parameter sets, assert that a minimal token remains below 8 KiB, and record local sign/verify throughput facts in `internal/repro/jwt-mldsa-measurements.md`; those measurements are capacity-planning data, not a cross-hardware SLO.

## Migration states

Use explicit states; never rely on implicit algorithm fallback.

1. **RS256-only (default compatibility state)** — current default, no ML-DSA accepted.
2. **RS256 + ML-DSA-65 (migration state)** — both algorithms explicitly allowed; consumers must be upgraded before the issuer activates ML-DSA.
3. **ML-DSA-65-only (target state)** — RSA verification removed after all RS256 tokens and client assertions have expired.

Prefer ML-DSA-65 unless size or assurance requirements justify another standardized parameter set. Do not mix HS256 into an asymmetric allow-list.

## Recommended rollout

### Phase 0 — inventory and environment gate

- Inventory issuers, consumers, client-assertion verifiers, key sources, token lifetimes, and JWKS cache TTLs.
- Deploy runtimes that pass the platform capability probe.
- Measure current header/token size through the real proxy path.
- Establish a rollback key-management procedure before publishing new keys.

### Phase 1 — upgrade consumers while preserving RS256-only behavior

Upgrade consuming services first. The default remains RS256-only, so this phase should not change wire behavior. It does upgrade consumers to understand AKP key shapes and explicit algorithm policy.

### Phase 2 — publish an inactive ML-DSA public key

Configure the issuer ring with the existing RSA active key plus a new ML-DSA key. Every configured key is published in JWKS; only `ActiveKeyId` signs new tokens. `ActiveKeyId` must match exactly one configured key using ordinal comparison.

```json
{
  "Jwt": {
    "IssuerKeys": {
      "ActiveKeyId": "rsa-current",
      "Keys": {
        "rsa-current": "<RSA private key PEM from the host secret store>"
      },
      "MlDsaKeys": {
        "pq-next": {
          "Algorithm": "ML-DSA-65",
          "PrivateSeedBase64": "<standard base64-encoded 32-byte seed>"
        }
      }
    }
  }
}
```

Redeploy the issuer and verify `/.well-known/jwks.json` contains both the RSA key and an AKP key. The AKP key must contain `kty`, `kid`, `alg`, and public `pub`, never private `priv`. PubSoft publishers always emit `alg`; consumers also tolerate legacy remote JWKS metadata that omits optional `alg` by deriving the only safe algorithm from RSA `kty` or the exact AKP public-key length. Static JWKS configuration remains stricter and requires explicit `alg`.

### Phase 3 — explicitly allow both algorithms on consumers

Static/remote bearer validation:

```csharp
options.AllowedAsymmetricAlgorithms =
[
    SecurityAlgorithms.RsaSha256,
    SecurityAlgorithms.MlDsa65
];
```

Dual JWT AuthServer configuration:

```json
{
  "AuthServer": {
    "Issuer": "https://identity.example",
    "JwksUri": "https://identity.example/.well-known/jwks.json",
    "Audience": "api",
    "AllowedAlgorithms": [ "RS256", "ML-DSA-65" ]
  }
}
```

`AuthServer:Audience` is required by default. Upgraded Dual JWT hosts that previously omitted it fail registration rather than silently accepting tokens issued for other APIs; the only compatibility escape hatch is the explicit dangerous `AuthServer:AllowUnvalidatedAudience = true` opt-in. Remote AuthServer JWKS consumption is capped at 256 KiB and 64 unique keys, and key ids must be unique.

Wait for configuration rollout and remote JWKS cache expiry before moving on. Tokens are routed and validated by exact `kid` and exact `alg`; unknown keys, private/symmetric JWK material, undefined JWK extension members, cross-algorithm key use, and implicit fallback remain rejected.

### Phase 4 — flip the issuer active key

After all intended consumers accept ML-DSA-65, change `ActiveKeyId` to the ML-DSA key and redeploy the issuer. Keep the RSA key in the ring as verify-only until every RS256 token it issued has expired, plus planned clock skew and consumer cache propagation time.

### Phase 5 — retire RSA

Remove the RSA key from the issuer ring first. Observe authentication failures and JWKS consumer behavior. After the retirement window, remove RS256 from consumer allow-lists so the target state is ML-DSA-only.

Rollback is the reverse explicit operation: restore the RSA key as active or re-add RS256 to consumer allow-lists. Do not rollback by weakening validation or enabling HS256 on an asymmetric endpoint.

## Client assertion migration

`private_key_jwt` migration has the same ordering:

1. Upgrade verifier hosts so their client-key registry/provider can consume RSA and AKP public JWKs.
2. Publish or register the client's AKP public key. The registry must remain public-key-only.
3. Verify that the exact `kid` and `alg` resolve to a single public key.
4. Switch the client signer to ML-DSA key material.
5. Remove the retired RSA public key after the maximum assertion lifetime and cache/negative-cache windows.

`ClientAssertionPublicKey` snapshots only public JWK material. Private or symmetric JWK members such as RSA `d/p/q/dp/dq/qi/oth`, AKP `priv`, or symmetric `k` are rejected, as are undefined extension members that would otherwise be silently ignored.

## Public API migration notes for consumers

The alpha API was made crypto-agile rather than RSA-shaped:

- issuer ring entries are `IJwtPublicSigningKeyMaterial` rather than `RsaSigningKeyMaterial`;
- `JwtSigning.CreateAccessToken`, `ValidateAccessToken`, and `ExportJwks` now use the algorithm-neutral key-material interfaces;
- `ClientAssertion.Sign` accepts `IJwtPublicSigningKeyMaterial`;
- `ClientAssertionPublicKey` is an immutable public-JWK snapshot instead of an `RSAParameters` record;
- `JwtJwksKey` can represent RSA (`n/e`) or AKP (`pub`) public keys;
- bearer/Dual validation defaults remain RS256-only, with ML-DSA behind explicit allow-list configuration.

These are intentional alpha breaking changes recorded in the package compatibility suppressions. Consumers that only use the documented DI and high-level `JwtSigning` flows generally need no source changes beyond recompilation; consumers that directly construct RSA-shaped records or depend on RSA-specific signatures must migrate to the interfaces above.

## Operational acceptance checklist

Before production rollout, verify:

- `MLDsa.IsSupported` is true in every issuer/verifier runtime that must handle ML-DSA;
- static and remote JWKS consumers resolve exactly one key by `kid` and `alg`;
- unknown `kid`, wrong algorithm family, malformed AKP key length, private/symmetric JWK fields, and undefined JWK extension members fail closed;
- hosted JWKS publishes only public parameters;
- real ML-DSA-65 tokens fit through the actual proxy/WAF/header path;
- key rollover works with old tokens expiring before old keys disappear;
- Native AOT and package-consumer smoke checks pass in the release pipeline;
- TLS hybrid key exchange is tracked as a separate deployment migration where harvest-now-decrypt-later risk matters.
