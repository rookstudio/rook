# CLI performance

Status: current · Owner: rook · Read next: [Native candidates](native-candidates.md), [proposed module budgets](sandbox-performance.md)

The launcher is one short-lived process per command. A command pays runtime start, the product
store, module admission and registration, plugin composition, catalog construction, then the
command's own reads. Measure the whole path before optimizing one phase.

## Measurement

`RL_TRACE_TIMING=1 rl <command>` writes cumulative process-relative phase marks to stderr. Use the
installed self-contained `rl` (the release profile is ReadyToRun and single-file); a
framework-dependent debug publish measures the runtime, not the product.

The table below is seven runs on this host with 18 modules, warm module snapshots and a 94 KB
product database. It is a budget, not a CI threshold.

| Command | Median | Dominant work |
|---|---:|---|
| `rl` (home) | ~0.39 s | full module composition + catalog, no game probe |
| `rl module list` | ~0.40 s | full module composition + entry inspection |
| `rl status` | ~0.58 s | composition plus every game's status and one batched stats read |
| `rl doctor` | ~0.58 s | composition plus every doctor probe |
| `rl drg status` | ~0.36 s | DRG + Mint composition plus profile/audit/integration reads |
| `rl recipe status repo` | ~0.37 s | recipes + loaders + thunderstore composition plus one pack's inspection |
| `rl proton list` | ~0.25 s | proton + library.local composition |
| `rl steam list` | ~0.22 s | steam-only composition |
| `rl library list` | ~0.64 s | aggregator: all game/status providers plus library, recipes, accounts, proton and steam |
| `rl completion bash` | ~0.37 s | full CLI composition to render the completion script |

A representative `rl status` trace:

```
store/jobs 27 ms
settings   37 ms
manifests  77 ms   (18 manifests)
modules   290 ms   (admission, assembly load, Register)
host      339 ms   (plugin Configure/activation/topology)
catalog   356 ms   (routes, commands, groups)
status    ~581 ms  (game cards and stats; command median)
```

## Heavy operations

| Operation | Where | Quantity on this host | Notes |
|---|---|---:|---|
| Module manifest scan and fingerprint | `LauncherModuleLoader.Load`, `ModuleFingerprint` | 18 manifests, ~170 source files | Every command; the metadata fingerprint is always recomputed, while a ready snapshot skips the source copy and source-side trust/ABI/dependency passes |
| Module assembly load + `Register` | `LauncherModuleLoader` admission loop | 18 assemblies, ~100–190 ms | Recipes, DRG, Thunderstore and Proton dominate; it is cold JIT plus registration I/O |
| Plugin resolution and activation | `Re.Host.PluginHost` | ~45 plugins | Commands are declarations on active plugins; the catalog cannot be built earlier |
| CLI catalog | `Re.Cli.ReCliApplication` | ~250 static commands | Route/descriptor validation and group synthesis (~17 ms in the `status` trace) |
| Recipes embedded pack catalog | `Re.Module.Recipes.PackCatalog` | 2.4 MB embedded JSON / 333 packs, 27,600 allowed paths | Parsed and re-validated from signed embedded resources on every startup (~80 ms with cold JIT); recipe-only registration is ~104 ms total |
| Loader integrity | `LoaderInstaller.Inspect` | 22–26 files per installed pack | Full SHA-256 by design; required for install/remove/verify |
| Steam launch config | `SteamLaunchConfigurationProbe` | 54.6 KB `config.vdf`, userdata docs | Memoized per process by `(path, length, mtime)`; no bridge between processes |
| Play stats | `PlayStatsService` | one SQLite read per page | `status` batches all games through `ListGamesAsync`; no per-card scans |
| Content deployment scan | `ContentDeploymentScanner` | capped at 200k files / 512 MB | Shallow scans reuse recorded size/mtime/digest proofs and skip untracked byte hashes |
| DRG pak audit | `DrgAudit`, `DrgIntegrator` | 21 paks, one 317 MB main pak | Status uses marker input digests and cached audit/integration state; deep verify still reads bytes |
| Doctor content-store usage | `KernelWorkspaceInspection.ReadRootUsageAsync` | all blobs when a target exists | Skipped entirely when no store capacity target is configured |

## Read-only commands and disk writes

Read-only commands still open SQLite in read-write mode because repair/quarantine paths may need to
write. They do not create the process-session directory, do not adopt the session ledger, do not
flush a module snapshot, and do not take the daily database snapshot. The daily restore point is
created immediately before the first mutation of an existing database; a pure read leaves the last
snapshot untouched. `chmod` runs only when a mode is wrong, not on every healthy path. The only
read-only-command deletion is discarding obsolete recipes pack-cache files for the current module
build.

