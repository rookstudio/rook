# Application invariants

This document records the boundaries the launcher code is expected to preserve. It is not a
roadmap; unimplemented behavior belongs in [`known-gaps.md`](known-gaps.md).

## Kernel invariants

| # | Invariant | Evidence |
|---|---|---|
| 1 | No path to an outside effect exists except through a handle the kernel issued | `EnforcementTests`, `FetchTests`, `ProcessSupervisorTests` |
| 2 | No effect runs before its read/write set is declared and checked | `EnforcementTests`, `FetchTests`, `ProcessSupervisorTests` |
| 3 | Nothing is written to the outside world before the intent is journalled | `ProcessSupervisorTests` (the `intent, spawn, outcome` ordering), `RecoveryHarnessTests` (media durability is explicitly not claimed) |
| 4 | An unclosed operation is found at startup and has exactly one typed outcome | `RecoveryHarnessTests`, `JournalClosureTests`, `ReconcilerOutcomeTests`, `ProcessSupervisorTests` |
| 5 | A right is revocable, attenuable, and derived from neither name, signature, nor history | `EnforcementTests`, `KernelInvariants` |
| 6 | A plugin has no channel to a person other than the prompt contract | `SurfaceContractTests` |
| 7 | An operation is addressable, outlives the process, and is observable from any surface | `RecoveryHarnessTests`, daemon attach tests |
| 8 | A surface cannot change the world except through propose/approve | `SurfaceContractTests` |
| 8b | Product-plugin code references no surface assembly | `ContributedCodeIsSurfaceAgnosticTests` |
| 9 | Any refusal is machine-attributable down to package, version and contribution | `KernelInvariants` |
| 10 | The kernel stores and interprets no domain word | `KernelInvariants`, contract approval locks |

## Structural rules

- **Game-free base.** The `rook` base artifact and `rook-core` contain no game module, game command
  group or game-specific branch. Core and shared product contracts do not name a game; a game's
  payloads, commands and launch branches live with its module in `rook-games`. Optional providers
  come from `rook-modules`.
- **Direction.** `rook-core` never references `rook`. `rook` may reference core contracts.
- **Modules are trusted code.** Signatures and manifests control admission, not process isolation.
  The limitation is restated in [`security.md`](security.md).
- **Declarations, not UI branches.** Commands, forms, game workspaces and payloads are generated
  from module declarations. A new game must not require a Dart page or a core command group.
- **Durable effects.** Filesystem, network and process effects cross the kernel's declared,
  journalled boundaries. Product operations and the daemon own their lifecycle.
- **No secret in a plan.** Launch secrets are references until the kernel resolves them at the
  process boundary.

## Gate

`./gate.sh` is the single authority on green. It runs the Rook Core gate first, builds with warnings
as errors, runs the hermetic suites, publishes the self-contained `linux-x64` `rl`, and smoke-tests
it without a system .NET runtime. CI runs the same script with exact core, Respect and ReLib
revisions where it checks those siblings out.
