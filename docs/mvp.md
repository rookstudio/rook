# The pre-GUI product contract

This document defines the current honest product trajectory: a durable terminal launcher for named
Minecraft instances. It distinguishes the current registered surface from the prior full-gate
baseline and does not promise a desktop GUI or unregistered command declarations.

## The path

A fresh offline path is:

```text
rl account login offline --name Player
rl account use offline:player
rl instance create Main --game-version 1.20.1
rl instance install main --allow-sources all
rl instance launch main --allow-launch
```

An instance can instead be created with a loader by supplying `--loader` (`fabric`, `quilt`,
`forge` or `neoforge`) and an explicit `--loader-version`. Fabric and Quilt are knot loaders
installed and launched through the vanilla tier; Forge and NeoForge install and launch through the
ModLauncher tier driven by ForgeWrapper. Mod management is Fabric and Quilt: both knot loaders resolve, install, and load a generation, the ModLauncher loaders do not yet. Microsoft accounts use `account login microsoft`, `account refresh`, and the
same instance flow when `RELIB_MICROSOFT_CLIENT_ID`, network access, and Linux Secret Service are
available.

The instance id is derived from its name and is independent of the Minecraft version. Product state,
selection, accounts, and instance descriptors persist in the XDG-aware SQLite product store. Online
credentials persist only in Secret Service behind opaque references. Installation converges the
instance through the application reconciliation workflow. ReLib owns Minecraft profile resolution
and command assembly; the kernel owns the final supervised process boundary and its durable outcome.

## Current boundary

| Area | Current contract | Not claimed |
|---|---|---|
| Surface | `rl` product commands on a terminal, plus retained lower-level diagnostics | A desktop GUI or GUI parity |
| Platform | Self-contained Linux x86-64 release artifact | Windows, macOS, Linux ARM, or portable Secret Service substitutes |
| Accounts | Durable offline accounts; Microsoft device-code login, explicit refresh, selection, and logout when configured | Automatic background refresh, plaintext credential fallback, or Microsoft login without a client id and Secret Service |
| Instances | Durable named Vanilla, Fabric, Quilt, Forge and NeoForge instances; multiple instances may use one game version | LiteLoader, or a claim that every historical/snapshot metadata shape installs |
| Installation | Plan, install, and repair with explicit source consent and protected user data | A repository browser or unconstrained network access |
| Launch | Account-aware ReLib assembly handed to the supervised neutral process boundary | Unsandboxed claims presented as isolation; arbitrary plugin step isolation remains absent |
| Java | `java list`, `java select`, `java install`, and `java doctor` acquire and inspect an exact runtime for an instance | A proven clean-machine provisioning journey; discovery is still strict |
| Versions | Read-only `version list` and `version show`, plus a consented `version refresh` that reaches the source and invalidates the engine's index cache | A governed catalog the CLI owns as durable product state |
| Content | Minecraft client, libraries, assets, natives, and Fabric planning; `mod` management and `mod search` from Modrinth and, when a key is configured, CurseForge; mrpack inspection, import (including consented overrides staged from the archive), and deterministic export including staged overrides | Re-planning staged overrides so a repair restores one, CurseForge or Prism packs, and mods for the ModLauncher loaders (Forge and NeoForge) |
| Health | Read-only `doctor` over journal, capacity (including the cross-volume store boundary), product-state, metadata-cache, vault-availability, and three ecosystem probes (instance storage, Java runtime with managed-install state, mod and pack content generation), plus `instance repair` through the ordinary desired plan | Repairing a person's own data; re-attaching a live view to an in-flight operation after a restart |
| Snapshots | `snapshot create`, `snapshot list`, and a `--yes`-gated `snapshot restore` capture and restore an instance's user-owned saves, config, screenshots and resource packs into deduplicated content-addressed blobs; a restore takes an automatic pre-restore snapshot and stays confined to the sealed subtrees | Deleting files added since a snapshot, and a generic `snapshotable` aspect for other ecosystems |
| Store | `store collect` reclaims content-store blobs no installed instance's plan, durable pack/mod/managed-Java desired state, or snapshot still names; a dry run until `--yes`, and fail-closed when the reachable set cannot be derived | Incremental reachability tracking rather than a full recompute per run, and a cross-algorithm equivalence index |

The tests use pinned fixtures such as Minecraft 1.20.1 for deterministic proof. The CLI accepts a
version requested for an instance, but this document does not generalize fixture coverage into a
promise that every Mojang or third-party metadata variant works. Published artifacts without a
digest and legacy asset layouts remain explicit gaps.

## Durability and secrets

The default product database is `~/.local/share/relauncher/product.db`, or
`$XDG_DATA_HOME/relauncher/product.db` when that variable is set. Configuration and cache follow
`XDG_CONFIG_HOME` and `XDG_CACHE_HOME`. The SQLite store uses WAL with full synchronous writes. It is
separate from the kernel effect journal.

Microsoft access and refresh tokens are handled through Linux Secret Service. An unavailable or
locked service is a named failure, not permission to place credentials in SQLite or logs. Launch
resolves an online credential only through a launch-scoped secret projection at the supervised
boundary.

## Evidence and release status

`./gate.sh` is the single authority on green. The prior green baseline — the last completed full gate
before the current in-flight source changes — ran the launcher-core gate (17 passed), then the
launcher gate (533 passed), with 0 skipped, enforced English-only tracked content, published the
self-contained executable, and passed the cold-start SQLite plus cross-process named-instance smoke.
It does not certify the current concurrently changing tree; no post-wiring full gate is claimed here.
The aggregate is useful; a per-assembly breakdown is intentionally omitted because concurrent slices
change it more often than the contract.

Remote CI is not reproducible yet. `.github/workflows/ci.yml` already pins Respect.CommandLine at
`0a45aeacd62b82af1cec381510bc1ce85d1f3e7e`, but launcher-core still uses the literal
`REPLACE_WITH_CORE_COMMIT` and ReLib still uses `REPLACE_WITH_RELIB_COMMIT`. Shipping CI requires
replacing both placeholders with the exact tested, published commit SHAs. This is a revision
availability blocker, not evidence that the last local full gate failed.

## Next honest gaps

The next product gaps are a governed version catalog the CLI owns as durable product state — today
`version refresh` reaches the source under consent and invalidates the engine's index cache, but a
list still reads the source live — and re-planning staged pack
overrides so a repair can restore one deleted from a live instance. Long operations now stream a live progress view — the
reconciler reports each settled step through the operation orchestrator and the CLI draws stage,
percent, bytes, speed and ETA — but a view cannot yet re-attach to an operation already in flight
after a
restart.
Third-party plugin loading and the sandboxed out-of-process step executor are separate platform
gaps. A GUI is not part of this contract and must not be inferred from the phrase “pre-GUI.” The
detailed inventory lives in [`known-gaps.md`](known-gaps.md).
