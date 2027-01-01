---
purpose: machine-token symmetric-key encoding migration matrix, rollout runbook, and public golden vectors
audience: host operators and integrators migrating shared HS256 machine-token keys
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# Machine-token symmetric-key migration

**English** | [简体中文](machine-token-key-migration.zh-CN.md)

This runbook covers only the shared symmetric HS256 key used by `PubSoft.Tokens` machine-token signing and `PubSoft.Authentication.Jwt.AspNetCore` bearer validation. It does not apply to Edge client sign keys, external STS client secrets, or RS256/ML-DSA asymmetric signing keys.

## Encoding contract

`JwtSigning.ResolveSymmetricKeyBytes` is the single contract on both sides:

| Configuration text | Resolved key bytes | Notes |
|---|---|---|
| bare value | UTF-8 bytes of the value itself | Recommended end state for text secrets |
| `base64:` + valid Base64 | decoded Base64 bytes | Lossless shape for full-entropy binary keys |
| `base64:` + invalid Base64 | startup/configuration failure | Never falls back to bare text |

There is deliberately no dual decoding and no “looks like Base64” heuristic. A bare value is always text even when every character is valid Base64 alphabet. Copy the same configuration value to signer and validator; do not transform it differently per service.

## Migration matrix

| Current signer (`MachineTokenOptions.SigningKey`) | Current validator (`Jwt:SecretKey`) | Current interoperability | Required action |
|---|---|---|---|
| Bare text, 32–128 UTF-8 bytes | Same bare text | Already correct | No action |
| `base64:` + valid Base64 | Same `base64:` value | Already correct | No action |
| Base64-looking bare text that the old signer decoded | Same bare text consumed as UTF-8 | Broken: signer and validator used different bytes | Treat the validator value as the canonical text secret; configure the signer with the identical bare value |
| Genuine Base64-encoded key material without prefix | Bare Base64 text consumed as UTF-8 | Broken: signer and validator used different bytes | Preserve the actual key material by adding `base64:` to the same Base64 text on both sides |
| Different key values per service | Different key values | Broken by configuration, independent of encoding | Choose one logical secret and roll it out identically; no framework migration path can infer intent |
| Resolved material under 32 bytes or over 128 bytes | Any | Startup validation failure | Replace with 256–1024 bits of key material |

The two broken Base64 rows are indistinguishable from the configuration string alone. Choose by provenance: if operators intended the typed characters themselves to be the secret, the bare text is canonical; if the Base64 text was only the transport encoding of generated key material, preserve that material with `base64:`. When provenance is unknown, treat the value as ambiguous key material and rotate deliberately rather than guessing.

The validation side did not change the meaning of bare values: bare was and remains raw UTF-8 text. Therefore a text-secret deployment that already validates successfully does not need a key rotation merely because the contract was documented.

## Rollout runbook

1. **Inventory configuration keys, not secret values.** Record which services read `Jwt:SecretKey`, `MachineTokenOptions.SigningKey`, or credential-level key overrides, and whether each value has a `base64:` prefix. Do not print or log the secret material while inventorying.
2. **Choose one canonical logical secret per trust domain.** For ordinary operator-managed text secrets, prefer a high-entropy bare UTF-8 value of 32–128 bytes. For generated binary key material, use `base64:` on both sides.
3. **Prefer a key-material-preserving migration.** If the old signer genuinely decoded Base64 material, add `base64:` around that same Base64 text on both signer and validator. Existing correctly signed tokens then remain valid because the resolved bytes do not change.
4. **Upgrade before changing configuration shape, then order the shape change by intent.** Every signer and validator that will see a `base64:` value must first run the version implementing the shared contract; older validators treat the prefix as literal text. For a key-material-preserving migration, configure validators with `base64:` first and signers afterwards — the old signer already emits the same decoded material, so validation starts passing before the signer configuration is rewritten. For a canonical-bare-text migration, the validator already has the target byte meaning; roll the signer last and treat that cutover as a deliberate key change. If a service both signs and validates, update it in one deployment.
5. **Restart or roll services according to the host's configuration reload semantics.** Machine-token providers cache issued tokens; a configuration change does not retroactively rewrite already issued JWTs, but their signature validity is determined only by key bytes.
6. **Verify without exposing secrets.** Check startup success, then mint one machine token in a controlled environment and call one protected endpoint. Record only outcome, key id, issuer, audience, timestamp, and configuration-key shape (`bare`/`base64:`), never key text or JWT payload secrets.
7. **Rollback deliberately.** Rolling back to the previous mismatched pair reintroduces authentication failure. If rollback is necessary, restore the last known consistent pair rather than only one side.

## Public golden vectors

These synthetic vectors pin the contract. They are not secrets and must never be used as production keys.

| Input configuration text | Expected bytes | Meaning |
|---|---|---|
| `demo-machine-key-0123456789abcdef` | hex `64656d6f2d6d616368696e652d6b65792d30313233343536373839616263646566` | Bare text is raw UTF-8 (33 bytes) |
| `AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA` | hex `4141414141414141414141414141414141414141414141414141414141414141` | Base64-looking bare text is still raw UTF-8; it does not decode to zero bytes |
| `base64:AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=` | hex `000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f` | Prefix decodes bytes 0–31 exactly |
| `base64:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=` | 32 zero bytes | Prefix decoding is byte-exact |
| `base64:not-valid!!!` | argument/configuration failure | Invalid prefixed material fails closed |

## Explicit non-goals

- No automatic Base64 detection. Predictability beats migration convenience here because ambiguity means two services can silently derive different keys.
- No dual decode fallback after a `base64:` prefix. A malformed prefixed value is a configuration error, not a second key candidate.
- No copying organization-private key material into documentation, tests, tickets, or logs. The vectors above are synthetic public constants.
- No automatic key rotation orchestration. Secret storage, rollout ordering, and revocation of exposed material remain host operations.
