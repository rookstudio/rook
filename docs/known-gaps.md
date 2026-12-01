# Known gaps

This is the current, deliberately bounded behavior. A declaration is not a shipping feature until
production composition registers a backed operation and a test exercises it.

## Distribution

- The official registry is published from the generated `registry` branch of `rook-registry`, and
  its package archives are immutable GitHub release assets. The default index is a raw static file
  with a jsDelivr mirror; neither endpoint uses the GitHub REST API, so discovery does not spend
  API quota. `RL_REGISTRY` still overrides the default for local or community sources.
- The official registry documents and module manifests are signed with one ECDSA P-256 key. The
  launcher embeds the public half
  (SHA-256 `f2c4b8bea365d725fddfa185b2466dc55281ebb6a34c23ceefbcb6b819f30f4e`), so both registry
  documents and official module manifests verify without deployment configuration. The private key
  stays outside the repository. Rotation requires a new launcher build with the replacement public
  key; third-party publishers can sign with their own key and a deployment-supplied anchor.
- The registry branch publishes a signed `revocations.json` (currently empty), and the launcher
  reads it from raw.githubusercontent.com with a jsDelivr mirror, a 15-minute cache and offline
  grace. Withdrawing a version is a deliberate edit to the generator followed by re-signing and a
  registry release; the feed never changes as a side effect of publishing packages. A key compromise
  still needs a new launcher anchor, because the feed is signed by the same release key.
- Package publication is manual through `rook-registry/scripts/release-registry.sh`. There is no
  CI release automation; an expired or withdrawn release is handled by republishing the branch, not
  by deleting the release assets.
- The launcher and official module packages are still `1.0.0`; no public release tag has been cut
  from this tree. `ModuleContract.Version` stays `1` because the module contract surface did not
  change in this wave; the contract types moved to `Re.Module.Contracts` with the same names and
  members. Kernel-contract additions (`KernelRealmRoot`, `StepEnvelope.Root`, `fs.delete`) are
  additive, binary-compatible and covered by the kernel approval lock; they do not justify forcing
  every module to rebuild. Bump the contract only with a `Re.Module.Contracts` surface change, and
  bump package versions when the first release is tagged.
- The gate writes `SHA256SUMS` for the release archives and signs it with the release key only when
  `RL_RELEASE_SIGNING_KEY` is set; a release published without the key is checksum-only. A signature
  proves the sums came from the release key, not that the `install.sh` that checked them is
  authentic. Obtain the sums through the release channel, not from the same host that served the
  archive.

## Modules and trust

- Modules are trusted startup code in the launcher process. Signatures are admission control, not a
  sandbox: a module can read the launcher's filesystem, environment and network.
- A malformed command declaration is a registration diagnostic naming the plugin; that declaration
  loses its handler and the rest of the surface stays live. A module whose `Register` throws is not
  loaded, and the base CLI still runs. This is degradation, not isolation: admitted code remains
  trusted in-process code.
- `Re.Module.Contracts` and `Re.Module.Sdk` are packages, not isolation. Contracts owns the entry
  contract, conformance, product/account/share seams, progress and daemon submit contracts; Sdk is
  the full package with a compatibility shim for the old entry names. The gate packs both and
  compiles a consumer against each. Out-of-process or WASM execution is a separate module ABI, not
  a package reshuffle.
- `Re.Module.Sdk` bundles `Re.Cli.UiKit`, and the Minecraft module references that surface assembly
  directly. Progress rendering lives in `Re.Cli`; `Re.Product` carries only the progress contract
  and an injected `IProgress` seam.
- `Re.Module.Testing` is a source/project-reference test host, not a standalone NuGet package;
  external scaffolds use conformance unless they add that project reference.
- A `signatureVersion: 2` module signature covers every file in the module directory and the
  loader refuses an unlisted DLL. All official packages published from `registry-2026-11-29.2` are
  v2. `signatureVersion: 1` remains accepted for third-party packages and is reported as
  `signed-entry-only`; pinned trust accepts it. Registry installs additionally verify a whole-archive
  SHA-256 before extraction; a local directory install has no archive digest, so only v2 binds
  sibling files.
