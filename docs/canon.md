# Application canon: invariants and success signs

The operative copy, versioned with the code; the corpus (`architecture.md`,
`target-and-path.md`, `validation.md`) is the origin and justification.

Editing rule: an invariant is **never deleted to make the suite green**. It turns green
when the mechanism arrives, or is rewritten because the invariant was wrong — the rewrite
requires a corpus change first and a dated amendment here.

## §7.1. The ten kernel invariants

| # | Invariant | Proof |
|---|---|---|
| 1 | No path to an outside effect exists except through a handle the kernel issued | `EnforcementTests`, `FetchTests`, `ProcessSupervisorTests` |
| 2 | No effect runs before its read/write set is declared and checked | `EnforcementTests`, `FetchTests`, `ProcessSupervisorTests` |
| 3 | Nothing is written to the outside world before the intent is journalled | `Re.Kernel.Tests/RecoveryHarnessTests` — ordering only; see the 2026-09-05 amendment |
| 4 | An unclosed operation is found at startup and has exactly one typed outcome | `RecoveryHarnessTests`, `JournalClosureTests`, `ReconcilerOutcomeTests`, `ProcessSupervisorTests` |
| 5 | A right is revocable, attenuable, and derived from neither name, signature, nor history | `EnforcementTests` + `Re.Host.Tests/KernelInvariants` (activation half) |
| 6 | A plugin has no channel to a person other than `Question` | `Re.Kernel.Tests/SurfaceContractTests` |
| 7 | An operation is addressable, outlives the process, and is observable from any surface | `RecoveryHarnessTests` |
| 8 | A surface cannot change the world except by `Propose` → `Approve` | `SurfaceContractTests` |
| 8b | Contributed code references no surface assembly | `Re.Cli.Tests/ContributedCodeIsSurfaceAgnosticTests` |
| 9 | Any refusal is machine-attributable down to package, version and contribution | `Re.Host.Tests/KernelInvariants` |
| 10 | The kernel stores and interprets no domain word | `KernelInvariants` + the approval locks in `launcher-core` |

All ten are closed, none skipped. The skip count is held to a baseline in `gate.sh` **in
both directions**: a new skip is an unrecorded decision, a vanished one a deleted obligation.

## The success signs this repository watches

- **No manual intervention after a crash** — `kill -9` at an arbitrary point, 100 trials,
  zero quarantine, against a real process (`Re.Kernel.CrashHarness`):
  `RecoveryHarnessTests`.
- **A plugin that knows no game works for several games** — `Re.Sample.Backup` serves two
  unrelated ecosystems, one behind DRM: `Re.Host.Tests/CrossEcosystemPayoffTests`.
- **A second surface can do nothing the CLI cannot** — if one is introduced, parity must arrive
  as a test rather than being inferred as a current GUI promise.
- **No ecosystem or third-party plugin needs `Trusted`** — see the amendment below.

## Amendments to the corpus

> **2026-09-12. The pre-GUI product path is durable accounts plus named instances.** The
> production composition now uses XDG-aware SQLite state and Linux Secret Service, serves offline
> and configured Microsoft accounts with explicit refresh, and stores named Vanilla or Fabric
> instances independently of their game version. Instance plan, install, repair, and launch cross
> the application workflows; ReLib still assembles Minecraft launch details and the kernel still
> owns the final supervised process boundary. Lower-level game, generic plan/launch, journal, and
> recovery commands remain as diagnostics and compatibility surface rather than the product model.
> Read-only version catalog commands (`version list`/`version show`) and installed-runtime Java
> commands (`java select`/`java doctor`) are registered; catalog refresh and managed Java
> installation are not. Mod and pack declarations are not production operations, and product-wide
> doctor/progress wiring remains incomplete. No GUI is promised. The prior green baseline — the last
> completed full gate before the current in-flight source changes — proved launcher-core 17 passed
> and launcher 533 passed, 0 skipped, followed by the publish smoke; it is not a post-wiring gate
> claim. Remote CI remains blocked by the literal `REPLACE_WITH_CORE_COMMIT` and
> `REPLACE_WITH_RELIB_COMMIT` revision placeholders. Current contract: `docs/mvp.md`; gaps:
> `docs/known-gaps.md`.

