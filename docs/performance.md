# CLI performance

Status: current · Owner: rook · Read next: install.md, runbook.md, [native-candidates.md](native-candidates.md)

The launcher is one short-lived process per command. A command pays runtime start, the product
store, module admission and registration, plugin composition, catalog construction, then the
command's own reads. Measure the whole path before optimizing one phase.

## Measurement

`RL_TRACE_TIMING=1 rl <command>` writes cumulative process-relative phase marks to stderr. Use the
installed self-contained `rl` (the release profile is ReadyToRun and single-file); a
framework-dependent debug publish measures the runtime, not the product.

The table below is seven runs on this host with 18 modules, warm snapshots and a 12 KB product
database. It is a budget, not a CI threshold.

| Command | Median | Dominant work |
|---|---:|---|
| `rl` (home) | ~0.35 s | full module composition + catalog, no game probe |
| `rl module list` | ~0.38 s | full module composition + entry inspection |
| `rl status` | ~0.60 s | composition plus every game's status and one batched stats read |
| `rl doctor` | ~0.64 s | composition plus every doctor probe |
| `rl drg status` | ~0.37 s | DRG + Mint composition plus profile/audit/integration reads |
| `rl recipe status repo` | ~0.35 s | recipes + loaders + thunderstore composition plus one pack's inspection |
| `rl proton list` | ~0.22 s | proton + library.local composition |
| `rl steam list` | ~0.21 s | steam-only composition |
| `rl library list` | ~0.66 s | aggregator: all game/status providers plus library, recipes, accounts, proton and steam |
| shell completion | ~6 ms | AOT frontend reads the cached completion snapshot |

A representative `rl status` trace:

```
store/jobs 21 ms
settings   29 ms
manifests  62 ms   (18 manifests)
modules   240 ms   (admission, assembly load, Register)
host      289 ms   (plugin Configure/activation/topology)
catalog   308 ms   (routes, commands, groups)
status    ~550 ms  (game cards and stats)
```

## Heavy operations

| Operation | Where | Quantity on this host | Notes |
|---|---|---:|---|
| Module manifest scan and fingerprint | `LauncherModuleLoader.Load`, `ModuleFingerprint` | 18 manifests, ~170 source files | Every command; a persistent snapshot avoids the tree copy but cannot skip the fingerprint |
| Module assembly load + `Register` | `LauncherModuleLoader` admission loop | 18 assemblies, ~100–180 ms | Recipes, DRG, Thunderstore and Proton dominate; it is cold JIT plus registration I/O |
| Plugin resolution and activation | `Re.Host.PluginHost` | ~45 plugins | Commands are declarations on active plugins; the catalog cannot be built earlier |
| CLI catalog | `Re.Cli.ReCliApplication` | ~250 static commands | Route/descriptor validation and group synthesis |
| Recipes embedded pack cache | `Re.Module.Recipes.PackCatalog` | 2.0 MB JSON / 333 packs | Registration reads a 117 KB view; full packs load only when a command needs pack bodies |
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
snapshot untouched. `chmod` runs only when a mode is wrong, not on every healthy path.

## Decisions

- **Persistent, fingerprinted module snapshots.** The source tree is still fingerprinted every
  command, and the snapshot's trust/ABI/dependency checks still run every command. Only the copy is
  reused. A source edit with unchanged size and mtime remains the documented fast-path risk.
  Ephemeral snapshots used by tests or a one-shot command are deleted on unload and again at process
  exit, so a set that is never disposed does not seed `/tmp`.
- **Memoize read-only evidence, never admission decisions.** Steam VDF trees, process names,
  deployment proofs and recipes caches are display/planning inputs. Signature, revocation, ABI and
  deep-verify paths are not cached this way.
- **Batch reads at the surface.** `status` reads play stats once and projects every card from that
  snapshot; a broken ledger drops statistics, never a game card.
- **Skip work that has no consumer.** Doctor does not walk the content store without a capacity
  target; catalogue packs without a local install do not inspect loader files; untracked deployment
  files are not hashed on a shallow scan.
- **Lazy declared-root composition.** A game manifest names its command roots in
  `contributes.games[].roots`; an extension module declares participation with the reserved,
  signed `command:<root>` capability. When the first positional argument is a declared root, the
  loader admits only the participating modules and their manifest dependency closure; other
  modules are never verified, loaded or registered for that invocation. Platform roots (`status`,
  `module`, `doctor`, `overview`, …), home, `--help`, completion and unknown roots keep the full
  composition. A module capability is honored only when the module is unsigned or its signature
  is version 3+ (the version that binds capabilities); unbound version-1/2 capabilities are
  ignored for routing. Account providers participate in the account-using game roots
  (`minecraft`, `hytale`, `ss14`, `sunrise`) and `drg-mint` participates in `drg`. A `library`
  command is an aggregator: game modules, recipes, account providers, steam, proton and drg-mint
  also declare `command:library`, so the live library output is identical while unrelated
  `discord`, `netplay`, `dev` and `sharing` modules are skipped.
- **Compact recipes registration cache.** `PackCatalog` caches `PackRegistration` records next to
  the full pack document and reads them at startup. `Packs` stays lazy; `RecipeRuntime.RequirePack`
  materializes one body on demand. A full-cache-only installation parses it once, writes the
  compact view and uses the compact view afterwards. A corrupt full cache rebuilds and republishes
  both cache files; an untrusted catalog never writes a cache.

## Rejected or deferred

- **Source-generated JSON for `ModuleManifest` / the recipes pack cache.** Source generation chose a
  parameterized creator that passed `0` for omitted init properties, changing defaults such as
  `SignatureVersion` and pack fields. The reflection readers stay until the DTOs are explicitly
  shaped for source generation.
- **ReadyToRun for official modules.** Isolated module A/B is confounded by mixed dependency bytes;
  a module set must be rebuilt and provenance-checked together. The committed release path remains
  IL modules and a ReadyToRun host.
- **A module-independent fast path for `rl` / `module list`.** Implemented only for declared game
  roots. `--help`, completion, home, diagnostics and extension commands still need the full
  surface; a general cache of the command catalog would have to invalidate on binary identity,
  trust mode and dynamic sources.
- **Persisting the command catalog.** Invalidation would have to cover binary identity, trust mode
  and dynamic sources; a stale route is worse than a rebuild.

## Native boundary

Only two kernels are credible native candidates, and both stay behind C# policy. See
[native-candidates.md](native-candidates.md); no new sidecar is justified on the current profile.
