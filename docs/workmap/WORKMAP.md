# ReLauncherEx launcher — workmap

Live tracker of slice/plan progress. Rule: every completed slice step updates the "Done"
section; every started one — "In progress"; any block is recorded with its reason.

Statuses: [x] done · [~] in progress · [ ] not started · [B] blocked (reason)

---

## Slice: dropped-находки — the four minors the panel did not reach

Plan: none (directed: "Ну давай" after offering to work the panel's unverified findings). Four
findings the adversarial panel surfaced but verification never reached. Each was verified by hand
first; all four held and are fixed.

Done:
- [x] **Refused for a run that changed the world** — a plan where every step executed and then failed
      its post-check was labelled Refused ("before any external effect") while the targets held the
      executor's bytes. The reconciler now remembers whether any step reached its executor; a run
      with effects in the world is Partial. Commit: `1a88e0a`.
- [x] **'plan show without touching anything' overstated** — the capability probe wrote bytes into
      the WORLD directory and deleted them best-effort, and opening a session materializes workspace
      dirs and an empty journal.db. The probe now lives in the staging area (the volume commits
      rename across, so it measures what matters) and the world stays byte-free by construction;
      the command summary and session doc say exactly what a dry-run does. Commit: `82b786c`.
- [x] **Hardlink probed by creating a symlink** — on Windows without developer mode the flag read
      false although NTFS hard links need no privilege; CaseSensitive was derived from the OS, not
      the volume. `CreateHardLink` does the real operation (link(2)/CreateHardLinkW), case is asked
      of the filesystem, and the mechanism is pinned by a test (no LinkTarget, one inode). Commit:
      `00ec71e`.
- [x] **Budget probe was a tautology, nested types were free** (launcher-core `9471306`) — the
      negative probe evaluated `16 <= 15` on its own, never the real check, and the real check
      skipped nested public types (Re.Abi: 39 top-level + 3 nested). FitsBudget now counts every
      exported type and the probes run that same pipeline; ADR 0001 amended with dated numbers
      (Re.Abi 42 of 45, Re.Kernel.Contracts 10 of 15 — no type added or removed).

Gates:
- launcher: 0 warning / 0 error, **132 green, 0 skipped** (31 Host + 63 Cli + 38 Kernel).
- launcher-core: 0 warning / 0 error, **19 green, 0 skipped** (7 + 2 + 10).

---

## Slice: панель критиков — adversarial review

Plan: none (directed: "А запусти workflow для этого. Уже можно"). A 15-agent workflow over both
repos: 5 review dimensions (contracts, engine, broker, bridge, docs), every finding verified by an
adversarial skeptic that had to reproduce it against real assemblies to confirm it. Outcome:
4 confirmed (1 critical, 3 major), 6 refuted, 5 dropped-unverified. All four confirmed defects are
fixed; one dropped-but-real finding (the lifetime token) was fixed alongside because it sat in the
same activation path as a confirmed one.

Done:
- [x] **[critical] Traversal targets defeat seal/grant** — `Covers` matched raw strings while
      `LocalRealm.Resolve` normalized with `GetFullPath` only after every check, so
      `mygame/x/../user-data/...` passed validation and wrote into the sealed area. A target with a
      whole `.`/`..` component is now covered by nothing: refused at `Validate`
      (`capability.relative-target`), rejected by `Covers` (so no handle can be issued for,
      attenuated to, or honored with one), and refused again at the realm. Commit: `ae315e1`.
- [x] **[major] Failed activation left live state** — subscriptions stayed on the shared bus and
      dynamic contributions stayed served, unreachable by deactivation, duplicating on every retry.
      The catch path now withdraws what the attempt registered via the same `WithdrawRuntimeState`
      deactivation uses; the lifetime token also became per-attempt (`RenewLifetime`), so a
      re-enabled plugin no longer runs Active on the token its last deactivation fired. Commits:
      `e1bd016`.
- [x] **[major] `planners[0]` routing** — with two reconcilable ecosystems installed, every subject
      was planned by whichever registered first, and its writes landed in the other's granted area
      silently. Both commands now refuse an ambiguous subject and accept `--kind`. Commit:
      `b678ece`.
- [x] **[major] Journal closure by step id alone** — an interrupted re-application of a completed
      step was closed by the step's OLD outcome, so recovery reported 0 interrupted for a step the
      platform was in the middle of. An intent now closes only with an outcome recorded after it
      (`o.seq > i.seq`); operation identity stays out of the key deliberately, because the re-run
      that closes an interrupted intent runs under a new operation id. Commit: `fd9f350`.

Gates:
- launcher: 0 warning / 0 error, **129 green, 0 skipped** (31 Host + 63 Cli + 35 Kernel).
- launcher-core: untouched by this slice (19 green, 0 skipped at its last gate).

Not refuted, worth keeping: the panel's refutations are as informative as its confirmations —
notably the ScopedSecretVault "forgeable prefix" finding was refuted because the inner vaults issue
unguessable GUID refs (a conforming vault's opaque handles are the ABI's own contract), with a
recorded forward note: when a persistent vault lands, key it by (owner, guid) rather than relying on
the prefix.

---

## Slice: чистка Skip'ов — the three broker debts

Plan: none (directed: "Чисти скипы, добивай что осталось"). All three red Skips that sat in
`PendingInvariants` since v0.2 are now real, in `BrokerGuaranteesTests`.

Done:
- [x] **Secret scoping** — `ScopedSecretVault`: a reference is prefixed with its owner's id, and a
      view refuses a reference any other plugin stored. The wrapper is the whole mechanism, so any
      vault implementation gets scoping for free. The stub host matches (`Re.Testing`), so a plugin
      author meets the ownership refusal in their own conformance run. Commits: launcher-core
      `acaa0ea`, launcher `2ed837a`.
- [x] **Plugin quarantine circuit breaker** — three consecutive activation failures quarantine a
      plugin; ApplyAsync and RetryAsync stop reaching it; only `LiftQuarantine` (a person's
      decision) releases it, with the count cleared. Failed stays one-bad-attempt-retryable, and
      `RetryAsync` is the only automatic path back, so a broken plugin cannot turn every
      reconciliation into an activation loop. A successful activation resets the count. Commit:
      `b20bd4b`.
- [x] **AskUser demand channel** — `IConflictDemand`, supplied by the composition root. The broker
      authors the question (point and candidates, nothing else) and the channel answers; no
      answer, or an answer naming a non-candidate, degrades to Fail rather than defaulting —
      choosing on a person's behalf is the opposite of asking. The CLI composition root supplies
      none, so headless behaviour is unchanged. Commit: `228e7dd`.
- [x] `PendingInvariants` is empty of facts and stays that way on purpose: the next promise the
      platform cannot keep lands there as a Skip with its reason.

Gates:
- launcher: 0 warning / 0 error, **116 green, 0 skipped** (29 Host + 61 Cli + 26 Kernel).
- launcher-core: 0 warning / 0 error, 19 green, 0 skipped.

---

## Slice: rl → ядро — the surface-to-kernel bridge

Plan: none (directed: "Делай мостик rl → ядро"). Canon: `../../docs/architecture.md` §6, §7.1.

Done:
- [x] `IReconcilable`/`PlannedStep` in `Re.Vocab.Core` — an ecosystem states what it wants as steps
      plus promised fingerprints; the platform decides when and whether. Without the promise a step
      cannot be post-checked, skipped, or adopted — so an ecosystem that declines gets no
      idempotence, and the platform says so rather than pretending.
- [x] `KernelSession` (`src/Re.Cli/KernelSession.cs`) — the deliberately thin bridge: a command
      asks an ecosystem for a plan, hands it to the kernel, reports. **No ambient grant**: the
      constructor requires the granted areas, and an empty list grants nothing.
- [x] Commands ride the ordinary dispatcher (`ReCliPlugin`), so the surface has no private route to
      the engine: `rl plan show` (stages, kernel-authored consent, refusal codes, reflink report),
      `rl plan apply [--allow-irreversible N]` (recovery first, irreversible stages declined unless
      named), `rl journal show [--tail N]`, `rl kernel recover`.
- [x] `PlatformVocabularyPlugin` declares the vocabulary points where the host is assembled. A
      contracts package carries zero implementation, so declaring them is a composition concern.
      **Recorded move**: when a second surface exists this class goes to a surface-independent
      composition package rather than being duplicated.
- [x] `Re.Sample.Managed` — the counterpart to `Re.Sample.Foreign`: an ecosystem that owns its
      bytes, claims reconcilable, and gets dry-run/idempotence/recovery without writing any of
      them. Declares one irreversible step so the consent boundary is real.
- [x] Subjects resolve by asking the vocabulary (`ReconcilableSubjects.Resolve`), never by knowing
      a game — the bridge is game-agnostic for the same reason everything else is.
- [x] `KernelBridgeTests` (5): show places not one byte and leaves no audit footprint; apply
      without consent leaves the irreversible target untouched; the second apply skips everything
      satisfied; naming the stage applies it; the journal records every intent and outcome. Proven
      against a throwaway workspace via an optional command parameter, never real data.
- [x] Dispatcher fix along the way: `CommandDeclarationBuilder.ResolveWireType` unwraps
      `Nullable<T>`, so `int?` options (`--tail`) bind instead of failing fail-fast.

Gates:
- launcher-core: 0 warning / 0 error, 19 green.
- launcher: 0 warning / 0 error, **111 green, 3 skipped** (61 Re.Cli + 26 Re.Kernel + 24 Re.Host).

Driven by hand before the tests existed: plan show → apply (irreversible declined) → re-run
(0 applied, 3 skipped) → `--allow-irreversible 1` (config.cfg lands) → journal show. The tests
now hold the same line.

---

## Slice: K2–K4 — the convergence layer, enforcement, and the first ecosystems

Plan: `~/.claude/plans/fizzy-swinging-ripple.md`. Canon: `../../docs/architecture.md`.

Done:
- [x] **K2 · Re.Kernel** — `SqliteJournal` (WAL, `synchronous=FULL`, the **barrier** as the unit of
      both atomicity and fsync), `Reconciler` (the one place an external effect happens: idempotence
      checked before the intent is journalled, a handle covering exactly the declared effects and
      dying with the step on every path, a post-check that overrules the executor), `Recovery` (four
      cases from evidence, no fifth and no "probably fine").
- [x] **K2 gate** — `Re.Kernel.CrashHarness` + `RecoveryHarnessTests`: 100 trials, real SIGKILL at a
      random instant, **every trial converged, zero quarantine**. Closes invariants 3, 4 and 7.
- [x] **K2 budget guard** — `JournalBudgetTests`: batching beats per-step journalling by >5x and a
      projected 100k-step plan stays under 10 s. The regression it guards is silent — the platform
      stays correct and simply becomes unusable at scale.
- [x] **K3 · enforcement** — `IRealm` declares what a storage area can honestly do (`LocalRealm`
      probes reflink instead of assuming it), `CapabilityBroker` refuses a plan before the first byte,
      and only a handle the kernel issued authorizes anything, so forging `ICapability` buys nothing.
- [x] **K3 · seals** — a seal enumerates what is FORBIDDEN and does not grow, where a narrow handle
      enumerates what is ALLOWED and grows with every operation. Reads still pass, so a backup plugin
      can read what it may not change. Closes invariants 1, 2 and 5.
- [x] **K3 · permissions** — `ActivationContext.HasPermission` no longer returns literal `true`.
      Grant/Revoke on the broker, denial by default, and the trust tier deliberately not consulted.
      `Re.Testing` matches, so a plugin author meets a refusal in their own test run.
- [x] **K4 · Re.Vocab.Core** — the verb vocabulary (launchable, reconcilable, snapshotable,
      presentable, enumerable) plus `Promises(Custody, Verification)`, which COMPUTES honest
      degradation instead of advertising it.
- [x] **K4 · two ecosystems** — `Re.Sample.Foreign` (the deliberately inconvenient one: foreign root,
      DRM, payload not mutable, launch by handoff) and `Re.Sample.Backup` (a plugin that names no
      game). `CrossEcosystemPayoffTests` proves the payoff: one plugin serves two dissimilar
      ecosystems and the foreign one's limits reach the report instead of being flattened.
- [x] **K4 · ADR 0004 implemented** — `IPresentableResult`: a result describes itself, a surface
      draws it. `Re.Sample.Mods` dropped its renderer and its references to `Re.Cli.UiKit` and
      Spectre, with output unchanged. Enforced by a reference-list test, transitively.

Gates:
- launcher-core: 0 warning / 0 error, 19 tests green.
- launcher: 0 warning / 0 error, **98 green, 5 skipped**.
- Invariants: **all ten green**, plus 8b. Each lives next to its evidence, never copied.

Also done:
- [x] **Invariant 6** — `QuestionChannel`: the only path from contributed code to a person. An
      unanswered question ends with a stated reason instead of hanging (the normal failure of every
      scheduled job on platforms that treat asking as an afterthought), an `IAnswerPolicy` lets a
      headless run decide in advance, and a question survives for a surface that attaches later.
- [x] **Invariant 8** — `Proposal`: cut into stages at irreversibility boundaries, nothing runs until
      its stage is approved, and **the kernel authors the consent text**. A plugin that wrote its own
      could describe an irreversible overwrite as a routine update.

Former Skips (closed in the "чистка Skip'ов" slice above): plugin quarantine circuit breaker,
OnConflict.AskUser demand channel, per-plugin secret scoping.

[B] Blocked, needs hardware: **Windows enforcement.** Measured and working on Linux (bubblewrap:
3 ms spawn, write outside the granted area refused, granted write lands). Unverified on Windows,
which is what invariant 1 rests on — and note that K3's enforcement is in-process, which is the right
first line but not the sandbox. Until answered, invariant 1 holds on Linux only, and that belongs in
the refusals rather than in silence.

---

## Slice: K0+K1 — invariants as tests + Re.Kernel.Contracts

Plan: `~/.claude/plans/fizzy-swinging-ripple.md`. Canon: `../../docs/architecture.md`,
measurements: `../../docs/validation.md`.

Done:
- [x] Read both repos against the canon. Finding: `Re.Abi` (39 types) is the finished **mechanics of
      meeting** — extension points with policy already ARE the canon's "sockets", `EntityRef` already
      gives opaque subject addressing. What is absent is the **mechanics of convergence**; `Re.Abi`
      has zero effect surface, and `ActivationContext.HasPermission` returns literal `true`.
- [x] `Re.Kernel.Contracts`: 10 carriers in 15 slots — `ICapability`, `Effect`, `Payload`,
      `StepEnvelope`, `StepId`, `Reversibility`, `Question`, `QuestionId`, `Diagnostic`,
      `OperationId`. `Re.Abi` untouched at 39.
- [x] Shared api-lock (`launcher-core/tests/shared/ApiLock.cs`): budget + domain grep in one place
      for both packages.
- [x] Approval lock for the new package: budget 15, domain grep (allowlist empty on purpose),
      `EnumsStayClosed` (ceiling 3), wire round-trip for every carrier.
- [x] `KernelInvariants.cs`: ten §7.1 invariants as facts — 2 green (09 attribution, 10 host ships no
      built-in point), 8 red `Skip` each naming its closing slice, plus `Inv08b` enforcing ADR 0004.
- [x] ADR 0001–0004, including 0003 (five refusals) — the K1 gate.

Gates passed:
- launcher-core: 0 warning / 0 error, 19 tests green (7 abi + 2 commands + 10 kernel.contracts).
- launcher: 0 warning / 0 error, 19 green + 13 skipped in Re.Host.Tests, 53 green in Re.Cli.Tests.
- K1 gate: a recorded refusal exists (ADR 0003), so the admission criterion was applied, not
  rewritten to fit.

Resolved forks:
- **Placement of the convergence types** (architecture §13.7, previously open): a second package, not
  +5 to `Re.Abi`. The boundary is **lifetime** — activation hands out long-lived services, a
  capability is handed out per step. `Capability` is per-step, so the line held on the first type
  that tested it.
- **`Grant` is not a type**: a right IS the handle; the record of its issuance is a journal row.
  Six candidates became five.
- **Presentation**: contributed code contributes a schema, surfaces render (ADR 0004). Implementation
  deferred to the vocabulary slice; enforced meanwhile by a red fact, not by prose.

Next (not started):
- [ ] K2 — `Re.Kernel`: sqlite-WAL journal with **barrier batches** (measured: K=128 gives 3.3 s vs
      407 s of journalling on a 100 000-step plan; hardware ceiling 511 fsync/s), step cycle, and
      `Recover()` with the kill -9 harness at its measured threshold (100/100, zero quarantine).
- [ ] K3 — `IRealm` with honest `features`, handles, seals, CoW quarantine tied to `features` not to
      trust (measured: 1% of tree via reflink); `HasPermission` stops returning `true`.
- [ ] K4 — `Re.Vocab.*` out of `Re.Contracts.Games`; first ecosystem = the **inconvenient** one
      (foreign root with DRM). Turns invariants 06, 08, 08b green.

[B] Blocked, needs hardware: **Windows enforcement.** Measured and working on Linux (bubblewrap:
3 ms spawn, write outside the granted area refused, granted write lands). Unverified on Windows,
which is what invariant 01 rests on. Until answered, K3 closes invariant 01 on Linux only and that
must be written in the refusals, not left silent.

---
## Slice: v0 — foundation (Re.Abi + broker + lock)

Plan: `../relauncher-v0-foundation-plan.md` (moved to ReLauncherEx root).

Done:
- [x] Scaffold launcher/ (config, slnx, src/tests) — commit `2d3e325`
- [x] Re.Abi 39 types (§4.1–4.11) + wire-first — commit `2d3e325`
- [x] Locks: API approval + budget ≤45 + domain-grep — commit `2d3e325`
- [x] Re.Host broker + Re.Testing + 9 behavioral tests — commit `0f84bc1`
- [x] Review fixes: structural domain-grep, per-plugin events, migrations, AddPlugin(PluginId),
      idempotent ApplyAsync, PendingInvariants — commit `749c74f`
- [x] Allowlist rework: structural match instead of text; `schemaVersion` → `version`
      (in log after review, design-discussion session)

In progress:
- [ ] (closed) — slice complete

---

## Slice: v0.2 — command dispatcher + CLI + context

Plan: `../relauncher-cli-dispatcher-plan.md`.

Done:
- [x] Re.Host command dispatcher (AddCommand consumer) — commit `66d7d31`
- [x] Re.Contracts.Games: GameDefinition + point re.games/definitions — commit `ac53e3a`
- [x] Re.Cli project + Spectre.Console as-is — commit `938437c`
- [x] Context resolution --game (flag > persistent > none)
- [x] Commands rl game / rl game select / rl plugin list / rl hello
- [x] --json output
- [x] Re.Cli.Tests (12 cases: dispatcher, context, e2e, json, plugin list, prompt invariant) — commit `6a217d1`
- [x] Update launcher.slnx (Re.Cli, Re.Contracts.Games, Re.Cli.Tests)

In progress:
- [ ] (closed) — slice complete

Notes:
- `GameDefinition` self-contained (own `GameId`); Instances/Content contract packages deferred to
  the instances slice (plan §2.5 dependency did not exist in repo).
- CLI commands ride the same dispatcher as plugin commands: `CliApp` registers a built-in
  `re.cli` plugin via `AddCommand`; Spectre adapters dispatch through `host.DispatchAsync`.
- `IPrompt` stays a `NotSupportedException` stub (GUI slice); recorded as skipped PendingInvariant
  in Re.Cli.Tests.
- Spectre autocomplete fork (`Spectre.Console.AutoCompletion` in ReProject) still undecided — not
  wired in v0.2.

---

## Resolved design forks (for the next session)

- **EP naming**: the "game definition" entity moved out of Re.Contracts.Instances into its own
  package Re.Contracts.Games; point `re.instances/games` → `re.games/definitions` (pattern
  "point name = contribution type pluralized", like sources/providers/composers).
- **Spectre fate**: Spectre.Console as-is (from old ReLauncher, together with an autosuggest fork —
  the fork's fate still undecided).
- **Repo-registry §10.3** (rl game list/install, manifest §6, signing §8) — deferred to a separate
  plan.
- **AskUser without GUI** behaves like Fail (Conflicted); unblocks with the GUI layer.

---

## Slice: v0.3 — declarative command layer (Re.Contracts.Commands + Re.Cli)

Plan: `local://relauncher-command-surface-plan.md` (approved; structure superseded by the
collapse fork below — the plan's contracts and host work shipped, its surface layer was merged
into Re.Cli).

Done:
- [x] Re.Contracts.Commands: ParamDeclaration/CommandDeclaration/CompletionRequest + ICompletionSource
      + [Argument]/[Option]/[Flag]/[Completer] attributes; JSON-serializable declaration invariant
- [x] Re.Host: registry carries CommandRegistration (declaration + types + CompleterConfig);
      CommandDeclarationBuilder (fail-fast: missing attribute, unsupported type, duplicate wire
      name, duplicate position, non-bool flag); Declarations/CommandDescriptor/DispatchObjectAsync/CompleteAsync
- [x] Re.Cli (packable, one project): CommandLineParser (declarative tokenizer; verb = id words;
      ambiguous family word → shortest trailing word), SpectreRenderer + JsonRenderer (selected by
      `--json`, `Register{TOut}` hook replacing the typed registry, property-table fallback),
      Ui/Skin component toolkit, GameContextResolver (moved from Re.Cli.deprecated), CliApp
      (global flags, aggregate declarations, TIn construction by wire-name), ReCliPlugin
      (id re.cli; builtin game/game select/plugin list as ordinary plugin commands)
- [x] Tests: Contracts approval + serializability; Re.Cli.Tests 45 (builder, fail-fast, CliApp e2e,
      context rules, builtin==plugin, completion, renderer hook, tokenizer, renderer smoke, Ui)
- [x] Re.Cli.deprecated untouched (dead snapshot, still excluded from slnx)

In progress:
- [ ] (closed) — slice complete

Notes:
- `--json` is a render strategy (global flag), not a parser branch; `--game` global flag injects
  into the command's `game` wire parameter so flag > persistent holds anywhere in argv.
  **Superseded in v0.4** (decision A3): `--json` is the framework's envelope, and `--game` is an
  ordinary parameter of the commands that declare it — so it is written after the command, not
  anywhere in argv.
- Completion engine (autosuggest fork) not wired — contract + host CompleteAsync ready; sibling
  values currently unbound (null) per dependency key, fed by the future engine.
  **Superseded in v0.4**: Respect's completion engine is wired, and sibling values arrive as the
  text that was typed (decision A5).
- Spectre.Console.Cli lacks dynamic command registration → CommandLineParser is a thin
  tokenizer over declarations. **Superseded in v0.4**: that is the reason the tokenizer existed,
  and the reason Respect replaced both.

### Resolved design fork (post-slice, committing to the pre-compaction decision)

- **Collapse (commit `513d087`)**: Re.Surface + Re.Surface.Spectre + Re.Ui merged into ONE
  packable `Re.Cli`; `ISurfaceRenderer`/`ICommandLineParser`/`IRenderer{T}`/`IRendererRegistry`
  deleted. Replaceability never materialized (Spectre is the only terminal here), the layers
  added boilerplate, and plugins could not reach the host-side registry anyway (hard-lint: a
  plugin references only contracts). Re.Cli now holds the tokenizer, Spectre + JSON renderers
  (identified by `--json`), a concrete `CliApp.RegisterRenderer{TOut}` hook replacing the typed
  registry, the Ui/Skin component toolkit, GameContextResolver and the built-in ReCliPlugin
  (id `re.cli`, renamed from ReSurfacePlugin). ReCli is packable but references Re.Host, so
  third-party plugins still never see it — rich per-type rendering is a CLI-side concern
  (built-in commands / composition root), authored with Ui primitives. Deprecated `Re.Cli.deprecated`
  still untouched. Tests merged into one Re.Cli.Tests (45; suite 71 green).

### Resolved design fork (naming + the plugin-styling goal — session correction)

- **Goal was misread once**: the real point of a UI layer is that *third-party plugins* render a
  unified interface (like iOS), not that the surface is replaceable. Collapsing Ui into Re.Cli
  hid the toolkit from plugins (Re.Cli → Re.Host → hard-lint). Corrected.
- **Naming pattern `<Surface>.Kit`**: bare `Ui` is non-obvious when many surfaces exist. Agreed:
  `Re.Cli.UiKit` now, later `Re.Gui.UiKit`, `Re.Tui.UiKit`, `Re.Web.UiKit`. Prefix = surface,
  suffix = kind. Public surface, must be self-describing.
- **Extraction (commit `49e17e0`)**: `src/Re.Cli.UiKit` — packable, clean (Spectre + ImageSharp,
  no Re.Host, no contract packages), so plugins CAN reference it without violating hard-lint.
  Carries Ui primitives (Theme-aware borders), `Skin.Head`, the shared `RendererRegistry.Default`
  (the CLI resolves against it; closing the old host-side-reachability gap), and the
  property-table `Fallback`. `Re.Cli` SpectreRenderer consults the shared registry.
  Plugin-side demo: a plugin registers its `AccountInfo` renderer in its own `Configure` and
  draws a skin+account card in the unified style. Tests merged into Re.Cli.Tests (46; suite 72).

---

## Slice: v0.4 — Respect.CommandLine (own framework replaces Spectre.Console.Cli)

Plan: `local://drifting-forging-crescent.md` (approved; 11 steps, all shipped). Companion
repository: `../../Respect.CommandLine` (v0.1.0-preview.1), consumed by three `ProjectReference`s.

Why: `Spectre.Console.Cli` cannot register commands at runtime, and "commands as data" is the whole
point — a `CommandDeclaration` is derived by reflection from a `TIn` record and may arrive from a
plugin while the process is running. The v0.3 answer was a hand-written tokenizer over declarations;
Respect replaces it with descriptors separate from handlers, contributions carrying a `ParentPath`,
a two-lane `IOutput`, POSIX exit codes, help, and completion.

Done:
- [x] `Re.Sample.Mods` moved out of `src/` into `samples/` — commit `5cb6072`
- [x] ABI command ids translated in one place (`RespectAdapter.ToRespectId`/`SplitPath`/
      `ProviderName`) — commit `495fd09`
- [x] `Spectre.Console.Cli` orchestrator removed (`CliApp`, `CommandLineParser`, `ParseResult`,
      `SpectreRenderer`, `JsonRenderer`, `Re.Cli.deprecated/`) — commit `3587c6d`
- [x] One factory for the application: `ReCliApplication.Create(host, options)` — commit `698a016`
- [x] Commands mounted by declaration path, with the ancestor groups synthesized — commit `80d5cf4`
- [x] Built-in `re.cli/game.show` renamed to `re.cli/game` — commit `377b58f`
- [x] Input bound from the declaration's wire names, not from CLR names — commit `08957c7`
- [x] Handler failures left to the invoker (cancellation is 130, not 1) — commit `08f70e8`
- [x] Machine output through the envelope; no Spectre in machine mode — commit `f198c64`
- [x] Completion resolved by the host, with sibling values and `[Completer(Config = …)]`
      — commit `a3d36a8`, contracts documented in launcher-core `fb49486`
- [x] Output contract asserted end-to-end: capture through `ApplicationOptions.StandardOutput`/
      `StandardError`, completion driven as a shell drives it — commit `045eb33`
- [x] `Spectre.Console.Cli` version dropped from both repositories — commits `b36747e`,
      launcher-core `567b05b`
- [x] `rl game select` refuses in the plugin's own words when nothing declares the games point
      (`PluginHost.TryExtensionPoint`) — commit `66843c7`
- [x] Fallback table renders a single-value wrapper as its value, not as
      `PluginId { Value = re.cli }` — commit `3524aed`
- [x] `tests/Re.Cli.deprecated.Tests` deleted: it covered the `CliApp` removed in `3587c6d`, and
      could not have built since the repo split (it project-references `src/Re.Testing`) — commit
      `fd7d1db`
- [x] `README.md` rewritten for the split repositories and the envelope form of `--json`; both
      `AGENTS.md` corrected to `master`

In progress:
- [ ] (closed) — slice complete. Gates: `dotnet build` 0W/0E in both repositories;
      launcher-core 9, `Re.Host.Tests` 17 (+4 skipped), `Re.Cli.Tests` 53.

### Decisions

- **A1. Mounting is mechanical.** A command's path is the dotted segments of the local part of its
  id: with a `/`, the part after the last one; without, the whole id minus its first word. The last
  word is the descriptor's name, the rest is the contribution's `ParentPath`, and every ancestor
  without a command of its own gets a handler-less group (a bare call then answers
  `MissingSubcommand`/exit 2). The old tokenizer resolved `game` to `game.show` by "shortest
  trailing word", which was an accident of `show` being shorter than `select`, not a design.
  Group synthesis runs **once over all plugins** under a fixed `SourceId`, because
  `CommandRegistry` re-attributes a contribution to the registering provider's `SourceId` — from a
  per-plugin provider, two plugins needing one group name produce two roots and one is shadowed.
- **A2. `rl game` is kept** by renaming the built-in command's id rather than moving the surface to
  `rl game show`. The command is then a root that both answers and hosts `select`.
- **A3. `--game` stays a command parameter**, no global option. `GameContextResolver.Resolve`
  already implements flag > persistent file > none, and a global option of the same name would
  print `ShadowedGlobalOption` on every run of every command declaring it.
- **A4. `--json` is the Respect envelope.** The payload moved from the root into `.data`, usage
  errors are exit 2 on standard error, and a command failure arrives in `diagnostics` instead of a
  hand-rolled `{"error":{…}}`. Ids keep their object form (`{"id":{"value":"…"}}`) because that
  shape already shipped; flattening it is a separate decision.
- **A5. Sibling values for completion are text, as typed.** Completion runs on a line that is not
  finished, so converting a value by its `WireType` would require a half-typed value to be valid.
  `CompletionRequest.SiblingValues` is `IReadOnlyDictionary<string, object?>` already; only the
  documentation changed.
- **A6. `RendererRegistry` keeps its shape.** A renderer callback is handed no `IAnsiConsole` and
  writes to the process-global `AnsiConsole`, so it cannot be pointed at a test buffer by
  parameter. In machine mode the renderer is not called at all (the branch is before the call), and
  breaking a public UiKit signature for the migration is not worth it. The price is that
  prose-lane tests swap the global console and must not run in parallel — which they already did
  not.

### Not done, deliberately

- **A global `--game` anywhere in argv.** `rl --game mc mods list` is now written
  `rl mods list --game mc`. The deleted `FilterGlobalFlags` accepted the flag anywhere and stripped
  it out of argv; the WORKMAP sentence about "a global flag anywhere in argv" no longer holds. To
  restore it: an entry in `ParserOptions.GlobalOptions` plus a rule that no `OptionDescriptor` is
  emitted for a parameter whose name matches a global option.
- **The closed set of an enum's values.** `ParamDeclaration` does not carry the members of an enum,
  so the allowed values appear neither in help nor in completion, and a wrong one is caught when
  binding rather than by the parser. The full fix is a new member on the **frozen ABI** with the
  approval tests re-approved; reflecting the enum off `TIn` inside the bridge would work only for
  in-process plugins and would quietly disagree with "a declaration is data".
- **A childless synthesized group.** If a group's only child is dropped by an id conflict, the
  group survives in help and a bare call answers `NoHandler`/exit 1 instead of exit 2. Closing it
  means synthesizing after contributions are accepted, i.e. inside `CatalogBuilder`.
- **Dynamic plugin loading against early group synthesis.** Because synthesis must see every
  plugin's declarations at once (A1), it happens when the catalog is first built. A plugin
  installed later brings children whose parent group does not exist (`UnknownParentPath`, children
  dropped with a warning). Static composition hides this today; when loading becomes dynamic, the
  per-plugin providers must become one provider per host.
- **A machine-mode failure says nothing on standard error.** A diagnostic the handler never wrote
  itself reaches the envelope and stops there, so `cmd --json >/dev/null` shows a person nothing.
  Prose mode does write it. This is framework behaviour, asserted as it is rather than argued with.

Notes:
- `Re.Cli` is packable and Respect arrives through three `ProjectReference`s into a sibling
  repository. **Before publishing**, each must become a `PackageReference` with a matching entry in
  `Directory.Packages.props`; a project reference across repositories does not survive packing.
- `CompletionService` throws when two providers share a name, so a provider key carries the plugin
  id as well as the command id and parameter name (`plugin:command:param`): two plugins declaring
  one command id is a conflict the catalog diagnoses by dropping one side, and a shared key would
  either abort startup or answer the surviving command with the dropped plugin's completer.

---

## Plans (location)

- `../relauncher-v0-foundation-plan.md` — v0 foundation (done)
- `../relauncher-cli-dispatcher-plan.md` — v0.2 (done)
- `local://relauncher-command-surface-plan.md` — v0.3 (done; structure superseded, see the slice)
- `local://drifting-forging-crescent.md` — v0.4 Respect.CommandLine (done)
- Design doc: `../relauncher-platform-design-doc.md` (in ReProject.Repos)
- Change context: `../CHANGE_CONTEXT.md`