> **2026-09-10. Superseded release boundary.** The first executable path was intentionally
> narrower: vanilla Minecraft **1.20.1**, Linux x86-64, offline identity, one subject per version,
> a terminal surface, and an installed Java runtime. It established the reconciliation and
> supervised-launch proof now retained by the named-instance product path. Microsoft accounts,
> Fabric, named instances, and durable product services described as future work here have since
> arrived; this paragraph is historical, not the current contract. Release CI still requires exact
> launcher-core and ReLib revision pins in `.github/workflows/ci.yml`.

> **2026-09-07. Offline launch identity is explicit input.** `rl launch --identity NAME`
> passes one neutral `LaunchRequest` to the routed ecosystem only after irreversible launch consent.
> Minecraft requires a 3–16 character ASCII player name, derives the standard version-3 offline
> UUID from `OfflinePlayer:NAME`, and supplies both through ReLib's `PlaceholderContext`; token `0`,
> legacy user type and empty properties remain honest offline values. ReLib still resolves and
> assembles the complete launch, and the kernel sees only its resulting neutral `ProcessSpec`.
> Missing or malformed names are refused before the one-shot process starter is reached. Proof:
> `Re.Cli.Tests/LaunchCommandTests` and `Re.Eco.Minecraft.Tests/LaunchTests`. Architecture: SDK ADR
> 0007 amendment.

> **2026-09-07. Derived filesystem trees are one promised, atomic effect.** The neutral
> `re.archive/project@1` protocol binds verified archive inputs, selection rules and output modes
> into the write target's promise. The executor demands every declared `fs` read and the one `fs`
> tree write before staging, rechecks each input digest, rejects non-canonical paths, links,
> duplicate flattened names, corrupt containers and bounded-expansion violations, then publishes
> the complete staged directory by one rename. No extracted file is visible before all entries
> pass. The observer derives the same expected tree from the promise, so reconciliation can skip a
> satisfied generation and recovery can discard a staged orphan, adopt a complete tree or quarantine
> a changed one without parsing an ecosystem payload.
>
> Minecraft is the first recipe author: classifier jars remain ordinary fetched and publisher-
> verified files, followed by one projection into an immutable generation under `natives/`. ReLib
> still owns the launch pipeline and receives that generation as `${re_natives}`; the kernel knows
> archives but no Minecraft or ReLib schema. Proof: `Re.Kernel.Tests/ArchiveProjectionTests`,
> `Re.Cli.Tests/SourceConsentTests`, `Re.Eco.Minecraft.Tests/PlanningTests` and `LaunchTests`.
> Architecture: SDK ADR 0008.

> **2026-09-07. Launch is the third effect family, and it is a handoff of trust rather
> than a handoff of command-line assembly.** A launch proposal declares one irreversible `proc`
> write naming the executable and the exact filesystem areas the child may read. `rl launch` shows
> that proposal and creates no process session or journal row until `--allow-launch` is explicit.
> `ProcessSupervisor` then validates the request, validates the broker grant, writes the durable
> intent, issues a single-use capability, and demands it again at the only real `Process.Start`
> boundary. Cancellation terminates the process tree; output is bounded and censored; every opened
> intent receives one outcome. An intent left open by host death is concluded as `Indeterminate`
> and is never replayed.
>
> The neutral seam is `IProcessStarter`, not an engine-specific command. Minecraft keeps its full
> ReLib `LaunchAsync` pipeline — profile resolution, placeholder and trait application, strategy,
> and hooks — and installs an `IProcessLauncher` adapter only at ReLib's final process seam. The
> kernel knows neither ReLib nor Minecraft. It resolves late-bound areas and secret references; a
> secret value may exist only inside `ISecretVault.UseAsync` while the child is supervised and may
> enter no plan, journal row, outcome, log, or exported description. Proof:
> `Re.Kernel.Tests/ProcessSupervisorTests`, `Re.Eco.Minecraft.Tests/LaunchTests`,
> `Re.Cli.Tests/LaunchCommandTests` and `RoutingTests`. Architecture: ADR 0007.
>
> The sandboxed, out-of-process **step executor** anticipated in ADR 0002 still does not exist. The
> process wire locks are nevertheless no longer wholly anticipatory: they now carry real child
> process requests and outcomes. The 2026-09-04 amendment below records the state at that date; its
> claim that only the reflink probe called `Process.Start` is no longer current.

