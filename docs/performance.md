# CLI performance

Status: current · Owner: rook · Read next: [Native candidates](native-candidates.md), [proposed module budgets](sandbox-performance.md)

The launcher is one short-lived process per command. A command pays runtime start, product store,
module admission/registration, plugin composition, catalog construction, then its own reads. Measure
the whole path before optimizing a phase.

## Measurement

`RL_TRACE_TIMING=1 rl <command>` writes cumulative process-relative phase marks to stderr. Use the
installed self-contained release-profile `rl` (ReadyToRun, single-file); a framework-dependent debug
publish measures the runtime, not the product.

Seven runs on this host with 18 modules, warm snapshots and a 94 KB product DB (budget, not CI threshold):

| Command | Median | Dominant work |
|---|---:|---|
| `rl` (home) | ~0.39 s | full composition + catalog, no game probe |
| `rl module list` | ~0.40 s | full composition + entry inspection |
| `rl status` | ~0.58 s | composition + every game status + one batched stats read |
| `rl doctor` | ~0.58 s | composition + every doctor probe |
| `rl drg status` | ~0.36 s | DRG + Mint composition, profile/audit/integration reads |
| `rl recipe status repo` | ~0.37 s | recipes + loaders + thunderstore composition, one pack inspection |
| `rl proton list` | ~0.25 s | proton + library.local composition |
| `rl steam list` | ~0.22 s | steam-only composition |
| `rl library list` | ~0.64 s | aggregator: all providers + library, recipes, accounts, proton, steam |
| `rl completion bash` | ~0.37 s | full CLI composition to render completion |

Representative `rl status` trace:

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

| Operation | Where | Quantity | Notes |
|---|---|---:|---|
| Manifest scan/fingerprint | `LauncherModuleLoader.Load`, `ModuleFingerprint` | 18 manifests, ~170 source files | Every command; Linux `statx` metadata signature + `.fingerprints.json` resolves the cached exact content fingerprint without source reads; ready snapshot skips source copy and source-side checks |
| Assembly load + `Register` | `LauncherModuleLoader` | 18 assemblies, ~100–190 ms | Recipes, DRG, Thunderstore, Proton dominate (cold JIT + I/O) |
| Plugin resolution/activation | `Re.Host.PluginHost` | ~45 plugins | Commands are declarations on active plugins |
| CLI catalog | `Re.Cli.ReCliApplication` | ~250 static commands | Route/descriptor validation + group synthesis (~17 ms) |
| Recipes pack catalog | `Re.Module.Recipes.PackCatalog` | 2.4 MB / 334 packs / 27,600 paths | Parsed and validated from signed embedded resources every startup (~80 ms cold JIT); raw document buffers are bounded to the parallel parse workers, lookups use binary search over sorted packs, and `PackRegistration` objects are materialized lazily |
| Loader integrity | `LoaderInstaller.Inspect` | 22–26 files per installed pack | Full SHA-256 by design |
| Steam launch config | `SteamLaunchConfigurationProbe` | 54.6 KB `config.vdf`, userdata docs | Memoized per process by path/length/mtime |
| Play stats | `PlayStatsService` | one SQLite read per page | `status` batches via `ListGamesAsync` |
| Content deployment scan | `ContentDeploymentScanner` | capped 200k files / 512 MB | Shallow scans reuse proofs and skip untracked hashes |
| DRG pak audit | `DrgAudit`, `DrgIntegrator` | 21 paks, one 317 MB | Status uses cached inputs; deep verify reads bytes |
| Doctor store usage | `KernelWorkspaceInspection.ReadRootUsageAsync` | all blobs with a target | Skipped without a capacity target |

## Read-only commands and disk writes

