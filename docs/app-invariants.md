# Application invariants

Status: current · Owner: rook · Read next: [architecture.md](architecture.md)

Boundaries the launcher preserves. Unimplemented behavior belongs in [`known-gaps.md`](known-gaps.md).

## Kernel invariants

Eleven invariants: 1–10 plus 8b (a distinct check, not a renumbering).

| # | Invariant | Evidence |
|---|---|---|
| 1 | No path to an outside effect except through a kernel-issued handle | `EnforcementTests`, `FetchTests`, `ProcessSupervisorTests` |
| 2 | No effect before its read/write set is declared and checked | same |
| 3 | Nothing is written outside before the intent is journalled | `ProcessSupervisorTests`, `RecoveryHarnessTests` (media durability not claimed) |
| 4 | An unclosed operation is found at startup with exactly one typed outcome | `RecoveryHarnessTests`, `JournalClosureTests`, `ReconcilerOutcomeTests`, `ProcessSupervisorTests` |
| 5 | A right is revocable, attenuable and derived from neither name, signature nor history | `EnforcementTests`, `KernelInvariants` |
| 6 | A plugin's only enforced channel to a person is the prompt contract | `SurfaceContractTests` |
| 7 | An operation is addressable, outlives the process and is observable from any surface | `RecoveryHarnessTests`, daemon attach tests |
| 8 | A surface cannot change the world except through propose/approve | `SurfaceContractTests` |
| 8b | Product-plugin code in samples, `Re.Product` and plugin-facing contracts references no surface assembly | `ContributedCodeIsSurfaceAgnosticTests` (exception: `Re.Module.Minecraft` references `Re.Cli.UiKit`) |
| 9 | Any refusal is machine-attributable down to package, version and contribution | `KernelInvariants` |
| 10 | The kernel stores and interprets no domain word | `KernelInvariants`, contract approval locks |

Invariant 6 covers contributed prompts via `QuestionChannel`. The host does not stop an in-process
plugin calling `Console.WriteLine` or reading `Environment`; that is trusted code. Modules with
signed `sandbox.grants.json` run in the Linux x86-64 guest when host placement selects the guest
and it is qualified. See [`security.md`](security.md).

## Structural rules

- **Game-free base.** `rook` and `rook-core` contain no game module, game command group or branch. Game payloads, commands and launch branches live in `rook-games`; optional providers in `rook-modules`.
- **Direction.** `rook-core` never references `rook`; `rook` may reference core contracts.
- **Admission and placement are separate.** Signatures/manifests control admission, not isolation. One module model and `IModuleConfiguration` API for official and third-party modules. Ungranted third-party modules run in-process; signed `sandbox.grants.json` opts into guest placement. Host policy `modules.placement` (`RL_MODULE_PLACEMENT`): `official-guest` (default: grants → guest when available, else in-process), `official-in-process`, `in-process` (disable guest for all admitted modules), `force-guest` (signed grants + guest runtime, no fallback). Protected release members stay in-process; guest placement is Linux x86-64 only. See [`security.md`](security.md).
- **Declarations, not UI branches.** Commands, forms, workspaces and payloads come from module declarations; a new game must not need a desktop page or core command group.
- **Durable effects.** Filesystem, network and process effects cross kernel boundaries; product operations and the daemon own lifecycle. A game module may still perform its own writes/processes; those are not recovered by the kernel.
- **Product store schema.** SQLite `PRAGMA user_version = 1`, one `components` table. Missing DB is created at version 1; version 1 is preserved. Schema 0/newer is refused at startup without modifying the file, naming path and version. Directory `0700`, file `0600`. On first open each UTC day the DB is backed up via SQLite backup API to `product.db.backups/product-YYYYMMDD.db`; newest seven kept. `SqliteAppStore.Inspect` reports read-only facts.
- **No secret in a plan.** Launch secrets are references until resolved at the process boundary.

## Amendments

**2026-11-29.** Game modules may own direct effects. Minecraft, Terraria mod files, RimWorld and
Valheim route writes/processes through the kernel, including external realms. Sunrise's installer
still downloads/unpacks directly; Steam-owned install/update/launch remains an external handoff.
Module-owned effects are outside the journal and kernel recovery. This changes no kernel
invariants 1–4 for kernel-mediated effects. Gaps are in [`known-gaps.md`](known-gaps.md).

## Gate

`./gate.sh` is the single authority: runs the core gate, builds with warnings as errors, runs
hermetic suites, holds the zero-skip baseline both ways and compares each assembly's passed+skipped
total with `tests/test-baseline.txt`, publishes self-contained `linux-x64` `rl` and smoke-tests it
without a system .NET runtime. After a deliberate test change, regenerate with
`scripts/update-test-baseline.sh` and commit it alone. CI runs the same script against the exact
core and ReLib revisions; the Respect.CommandLine version comes from `Directory.Packages.props`.
