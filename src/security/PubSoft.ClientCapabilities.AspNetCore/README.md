---
purpose: ASP.NET Core enforcement for the client capability matrix - MVC filter and minimal-API endpoint filter.
audience: integrating host developers, reviewers
owner: PubSoft maintainers
last-reviewed: 2026-12-26
---

# PubSoft.ClientCapabilities.AspNetCore

ASP.NET Core enforcement surfaces for the client capability matrix: one shared gate behind an MVC action filter and a minimal-API endpoint filter, with configurable caller identity resolution and machine-track posture.

> Doc pair required: this file (en) + `README.zh-CN.md` (zh-CN, same section order).

## Scope and Guarantees

Both enforcement surfaces funnel through one gate (`ClientCapabilityGate`), so posture semantics cannot drift between programming models:

- **Unauthenticated requests deny in every posture** — a gate that cannot establish which track a caller rides cannot pass it.
- **Default posture `All`**: every caller must carry the configured client-identity claim and pass the matrix. Correct for endpoints that exist to serve machine callers.
- **`MachineOnly` posture**: only callers presenting the configured machine marker are gated; other authenticated principals pass untouched because user-level authorization is an orthogonal track the matrix deliberately does not model. The marker configuration is mandatory in this posture — incomplete configuration fails startup validation.
- **Denial wire shape**: 403 problem-details carrying the action for correlation, never the evaluation detail — the evidence text is operator diagnostics, and echoing it would hand callers a reconnaissance map of the matrix.

**Honest boundary — actions only.** Attributes and endpoint filters carry static action vocabulary (`wallet.refund`), nothing else: dimension values live in request DTOs, routes, and domain ownership relationships no filter can extract generically. Endpoints needing resource narrowing evaluate `IClientCapabilityEvaluator` in the service layer. **Do not compose the two shapes on one endpoint**: a grant with any configured dimension denies callers that supply no value for it, so the static-action gate denies every caller of a dimensioned grant before the service layer ever runs. Pure-action endpoints carry the attribute; dimensioned endpoints leave it off and perform one complete service-layer evaluation with full dimension values before acting — the evaluation chain checks the action first, so the gate's coverage is subsumed, not lost.

## Setup

```csharp
services.AddPubSoftClientCapabilities();          // evaluator (+ store provider)
services.AddPubSoftClientCapabilityEnforcement(o =>
{
    o.ClientCodeClaimType = "cid";                // default - aligned with the dual-JWT client-id vocabulary
    // o.Posture = ClientCapabilityEnforcementPosture.MachineOnly;
    // o.CallerTypeClaimType = "caller_type";      // mandatory in MachineOnly
    // o.MachineCallerTypeValue = "Machine";
});

// MVC:
[HttpPost("refund")]
[RequireClientCapability("wallet.refund")]
public IActionResult Refund(...) { ... }

// minimal API - the action is also published as endpoint metadata for control-plane discovery:
app.MapPost("/wallets/refund", Handler).RequireClientCapability("wallet.refund");
```

## Options

| Option | Default | Meaning |
|---|---|---|
| `ClientCodeClaimType` | `cid` | Claim carrying the caller's client identity — same vocabulary as the dual-JWT per-client key resolution. |
| `Posture` | `All` | `All` gates every caller; `MachineOnly` gates only machine-marked callers and bypasses the user track. |
| `CallerTypeClaimType` | — | Caller-track claim for MachineOnly; required there. |
| `MachineCallerTypeValue` | — | The claim value identifying machine callers (ordinal); required in MachineOnly. |

## Residual Host Responsibilities

- **Authentication must come first** — the gate reads the principal; it does not establish it. Wire authentication before these surfaces.
- **Endpoint authorization stays the host's** — the capability gate answers "may this application act", not "is this request authenticated" or "may this user act". Pair with `RequireAuthorization` as the host's posture demands.
- **Dimension-rich endpoints use the service layer** — see the honest boundary above; do not contort DTO extraction into filters.
- **In-process composition is out of scope by design** — direct delegation inside a composite host shares one blast radius; the matrix models cross-cluster trust, and rows must exist for logical capabilities regardless of today's deployment topology.

## Public API surface

Generated from the package public API surface — regenerate via the DocsTool sync.

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftClientCapabilityEnforcement` |

**(options & records)**

`Action`, `CallerTypeClaimType`, `ClientCodeClaimType`, `MachineCallerTypeValue`, `Posture`

<!-- pubsoft:api-surface:end -->