Read-only commands still open SQLite read-write (repair/quarantine paths), but do not create the
process-session dir, adopt the ledger, flush a module snapshot or take the daily DB snapshot. The
daily restore point is created before the first mutation; pure reads leave it untouched. `chmod`
runs only when a mode is wrong. Only rebuildable caches are deleted: obsolete recipes pack-cache
files for the current module build, expired registry documents and aged package archives after a
successful verified registry load, expired content-update check entries on the next mutating read,
and module-snapshot GC (unreferenced objects, metadata/fingerprint sidecars and orphan module cache
directories).

## Decisions

- **Content-addressed module snapshots with cached content fingerprints.** Persistent snapshots remain keyed by the exact source content fingerprint, but a hidden `.fingerprints.json` sidecar in each module cache root maps a metadata signature to that cached fingerprint. On Linux the signature covers size, mtime, ctime, mode, inode and device via `statx`, so warm commands avoid reading source file bytes; stale/corrupt sidecars and other platforms fall back to exact hashing. Snapshot trust/ABI/dependency verification still runs every command, while source-side checks run only when filling a snapshot. Snapshot files live in a content-addressed object store; a fill links objects into the generation (reflink, hardlink, or copy fallback), deduping unchanged bytes across modules and generations. GC removes unreferenced objects and metadata sidecars, keeps the current and previous generation, and prunes sidecars for removed generations and orphan module cache directories; the cache is rebuildable. ctime/inode changes catch content rewrites that preserve size and mtime; an edit preserving size, mtime, ctime, inode and device remains the fast-path caveat. Ephemeral snapshots are deleted on unload and exit.
- **Memoize read-only evidence, never admission decisions.** Steam VDF trees, process names, deployment proofs, pack art and feed state are display/planning inputs; signature, revocation, ABI and deep-verify paths are not cached.
- **Batch reads at the surface.** `status` reads play stats once and projects cards; a broken ledger drops stats, never a card.
- **Skip work with no consumer.** Doctor skips store walk without a capacity target; catalog packs without a local install skip loader inspection; untracked deployment files are not hashed on shallow scans.
- **Lazy declared-root composition.** Roots come from `contributes.games[].roots` and `contributes.commandRoots`; the first positional root admits only participating modules + dependency closure. Platform roots (`status`, `module`, `doctor`, `overview`, …), home, `--help`, completion and unknown roots compose the full set. `contributes` is bound by signature v6. Account providers declare only needed roots (Microsoft: `library`, `minecraft`, `sunrise`, `party`; Ely.by: `library`, `minecraft`, `party`; Hytale/SS14 components: their game + `library`; DRG `drg-codec` participates in `drg`; `drg-mint` adds no root). Sharing/netplay declare `share`/`party`; adapters and Minecraft launch-path account providers declare `party`. A `library` command aggregates game modules, recipes, account providers, steam and proton while skipping unrelated modules.
- **No persisted recipes pack cache.** `PackCatalog` parses/validates signed embedded resources against the signed index and vocabulary every startup; legacy cache files are deleted. A persisted raw cache still needs full revalidation and measured ~20 ms slower due to escaped JSON copy. Embedded pack bytes are read per parallel parse worker instead of all at once, and registration views are lazy; the catalog still materializes every `GamePack` body at startup.

## Rejected or deferred

- **Source-generated JSON for `ModuleManifest`/`GamePack`:** parameterized creators zeroed omitted init defaults (`SignatureVersion`, pack fields); generated `GamePack` reader measured slower on cold CLI. Reflection stays.
- **ReadyToRun for official modules:** mixed dependency bytes confound A/B; modules must be rebuilt/provenance-checked together. Release remains IL modules + ReadyToRun host.
- **General persistent command catalog:** routes come from activated plugins; the installed [completion helper](../tools/Re.Cli.Completion/Program.cs) reads a snapshot. A general index depends on static contributions and generation-aware invalidation.

## Native boundary

Only two kernels are credible native candidates and both stay behind C# policy; see
[native-candidates.md](native-candidates.md). No new sidecar is justified: the largest kernels are
module load/JIT and parsing the 2.4 MB pack catalog in-process.
