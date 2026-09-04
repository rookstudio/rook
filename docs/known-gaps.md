# Known gaps

What this repository does **not** do, written down on purpose. A gap that is recorded is a decision; a
gap that is only discovered later was a lie by omission. Each entry says what is missing, why it is
acceptable today, and what closing it costs.

## Platform mechanism

- **Only one verb is served in earnest.** `Re.Vocab.Core` declares six aspects (Launchable,
  Snapshotable, Presentable, Enumerable, Contains, Reconcilable) and the samples claim them, but the
  kernel commands serve `Reconcilable` alone. `Launchable` is claimed by `Re.Sample.Managed` and
  `Re.Sample.Foreign` and answered by nobody: there is no `rl launch`, no supervisor, no process
  effect family. A declared verb nothing serves is a promise, so this is the next slice, not a
  footnote.
- **The effect surface is filesystem-only.** Every `Effect` in the code carries kind `"fs"`; the
  single `"net"` in the tree is `EnforcementTests.cs:314`, where it exists to be refused. `"proc"`
  arrives with `launch`.
- **No out-of-process executor exists.** The wire round-trip locked in
  `Re.Kernel.Contracts.ApprovalTests` is justified by a step reaching a sandbox in another process.
  The only `Process.Start` in the kernel is the reflink probe. The lock is anticipatory; see
  `launcher-core/docs/adr/0002`.
- **No plugin is loaded as a third party.** The samples are `ProjectReference`s compiled into the
  app: no manifest, no signature check, no `AssemblyLoadContext`, no unload. So "an ecosystem cannot
  obtain `Trusted`" is enforced at the composition root (`PlatformTrust`) rather than at a trust
  boundary, and `PluginHost.AddPlugin` still takes the caller's word for a tier.
- **Vocabulary points are declared by a surface.** `PlatformVocabularyPlugin` declares the platform's
  points from inside `Re.Cli`, because a contracts package carries zero implementation and the CLI is
  the only assembled host today. With a second surface it moves to a surface-independent composition
  package rather than being duplicated — a scheduled move, recorded here so it is not a forgotten one.
- **Enforcement is measured on Linux only.** bwrap containment, the refusal of a step reaching outside
  its area, and reflink materialization are measured here; nothing is verified on Windows because
  there is no machine. Invariant 1 is therefore closed on Linux and open on Windows, and that belongs
  in this list rather than in a footnote to a green suite.
- **There is no CI.** Neither repository has a git remote, so `gate.sh` is run by hand. The script is
  written so that CI, when a remote exists, runs exactly it and adds nothing of its own.

## Command surface

Carried over from the Respect.CommandLine slice; each is a deliberate omission with a known price.

- **A global `--game` anywhere in argv.** `rl --game mc mods list` is written `rl mods list --game mc`.
  To restore the free position: an entry in `ParserOptions.GlobalOptions` plus a rule that no
  `OptionDescriptor` is emitted for a parameter whose name matches a global option.
- **The closed set of an enum's values.** `ParamDeclaration` does not carry an enum's members, so
  allowed values appear in neither help nor completion and a wrong one is caught when binding. The
  full fix is a new member on the **frozen** ABI with the approval tests re-approved; reflecting the
  enum off `TIn` inside the bridge would work only for in-process plugins and would quietly disagree
  with "a declaration is data".
- **A childless synthesized group.** If a group's only child is dropped by an id conflict, the group
  survives in help and a bare call answers `NoHandler`/exit 1 instead of exit 2. Closing it means
  synthesizing after contributions are accepted, i.e. inside `CatalogBuilder`.
- **Dynamic loading against early group synthesis.** Synthesis must see every plugin's declarations at
  once, so it happens when the catalog is first built. A plugin installed later brings children whose
  parent group does not exist (`UnknownParentPath`, children dropped with a warning). Static
  composition hides this; when loading becomes dynamic, the per-plugin providers must become one
  provider per host.
- **A machine-mode failure says nothing on standard error.** A diagnostic the handler never wrote
  itself reaches the `--json` envelope and stops there, so `cmd --json >/dev/null` shows a person
  nothing. Prose mode does write it. Framework behaviour, asserted as it is rather than argued with.

## Packaging

`Re.Cli` is packable and Respect arrives through three `ProjectReference`s into a sibling repository.
**Before publishing**, each must become a `PackageReference` with a matching entry in
`Directory.Packages.props`: a project reference across repositories does not survive packing.
