# Application canon: invariants and success signs

**The operative copy, versioned with the code.** The project corpus (`architecture.md`,
`target-and-path.md`, `validation.md`) lives outside the repositories and is not covered by any
history, so a clone of `launcher/` alone could not resolve a reference to "§7.1". Everything the code
cites and the gate enforces now lives here; the corpus stays the origin and the justification, not a
document you must have on hand to understand a test.

Rule for editing: an invariant is **never deleted to make the suite green**. Either it turns green
because the mechanism arrived, or it is rewritten because the invariant itself was wrong — and the
second requires changing the corpus first and leaving a dated amendment here.

## §7.1. The ten kernel invariants

Each one is an executable fact rather than a promise; the proof's location is named beside it.

| # | Invariant | Proof |
|---|---|---|
| 1 | No path to an outside effect exists except through a handle the kernel issued | `Re.Kernel.Tests/EnforcementTests` |
| 2 | No effect runs before its read/write set is declared and checked | `Re.Kernel.Tests/EnforcementTests` |
| 3 | Nothing is written to the outside world before the intent is journalled | `Re.Kernel.Tests/RecoveryHarnessTests` |
| 4 | An unclosed operation is found at startup and has exactly one typed outcome | `RecoveryHarnessTests`, `JournalClosureTests`, `ReconcilerOutcomeTests` |
| 5 | A right is revocable, attenuable, and derived from neither name, signature, nor history | `EnforcementTests` + `Re.Host.Tests/KernelInvariants` (the activation half) |
| 6 | A plugin has no channel to a person other than `Question` | `Re.Kernel.Tests/SurfaceContractTests` |
| 7 | An operation is addressable, outlives the process, and is observable from any surface | `RecoveryHarnessTests` |
| 8 | A surface cannot change the world except by `Propose` → `Approve` | `SurfaceContractTests` |
| 8b | Contributed code references no surface assembly | `Re.Cli.Tests/ContributedCodeIsSurfaceAgnosticTests` |
| 9 | Any refusal is machine-attributable down to package, version and contribution | `Re.Host.Tests/KernelInvariants` |
| 10 | The kernel stores and interprets no domain word | `KernelInvariants` + the approval locks in `launcher-core` |

All ten are closed and none is skipped. The skip count is held to a baseline in `gate.sh` **in both
directions**: a new skip is an unrecorded decision, a vanished one is a deleted obligation.

## The success signs this repository watches

From `target-and-path.md` §3–4 — only the ones enforced here:

- **An unclosed operation after a crash never once needs manual intervention.** `kill -9` at an
  arbitrary point, 100 trials, zero quarantine — `RecoveryHarnessTests` starts a real process
  (`Re.Kernel.CrashHarness`) and kills it.
- **A plugin that knows no game works for several games.** `Re.Sample.Backup` serves two unrelated
  ecosystems, one of them behind DRM — `Re.Host.Tests/CrossEcosystemPayoffTests`.
- **Desktop can do nothing the CLI cannot.** There is one surface today; the parity rule takes effect
  with the second and must arrive as a test, not as a promise.
- **The share of trusted plugins is zero.** See the amendment below.

## Amendments to the corpus

> **2026-09-04. The sign "the share of trusted plugins is zero — because the construction has no such
> tier" is imprecise.** `TrustLevel.Trusted` ("pinned first-party key") exists in the **frozen**
> `Re.Abi`, and the platform's own `re.vocab`/`re.cli` hold it: they are the first party. The sign
> reads: **no ecosystem and no third-party plugin needs `Trusted` or can obtain it.** Enforced by
> `PlatformTrust.Clamp` (`src/Re.Cli/PlatformTrust.cs`) and `Re.Cli.Tests/PlatformTrustTests`. What
> stays open is that no key is verified anywhere: the ceiling bounds the damage of a wrong claim
> without confirming a right one. It closes together with third-party plugin loading (manifest +
> signature).

> **2026-09-04. No out-of-process executor exists.** The wire round-trip in
> `Re.Kernel.Contracts.ApprovalTests` is justified by a step reaching a sandbox in another process; no
> such executor exists, and the only `Process.Start` in the kernel is the reflink probe. The lock is
> anticipatory, and that is recorded rather than left unsaid. See `launcher-core/docs/adr/0002`.

## The gate

`./gate.sh` is the single authority on whether the repository is green: first the SDK
(`../launcher-core/gate.sh`), then the application build with warnings as errors, both suites, the
crash harness inside them, and the skip count against its baseline. CI, once a remote exists, runs
exactly that and nothing of its own. There is no remote today — a recorded gap, like Windows
enforcement.
