# ReLauncherEx launcher — workmap

Live tracker of slice/plan progress. Rule: every completed slice step updates the "Done"
section; every started one — "In progress"; any block is recorded with its reason.

Statuses: [x] done · [~] in progress · [ ] not started · [B] blocked (reason)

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
- Completion engine (autosuggest fork) not wired — contract + host CompleteAsync ready; sibling
  values currently unbound (null) per dependency key, fed by the future engine.
- Spectre.Console.Cli lacks dynamic command registration → CommandLineParser is a thin
  tokenizer over declarations.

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

## Plans (location)

- `../relauncher-v0-foundation-plan.md` — v0 foundation (done)
- `../relauncher-cli-dispatcher-plan.md` — v0.2 (in progress)
- Design doc: `../relauncher-platform-design-doc.md` (in ReProject.Repos)
- Change context: `../CHANGE_CONTEXT.md`