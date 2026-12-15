# ADR 0002 — Discover modules as data and execute them on demand

Status: proposed · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [performance plan](../sandbox-performance.md)

## Decision

Make hostile third-party modules a supported threat model and keep the cost of a passive
request proportional to the requested view. This would change the [product non-goal](../vision.md)
and [application invariants](../app-invariants.md). [Current security behavior](../security.md)
still applies.

Separate what ships, what the launcher can display and what may execute. A base feature can
belong to a module. The host can list its commands, settings and cards while that module sleeps.
Installation publishes validated declarations. The host serves passive requests from indexed,
versioned data with zero module activations, including release members. An explicit operation
activates only its selected implementation and providers actually called.

Treat in-process execution as adding code to the launcher release. Bind its entire dependency
closure to that release. Every other executable package, including separately installed official
providers, runs in a confined process or stays disabled. There is no user switch to promote one.
Keep passive packages available without a guest. Require an independent decision to trust code
that a module proposes to install or launch outside confinement.

Use one generated contract for managed and WebAssembly targets. Keep operations coarse enough
to batch reads and plan changes. The host owns grants, approval, validation, execution of effects
and recovery. The platform selects an enforceable profile before any package code runs.

## Trade-offs

- A shared object graph is convenient for games and account providers. One compromised participant
  would gain launcher privileges. An unrestricted worker also has access to user resources.
- Materialized views can be stale. Show their age and give the user a targeted refresh. Require
  fresh, independently verified evidence for an action. A missing view must never start every
  provider just to draw a page.
- Keep a guest alive across bounded typed calls within one invocation. Starting a runtime per
  item makes a large collection impractical. Reusing an exposed worker across invocations would
  retain private state. Evaluate reserving an unassigned runtime only if measurements justify it.
- WebAssembly supports portable computation. Managed workers preserve C# and library choice.
  Qualify each separately. Reserve VMs for stronger isolation or missing native controls.

## Consequences

Prove both isolation and latency on representative workloads before changing the public SDK.
Break the extension contract once, rebuild first-party consumers and refuse legacy external
entries. Rich in-process integrations become part of the release review burden. An unsupported
profile disables affected operations. Until qualification, there is no third-party safety claim.