> **2026-09-06. There is a second effect family, and the ten invariants were written about
> effects rather than about files.** Until this slice every `Effect` carried kind `"fs"`, so
> "no path to an outside effect except through a handle" was a claim about one family with
> one implementation — the strongest possible form of an untested generalization. `"net"` is
> now real: `IFetcher`/`HttpFetcher` (`src/Re.Kernel/Fetch.cs`) read bytes from outside the
> machine, a fetch step declares exactly one non-write `net` effect paired with one write,
> and `RealmExecutor` routes on that shape rather than on a payload schema — so the kernel
> gained a second family and still knows no download format, the address being already in
> the effect where it had to be declared to be granted at all.
>
> Reach is declared, shown, and consented to, in that order: an ecosystem contributes
> `SourceDeclaration`s (`VocabularyPoints.Sources`), `plan show` prints them with the reason
> each was asked for, and `plan apply` reaches nothing until `--allow-sources` names a
> prefix (or `all`, which is bounded by the declaration rather than by what a step turns out
> to ask for). A prefix nothing declared is refused outright, because consent answers a
> declaration and a caller who could name a host would be widening reach rather than
> allowing it; and the grant is assembled from the planning package's own declarations
> alone, so one ecosystem's steps cannot fetch from another's hosts.
>
> Bytes from outside reach the world only the way local bytes do, through the
> content-addressed admission: a fetch with nothing promised for its target is refused
> before a packet moves (`realm.unpromised-fetch`) rather than believed, and content that
> breaks its promise is discarded while still in staging (`realm.promise-broken`), verified
> in the currency the publisher published in.
>
> A redirect is authorized by the run's consent, never by the step's handle. The first
> address is the one the plan declared, so the step's own handle must cover it; every
> address after it is somewhere a publisher moved its own bytes, which no plan could have
> declared in advance, and it is checked against the consented prefixes **before** it is
> requested — so a `302` cannot walk out of the consent, and a fetcher nobody bounded
> (`Within([])`) follows no redirect at all. A transport that follows redirects itself is
> held to the same check against the address its answer reports, so an automatic-redirect
> client is less informative here, never less bounded. Refusals also keep their own code
> through the reconciler now (`capability.ungranted`, not `step.failed`): which right was
> missing is the actionable half, and a surface reporting a refusal as a failure sends a
> person to debug a plan that behaved correctly.
>
> First user: `Re.Eco.Minecraft`, which plans a real installation (client jar, libraries,
> platform natives, the asset tree) over ReLib as its metadata engine while the kernel and
> the surface learn nothing about Minecraft. Proof: `Re.Kernel.Tests/FetchTests`,
> `Re.Cli.Tests/SourceConsentTests`, `Re.Eco.Minecraft.Tests`. What is still open is
> recorded in `known-gaps.md` — chiefly that plan-time metadata reads happen outside any
> handle.

