# Application invariants

This document records the boundaries the launcher code is expected to preserve. It is not a
roadmap; unimplemented behavior belongs in [`known-gaps.md`](known-gaps.md).

## Kernel invariants

There are eleven invariants: numbered 1 through 10, plus 8b. The 8b row is a distinct check, not a
renumbering of 9 and 10.

| # | Invariant | Evidence |
|---|---|---|
| 1 | No path to an outside effect exists except through a handle the kernel issued | `EnforcementTests`, `FetchTests`, `ProcessSupervisorTests` |
| 2 | No effect runs before its read/write set is declared and checked | `EnforcementTests`, `FetchTests`, `ProcessSupervisorTests` |
| 3 | Nothing is written to the outside world before the intent is journalled | `ProcessSupervisorTests` (the `intent, spawn, outcome` ordering), `RecoveryHarnessTests` (media durability is explicitly not claimed) |
| 4 | An unclosed operation is found at startup and has exactly one typed outcome | `RecoveryHarnessTests`, `JournalClosureTests`, `ReconcilerOutcomeTests`, `ProcessSupervisorTests` |
| 5 | A right is revocable, attenuable, and derived from neither name, signature, nor history | `EnforcementTests`, `KernelInvariants` |
| 6 | A plugin's only enforced channel to a person is the prompt contract | `SurfaceContractTests` (prompt queue, unattended answer, late attach and audit trail) |
| 7 | An operation is addressable, outlives the process, and is observable from any surface | `RecoveryHarnessTests`, daemon attach tests |
| 8 | A surface cannot change the world except through propose/approve | `SurfaceContractTests` |
| 8b | Product-plugin code in the samples, `Re.Product` and plugin-facing contracts references no surface assembly | `ContributedCodeIsSurfaceAgnosticTests` (known exception: `Re.Module.Minecraft` references `Re.Cli.UiKit`) |
| 9 | Any refusal is machine-attributable down to package, version and contribution | `KernelInvariants` |
| 10 | The kernel stores and interprets no domain word | `KernelInvariants`, contract approval locks |

Invariant 6 is the enforced half of a narrower claim: contributed prompts and questions go through
the kernel's `QuestionChannel`, and `SurfaceContractTests` proves that path. The host does not stop
a plugin from calling `Console.WriteLine` or reading `Environment` directly; that remains part of
"trusted code, not a sandbox" in [`security.md`](security.md).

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
  journalled boundaries. Product operations and the daemon own their lifecycle. A game module can
  still perform its own writes or start its own processes outside the kernel; those effects are not
  recovered by the kernel (see the 2026-11-29 amendment).
- **Product store migrations.** The SQLite product store is versioned by `PRAGMA user_version` and
  an ordered migration ladder whose steps run in one `BEGIN IMMEDIATE` transaction. An existing
  database is copied to `<path>.bak-v<N>` before any WAL conversion or DDL; the directory is `0700`
  and the file `0600`. A file newer than the build is refused at startup, naming the path and
  version and stating that the data was not modified. `SqliteAppStore.Inspect` reports the same
  facts read-only.
- **No secret in a plan.** Launch secrets are references until the kernel resolves them at the
  process boundary.

## Amendments

> **2026-11-29. Game modules may own direct effects; the shipped games now use the kernel where it
> fits.** Minecraft, Terraria's mod files, RimWorld and Valheim route their writes and local
> processes through the kernel, including realms rooted outside the workspace. Sunrise's installer
> still downloads and unpacks directly, and Steam-owned install/update/launch (Terraria, Valheim)
> remains an external handoff by design. Effects a module performs itself are outside the journal,
> so kernel recovery does not reconcile or replay them after an interrupted operation. This is a
> boundary of the shipped modules, not a change to invariants 1–4 for kernel-mediated effects: a
> module that uses the kernel still gets its guarantees, and a module that does not is responsible
> for its own cleanup. The gap is recorded in [`known-gaps.md`](known-gaps.md).

## Gate

`./gate.sh` is the single authority on green. It runs the Rook Core gate first, builds with warnings
as errors, runs the hermetic suites, holds the zero-skip baseline in both directions and compares
each assembly's passed+skipped total with `tests/test-baseline.txt`, publishes the self-contained
`linux-x64` `rl`, and smoke-tests it without a system .NET runtime. After a deliberate test change,
regenerate the baseline with `scripts/update-test-baseline.sh` and commit it on its own. CI runs the
same script with exact core, Respect and ReLib revisions where it checks those siblings out.
