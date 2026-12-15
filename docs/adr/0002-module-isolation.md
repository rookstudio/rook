# ADR 0002 — Only release members may run inside Rook

Status: proposed · Owner: rook · Read next: [Module isolation](../module-sandbox.md)

## Decision

Make hostile third-party modules a supported threat model. This would change the
[product non-goal](../vision.md) and the trusted-code assumption in
[application invariants](../app-invariants.md). [Current security behavior](../security.md) still applies.

Treat in-process execution as adding code to the launcher release. Bind its entire dependency
closure to that release. Every other executable package, including separately installed official
providers, runs in a confined process or stays disabled. There is no user switch to promote one.
Keep passive packages available without a guest. Require an independent decision to trust code
that a module proposes to install or launch outside confinement.

Use static discovery, operation-specific grants and a host-owned broker. Generate typed clients
and dispatch from one description. A managed worker and a WebAssembly worker implement the same
operations. The platform selects an enforceable profile before any package code runs.

## Trade-offs

- A shared object graph is convenient for existing games and account providers. One compromised
  participant would gain launcher privileges. Even a worker under the same unrestricted account
  leaves files, credentials and daemon access exposed.
- A plan-only interface makes review easy but loses interactive resolution, progress, provider
  composition and before/after launch behavior. Keep the guest alive across bounded typed calls.
- A WebAssembly-only contract would narrow author tooling and runtime choices. Keep the wire
  contract independent of the runtime, at the cost of qualifying more than one implementation.
- A VM for every call increases distribution size and startup cost. Reserve it for explicit
  stronger isolation or platforms without a suitable native profile.

## Consequences

Break the extension contract once, rebuild first-party consumers and refuse legacy external
entries. Rich in-process integrations become part of the release review burden. An unsupported
profile disables affected operations. Until qualification, there is no third-party safety claim.