## Decisions

- **Persistent, fingerprinted module snapshots.** The source tree metadata is fingerprinted every
  command. Source-side trust/ABI/dependency checks run when a snapshot is filled; the ready
  snapshot's own trust, ABI, and dependency checks still run every command. Only the copy is
  reused. A source edit with unchanged size and mtime remains the documented fast-path risk.
  Ephemeral snapshots used by tests or a one-shot command are deleted on unload and again at process
  exit, so a set that is never disposed does not seed `/tmp`.
- **Memoize read-only evidence, never admission decisions.** Steam VDF trees, process names,
  deployment proofs, pack art and feed state are display/planning inputs. Signature, revocation,
  ABI and deep-verify paths are not cached this way.
- **Batch reads at the surface.** `status` reads play stats once and projects every card from that
  snapshot; a broken ledger drops statistics, never a game card.
- **Skip work that has no consumer.** Doctor does not walk the content store without a capacity
  target; catalogue packs without a local install do not inspect loader files; untracked deployment
  files are not hashed on a shallow scan.
- **Lazy declared-root composition.** A game manifest names its command roots in
  `contributes.games[].roots`; any module (including an extension) declares participation in
  `contributes.commandRoots`. When the first positional argument is a declared root, the loader
  admits only the participating modules and their manifest dependency closure; other modules are
  never verified, loaded or registered for that invocation. Platform roots (`status`, `module`,
  `doctor`, `overview`, …), home, `--help`, completion and unknown roots keep the full
  composition. `contributes` is bound by the exact signature version 6 descriptor.
  Account providers declare only the roots that need them: Microsoft in `library`, `minecraft`,
  `sunrise` and `party`; Ely.by in `library`, `minecraft` and `party`; Hytale's `accounts.hytale`
  component in `hytale` and `library`; SS14's `accounts.ss14` component in `ss14` and `library`.
  DRG's `drg-codec` component loads with the `drg` package
  and participates in `drg`; `drg-mint` is a separate optional package contributing through the
  public contract. Neither adds a separate command root. The official sharing
  and netplay modules declare `share` and `party`; every official `IShareGame`
  adapter declares `share`, and the
  Minecraft, Terraria and SS14 netplay adapters plus the account providers needed by the Minecraft
  launch path declare `party` so `rl party join --launch` composes the launch path; a third-party
  adapter declares the same root in its manifest. A `library` command is an aggregator: game
  modules, recipes, account providers, steam, proton also declare `library` in
  `contributes.commandRoots`, so the live library output is identical while unrelated `discord`,
  `netplay`, `dev` and `sharing` modules are skipped.
- **No persisted recipes pack cache.** `PackCatalog` parses and validates the signed embedded pack
  resources against the signed index and the registered vocabulary on every startup; legacy cache
  files are deleted in place. A persisted raw-document cache still needs the same full
  re-validation, and measured slower than reading the embedded resources directly because it
  parsed a larger escaped JSON copy (about 20 ms slower on the recipe-only path). The remove-in-place
  behavior also keeps the catalog's trust source entirely inside the signed module.

## Rejected or deferred

- **Source-generated JSON for `ModuleManifest` / `GamePack`.** Source generation chose a
  parameterized creator that passed `0` for omitted init properties, changing defaults such as
  `SignatureVersion` and pack fields; a source-generated `GamePack` reader also measured slower on
  the cold CLI path than the reflection reader. The reflection readers stay until the DTOs are
  explicitly shaped for source generation.
- **ReadyToRun for official modules.** Isolated module A/B is confounded by mixed dependency bytes;
  a module set must be rebuilt and provenance-checked together. The committed release path remains
  IL modules and a ReadyToRun host.
- **General persistent command catalog.** The current CLI builds live routes from activated
  plugins. The installed [completion helper](../tools/Re.Cli.Completion/Program.cs) can read a
  snapshot. A general index for the [proposed passive path](sandbox-performance.md) depends on
  static contributions and generation-aware invalidation across binary, trust and source changes.

## Native boundary

Only two kernels are credible native candidates, and both stay behind C# policy. See
[native-candidates.md](native-candidates.md); no new sidecar is justified on the current profile,
where the largest per-command kernels are module load/JIT and parsing/validating the 2.4 MB
embedded pack catalog in-process.
