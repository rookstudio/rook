# Known gaps

This is the current, deliberately bounded behavior. A declaration is not a shipping feature until
production composition registers a backed operation and a test exercises it.

## Distribution

- The official registry release is not published yet. The default source URL points at a file that
  does not exist on `main`, so a fresh installation cannot discover games or providers until a
  release artifact is published or `RL_REGISTRY` is set.
- Registry signing and module signing remain opt-in deployment concerns. The current official
  packages are unsigned and load under permissive trust; no production signing key is configured.
  A signed index with a pinned key is supported, but is not the default.
- Package publication is manual. The registry and module repositories have build/package scripts,
  not a release workflow that produces a stable URL and revocation feed.

## Modules and trust

- Modules are trusted startup code in the launcher process. Signatures are admission control, not
  a sandbox. A module can read the launcher's filesystem, environment and network.
- `Re.Module.Sdk` bundles the module-facing contracts and host services, including
  `PluginHost`/`KernelWorkspace` workflows, with their public NuGet dependencies. It is still a
  compile and conformance boundary, not a sandbox or a separately deployable launcher process.
- `Re.Module.Testing` is a source/project-reference test host, not a standalone NuGet package;
  external scaffolds use conformance unless they add that project reference.
- The `rl game select/show` context commands have no production game-definition contributor yet;
  module workspaces and per-game commands are the supported path. The persisted selection is kept
  for a future contributor rather than silently removed.
- There is no out-of-process or WASM module execution path. Adding one is a separate module ABI,
  not a retrofit of `ILauncherModule`.
- Installing, enabling or removing a module takes effect at the next process start; there is no
  hot unload. Module install/update is a local package operation; registry installs resolve
  dependency ranges, but this is not a general-purpose package manager.
- The account provider modules declare game-session capabilities. Microsoft currently advertises
  the Minecraft Java session flavor; a different game that needs another identity shape needs its
  own capability/provider contract.

## Product behavior

- Shared profiles move by code, file or feed. There is no hosted discovery directory or account
  backend. A follower needs the owner to publish a new revision; the daemon's tracked sync is the
  unattended path, while a one-shot CLI process schedules nothing.
- Shared attachments are capped at 24 MiB total. Worlds and large asset packs remain outside the
  feature.
- Plan-time metadata reads happen before a reconciliation capability exists and are outside the
  effect journal. The cache is rebuildable; the read is not a kernel effect.
- An interrupted operation is recovered and surfaced; it is not resumed from its middle. Recovery
  reconciles effects, it does not replay the remaining plan.
- Writing reconciliation refuses a store and world on different volumes instead of silently
  copying. Relocate the store to the world volume.
- Live children do not survive a daemon restart. The operation ledger and attach/replay do.

## Desktop and platforms

- The desktop shell is an early shipping surface. The Linux bundle and package lifecycle are built
  and checked; Windows and macOS bundles are not built or started on native runners here.
- Windows and macOS daemon sockets, credential storage, process supervision and packaging remain
  unverified. The manual desktop workflow is not a native acceptance run.
- Linux Secret Service is required for online credentials. There is no plaintext fallback.
- Native Windows/macOS live checks for Steam and the game clients are not part of the gate.

## Games

- Minecraft, Sunrise, Terraria, RimWorld and Valheim are separate modules in `rook-games`.
  Their hermetic journeys are in the games gate; live JVM/Steam checks remain opt-in and are
  documented in each game's README.
- Terraria is Steam-only. Steam owns its install, updates and process; the launcher reports
  ownership as unknown and refuses a launch it cannot prove.
- Minecraft's plan and install path is proven against the gate's stub and an opt-in live client.
  A cold live run needs network, a display and a managed Java runtime.
- ReLib's own `DescribeNatives`/`ExtractNativesAsync` still key on the legacy `natives` map. The
  launcher's projection handles both LWJGL forms; the library follow-up is tracked upstream, not
  hidden here.

## Deliberate non-goals

- No game-specific compatibility layer for store DRM or anti-cheat.
- No hosted launcher account, telemetry service or profile directory.
- No claim that a signed module is sandboxed.
- No release claim for a platform that has not been built and started on that platform.
