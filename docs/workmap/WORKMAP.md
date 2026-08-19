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

## Plans (location)

- `../relauncher-v0-foundation-plan.md` — v0 foundation (done)
- `../relauncher-cli-dispatcher-plan.md` — v0.2 (in progress)
- Design doc: `../relauncher-platform-design-doc.md` (in ReProject.Repos)
- Change context: `../CHANGE_CONTEXT.md`