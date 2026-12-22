# Application invariants

Status: current · Owner: rook · Read next: [architecture.md](architecture.md)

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
an in-process plugin from calling `Console.WriteLine` or reading `Environment` directly; that
remains trusted code, while modules with signed `sandbox.grants.json` are placed in the Linux
x86-64 guest runtime when host placement policy selects the guest and it is qualified. See
[`security.md`](security.md).

## Structural rules

- **Game-free base.** The `rook` base artifact and `rook-core` contain no game module, game command
  group or game-specific branch. Core and shared product contracts do not name a game; a game's
  payloads, commands and launch branches live with its module in `rook-games`. Optional providers
  come from `rook-modules`.
- **Direction.** `rook-core` never references `rook`. `rook` may reference core contracts.
- **Module admission and placement are separate.** Signatures and manifests control admission, not
  process isolation. Every game module — official and third-party — uses one authoring and
  integration model and the same `IModuleConfiguration` API. Ungranted third-party modules run
  in-process by default; a module opts into guest placement with signed `sandbox.grants.json` and
  guest-runtime acceptance. Official status changes admission, trust and placement only, never the
  module API surface; host
  policy `modules.placement` (`RL_MODULE_PLACEMENT`) selects `official-guest` (default: grants ->
  guest when available, otherwise in-process), `official-in-process`, `in-process` (disable the
  guest sandbox for every admitted module) or `force-guest` (strict: signed grants and guest
  runtime required with no in-process fallback). Third-party registry modules follow the same
  grant/no-grant ladder as official add-ons and run in-process with the full API when ungranted;
  protected release members stay in-process; guest placement is Linux x86-64 only.
  `sandbox.grants.json` is a signed capability declaration for guest execution, not a
  module-selected mode. The boundary and its limits are restated in [`security.md`](security.md).
- **Declarations, not UI branches.** Commands, forms, game workspaces and payloads are generated
  from module declarations. A new game must not require a desktop page or a core command group.
- **Durable effects.** Filesystem, network and process effects cross the kernel's declared,
  journalled boundaries. Product operations and the daemon own their lifecycle. A game module can
  still perform its own writes or start its own processes outside the kernel; those effects are not
  recovered by the kernel (see the 2026-11-29 amendment).
- **Product store schema.** The SQLite product store uses `PRAGMA user_version = 1` and one current
  `components` table. A missing database is created at that version; an existing version-1 file is
  opened and preserved as-is. There is no migration ladder: schema 0 and any newer schema are
  refused at startup without modifying the file, naming the path and version. The directory is
  `0700` and the file `0600`. On the first open each UTC day an existing database is copied with
  SQLite's backup API to `product.db.backups/product-YYYYMMDD.db`; the newest seven are retained.
  `SqliteAppStore.Inspect` reports schema facts read-only.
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
same script with the exact core and ReLib revisions where it checks those siblings out; the
Respect.CommandLine package version comes from `Directory.Packages.props`.