> **2026-09-05. Committed content goes through a content-addressed store, and deduplication is
> behaviour rather than a benchmark.** `LocalRealm.CommitAsync` used to be one
> `File.Move(overwrite)`, while `RealmFeatures.Reflink` was probed and then never used — the
> measured "1280 MiB of duplicate content occupying 0.8 MiB" was a property of a prototype, not of
> the platform. It now admits the staged form into `ContentStore` under the digest that names it
> (identical content is admitted once, which is where deduplication happens) and materializes it by
> the ladder reflink → hardlink → copy, reporting the `Materialization` it actually got rather than
> the one it hoped for. Cloning is the `FICLONE` ioctl, the same call the probe makes, so what was
> measured is what runs. Inode sharing is a policy the realm must be given
> (`MaterializationPolicy.ImmutableTargets`) because it makes a target and its blob one file: right
> for content nothing writes to, wrong by default. A fingerprint is now a self-describing address,
> `algorithm:hex` — a realm answers in the currency the promise was made in, so a step promising a
> publisher's `sha1` is verified against `sha1` instead of being told it is corrupt; an algorithm
> the realm cannot compute is refused (`realm.unknown-digest`) rather than answered in another.
> Measured here after the change (btrfs, this machine, 2026-09-05): ten targets of one 32 MiB
> content committed through the realm in 678 ms, one blob in the store, and
> `btrfs filesystem du -s world` reporting **Exclusive 0 B, Set shared 32 MiB** against 320 MiB of
> logical content — `du -sh` still says 320M, which is why the figure must come from the filesystem
> that owns the extents. Proof: `Re.Kernel.Tests/ContentStoreTests`.

> **2026-09-05. The crash harness proves invariant 4, not durability.** `RecoveryHarnessTests`
> passes 100 of 100 trials with **every fsync removed** — `PRAGMA synchronous=OFF` in
> `SqliteJournal` plus dropping `file.Flush(flushToDisk: true)` in the harness executor — and runs
> in 33 s instead of 1 m 06 s (measured 2026-09-05, this machine). `SIGKILL` does not drop the page
> cache, so the kernel writes back the buffers of a dead process and the harness cannot distinguish
> a durability setting from its absence. What it does prove is invariant 4 and the replay path: an
> arbitrary interruption point yields exactly one typed outcome, and re-application is idempotent.
> The intent-before-effect **ordering** of invariant 3 holds by construction — a barrier's intents
> commit before any of its effects (`Reconciler.ApplyAsync`) — but the **durable** half of that
> invariant is unmeasured until a power-loss rig exists (dm-flakey over a loop device, or a VM
> destroyed mid-run). Until then, "100 SIGKILL trials, zero quarantine" must not be cited as
> evidence of durability. Invariant 3 in the table above is therefore *partially* proven: ordering
> yes, media durability no.

> **2026-09-04.** "The share of trusted plugins is zero — the construction has no such
> tier" is imprecise: `TrustLevel.Trusted` exists in the **frozen** `Re.Abi` and the
> platform's own `re.vocab`/`re.cli` hold it (first party). The sign reads: **no ecosystem
> and no third-party plugin needs `Trusted` or can obtain it** — enforced by
> `PlatformTrust.Clamp` (`src/Re.Cli/PlatformTrust.cs`) and
> `Re.Cli.Tests/PlatformTrustTests`. Open: no key is verified anywhere; closes with
> third-party plugin loading (manifest + signature).

> **2026-09-04. No out-of-process executor exists.** The wire round-trip locked in
> `Re.Kernel.Contracts.ApprovalTests` awaits a step reaching a sandbox in another process;
> the only `Process.Start` in the kernel is the reflink probe. Anticipatory lock; see
> `launcher-core/docs/adr/0002`.

## The gate

`./gate.sh` is the single authority on green: it gates launcher-core first, builds with warnings as
errors, runs the hermetic launcher solution, enforces the zero-skip and English-only baselines,
publishes the self-contained `linux-x64` executable, and smoke-tests native SQLite plus
cross-process named-instance persistence. The prior green baseline — the last completed full gate
before the current in-flight source changes — proved launcher-core 17 passed and launcher 533
passed, with 0 skipped, then passed the publish smoke. It does not certify the current concurrently
changing tree. CI invokes the gate, but the exact launcher-core and ReLib tested revisions must
replace
`REPLACE_WITH_CORE_COMMIT` and `REPLACE_WITH_RELIB_COMMIT` before a remote run is reproducible.