- `rl module verify` is trust-only: it reads a package's manifest and verifies compatibility,
  digest, signature, revocation and declared dependencies without loading the assembly. `install`,
  `update`, `rollback` and `registry install` do load and run the package's module code during
  staging validation, because that is how the host proves it can construct the module. Installing a
  package therefore executes trusted code even when its signature later fails the deployment policy
  at startup.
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
  backend; a follower needs the owner to publish a new revision. Tracked daemon sync is the
  unattended path; a one-shot CLI process schedules nothing.
- Shared attachments are capped at 24 MiB total; worlds and large asset packs remain outside the
  feature.
- Plan-time metadata reads happen before a reconciliation capability exists and are outside the
  effect journal. The cache is rebuildable; the read is not a kernel effect.
- An interrupted operation is recovered and surfaced, not resumed from its middle: recovery
  reconciles effects, it does not replay the remaining plan.
- Writing reconciliation refuses a store and world on different volumes instead of silently
  copying. Relocate the store to the world volume.
- Live command children do not survive a core-daemon restart, and the child itself is not resumed.
  The operation ledger and attach/replay do: kernel work stays in the durable journal, and command
  sessions persist summary, frames, error and exit code in product.db, so a restarted daemon lists
  and replays that history.
- One operation ledger: the C# daemon (`rl daemon run`) owns command execution, sequence-numbered
  event history and the merged operation list. The Rust `relaunchd` edge serves the desktop over
  loopback TCP and forwards every RPC to that daemon over a Unix socket, keeping no store of its
  own; `rl ops list` and the desktop see the same operations.

## Desktop and platforms

- The desktop shell is an early shipping surface. The Linux bundle and package lifecycle are built
  and checked only when Flutter is installed; the gate skips that step, with a message, otherwise.
  Windows and macOS bundles are not built or started on native runners here.
- The desktop client requires the daemon token file (first of `RELAUNCHD_TOKEN_FILE`,
  `$XDG_RUNTIME_DIR/relauncher/daemon.token`, `$XDG_STATE_HOME/relauncher/daemon.token` or
  `$HOME/.local/state/relauncher/daemon.token`) and reports `DAEMON_TOKEN_MISSING` when none is
  readable; it cannot drive another user's daemon or a different runtime directory.
- Windows and macOS daemon sockets, credential storage, process supervision and packaging remain
  unverified; the manual desktop workflow is not a native acceptance run, and native Steam/game
  client checks are not in the gate.
- Launcher updates are signed but need a hosted `update.json` plus `.sig` and the release archive's
  `SHA256SUMS`/`.sig`; the repository ships `scripts/build-update-manifest.sh` but no public update
  host. `rl update apply` replaces the CLI tree and the desktop must restart.
- The desktop shell has no tray icon, single-instance focus handoff or full localization yet; its
  copy is English and the shared prism_ui control strings are the only localization seam.
- Linux Secret Service is required for online credentials; there is no plaintext fallback.

## Games

- Minecraft, Sunrise, Terraria, RimWorld and Valheim are separate modules in `rook-games`. Their
  hermetic journeys are in the games gate; live JVM/Steam checks remain opt-in and are documented in
  each game's README.
- Terraria is Steam-only: Steam owns its install, updates and process, and the launcher reports
  ownership as unknown and refuses a launch it cannot prove.
- Sunrise's installer downloads and unpacks directly, and Steam-owned install/update/launch
  (Terraria, Valheim) is an external handoff. Those effects are not journalled, so kernel recovery
  does not reconcile or replay them; the module or Steam owns cleanup. Minecraft, Terraria's mod
  files, RimWorld and Valheim use the journaled path, including roots outside the kernel workspace.
  See the 2026-11-29 amendment in [`canon.md`](canon.md).
- Minecraft's plan and install path is proven against the gate's stub and an opt-in live client; a
  cold live run needs network, a display and a managed Java runtime.
- ReLib's own `DescribeNatives`/`ExtractNativesAsync` still key on the legacy `natives` map. The
  launcher's projection handles both LWJGL forms; the library follow-up is tracked upstream.

## Deliberate non-goals

- No game-specific compatibility layer for store DRM or anti-cheat.
- No hosted launcher account, telemetry service or profile directory.
- No claim that a signed module is sandboxed.
- No release claim for a platform that has not been built and started on that platform.
