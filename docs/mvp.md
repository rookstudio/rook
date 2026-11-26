# The terminal product contract

This document defines the terminal product contract: a durable launcher for named game instances.
It records registered CLI behavior and its test boundaries. The desktop surface is a separate
consumer of the same declarations, documented in [`gui-contract.md`](gui-contract.md).

## The path

Start with the platform status; it prints the next command for every installed game:

```text
rl status
```

For Minecraft the shortest path is one guided command. It creates a local offline identity when
none is selected, creates Main when no instance exists, asks for the Minecraft version and mod
loader on a terminal, shows the declared hosts and size before downloading, and asks before
starting the game. Non-interactive runs take the catalog's recommended release and vanilla unless
flags say otherwise:

```text
rl minecraft play
```

A non-interactive run must state its consent; `--yes` approves both the declared download sources
and the game start:

```text
rl minecraft play --yes
```

The explicit path remains available and is what a script should use when it wants each decision
separate. The account needs no credential service, but installation still needs access to the
declared download sources:

```text
rl account login offline --name Player
rl account use Player --for minecraft
rl minecraft instance create Main --game-version 1.21.1
rl minecraft instance install main --allow-sources all
rl minecraft instance launch main --allow-launch
```

`rl minecraft status` is the same first-run dashboard without leaving the game: account, selected
instance, installed state, and the exact next command. `rl status` aggregates it with every other
installed game through the readiness contract, so a new game module is discoverable without a core
edit.

Account commands accept a stored id or an unambiguous display name. An offline id is derived from
the lowercased display name, but an existing account is reused by name; use `rl account list` when
an exact id is needed. `--for` binds the selected account to one game consumer; the launcher-wide
default remains the fallback.

An instance can instead be created with `--loader fabric|quilt|forge|neoforge|liteloader` and an
explicit `--loader-version`. ReLib's metadata selects the launch tier: Fabric and Quilt use the
vanilla knot tier, LiteLoader and older Forge use LaunchWrapper, and modern Forge and NeoForge use
ModLauncher through ForgeWrapper. Mod generations reach all accepted loaders: knot loaders use an
addMods property, while directory-scanning loaders receive a projection under the instance's `mods/`.

Microsoft and Ely.by accounts use `rl account login microsoft|elyby`, `rl account refresh`, and the
same instance flow. They are optional provider modules; Microsoft advertises
`minecraft:java-session`, Ely.by advertises `minecraft:elyby-session`, and Minecraft accepts both
while Sunrise accepts only the Mojang flavor. Production includes public
device-code client ids; deployments can override them with `RELIB_MICROSOFT_CLIENT_ID` and
`RELIB_ELYBY_CLIENT_ID`. Online login and refresh need network access and Linux Secret Service. The
CurseForge API key is different: it is a secret and remains available only through
`RELIB_CURSEFORGE_API_KEY`.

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
| Accounts | Provider-neutral account store and session broker; always-available offline identity; optional Microsoft and Ely.by provider modules; per-consumer bindings, logout, explicit refresh, and credential refresh when an approved online launch needs it | Silent refresh merely on startup, plaintext credential fallback, online login without network and Secret Service, or a provider-specific account type leaking into a game |
| Instances | Durable named Vanilla, Fabric, Quilt, Forge, NeoForge and LiteLoader instances; configurable launch settings; multiple instances may use one game version | A claim that every historical or snapshot metadata shape and publisher endpoint works |
| Sunrise (`rl sunrise`) | A separate `eco:horizon/instance` ecosystem and `Re.Module.Sunrise` module: `rl sunrise setup` (or `install` + `prepare`) downloads the public game archive and Mojang files, local instances are managed by `rl`, and `play` starts `sunrise-client` directly; `--offline` uses a local profile | A Sunrise plan or snapshot; ported modpack instances; modpack browsing |
| Installation | Plan, install, and repair with explicit source consent and protected user data | A repository browser or unconstrained network access |
| Launch | Account-aware ReLib assembly handed to the supervised neutral process boundary; declared pre-launch and post-exit hooks | Sandboxed plugin execution or confinement of a person's shell hook to instance storage |
| Java | `java list`, `java select`, `java install`, and `java doctor`; a hermetic clean-machine managed-runtime journey | A hermetic gate proving live-vendor provisioning or a real Minecraft JVM start |
| Versions | `version refresh` stores a governed catalog under source consent; subsequent list/show calls use it offline until the next refresh | A network-free initial catalog before any refresh has stored one |
| Content | Mod management for accepted loaders; Modrinth and configured CurseForge providers; mrpack, Prism and CurseForge import/export; publisher-owned overrides restored by repair from the content store | Digest-free artifact admission, arbitrary cross-provider CurseForge export, or repair overwriting user-owned overrides |
| Health | Read-only `doctor` over kernel, product storage, cache, vault, capacity, instance storage, Java and content generations; `instance repair` through the ordinary desired plan | Automatic repair of a person's own data |
| Operations | Supported `--background` submissions outlive the CLI; `daemon start/stop/status`, `ops list` and `attach` expose progress and recovered interruptions | Resuming reconciliation from its middle after a daemon crash, or a background flag on every command |
| Snapshots | Create, list, consented restore and delete; a generic `snapshot describe` over the snapshotable verb; restore takes an automatic pre-restore snapshot and stays within user-data seals | Deleting files added since a snapshot, or a generic capture/restore path for a foreign ecosystem (the verb describes coverage only) |
| Inspection | `present` describes settings through the presentable verb, `contain` shows writable roots and sealed subtrees through the storage-boundary port, and `kinds` lists the declarations behind opaque `--kind` values | A generic enumeration verb, or a settings writer for every ecosystem |
| Store | Fail-closed, dry-run-first collection over plans, active/pending desired state and snapshots; best-effort sharing of equivalent bytes across digest algorithms | Incremental reachability tracking or guaranteed physical deduplication on every filesystem |

Sunrise (formerly Horizon) is the second real ecosystem, not a rename of Minecraft, and ships as
the independent `Re.Module.Sunrise` module. It is Rust-native, has no JVM and
owns `.smod` content. `rl` also owns its installation: it downloads the published game archive,
prepares resources from Mojang's public files, manages local instances, projects the selected
account's `minecraft:java-session` (or an offline profile), and starts the installed
`sunrise-client` directly. The
Sunrise launcher is neither installed nor invoked. See [`horizon.md`](horizon.md).

The tests use pinned fixtures such as Minecraft 1.20.1 for deterministic proof. The CLI accepts a
version requested for an instance, but this does not generalize fixture coverage into a promise that
every Mojang or third-party metadata variant works. Unavailable publisher artifacts and artifacts
without a verifiable digest remain explicit failures.

## Durability and secrets

The default product database is `~/.local/share/relauncher/product.db`, or
`$XDG_DATA_HOME/relauncher/product.db` when that variable is set. Configuration and cache follow
`XDG_CONFIG_HOME` and `XDG_CACHE_HOME`. The SQLite store uses WAL with full synchronous writes. It is
separate from the kernel effect journal.

Microsoft and Ely.by credentials are handled through Linux Secret Service. An unavailable or locked
service is a named failure, not permission to place credentials in SQLite or logs. An approved online
launch refreshes an expired or nearly expired credential before resolving its launch-scoped secret
projection; an unrefreshable credential is never handed to the game.

A background operation is recorded in the daemon's durable in-flight ledger before it starts. After
a daemon restart, kernel recovery settles interrupted effects and the operation is surfaced as
`recoveryrequired` through `ops list` and `attach`. This is typed recovery, not checkpoint resumption
of the remaining work. Detaching from an operation while the daemon is alive does not cancel it.

## Evidence and release status

`./gate.sh` is the single authority on green. It runs the SDK gate, builds and tests every hermetic
application suite, enforces the zero-skip baseline in both directions, and checks English-only tracked
content. It then publishes the self-contained executable and smoke-tests cold native SQLite and
raster loading, named-instance persistence across processes, and PNG icon generation without a
system .NET runtime. Test totals come from the current runner output rather than a stale number in
this document.

The product proofs include:

- [`VerticalPathTests`](../tests/Re.Acceptance.Tests/VerticalPathTests.cs): reconciliation, supervised launch, offline identity and the online credential projection.
- [`ManagedJavaJourneyTests`](../tests/Re.Acceptance.Tests/ManagedJavaJourneyTests.cs): managed runtime admission, projection and launch with a canned resolver.
- [`VersionProductTests`](../tests/Re.Acceptance.Tests/Product/VersionProductTests.cs): consented refresh and offline governed listings.
- [`PackProductTests`](../tests/Re.Acceptance.Tests/Product/PackProductTests.cs): pack formats, override consent and repair from stored bytes.
- [`AccountModuleTests`](../tests/Re.Acceptance.Tests/Product/AccountModuleTests.cs): global offline identity, missing optional providers and capability mismatch.
- [`DaemonSocketTests`](../tests/Re.Application.Tests/DaemonSocketTests.cs) and [`DaemonRecoveryTests`](../tests/Re.Application.Tests/DaemonRecoveryTests.cs): attachment and typed recovery of interrupted operations.

Hermetic launch journeys use stub processes. `./live.sh` is the separate, opt-in proof against live
publisher endpoints and real JVMs; its requirements and results are not implied by a green gate.

Remote CI is not reproducible yet. `.github/workflows/ci.yml` pins Respect.CommandLine at
`0a45aeacd62b82af1cec381510bc1ce85d1f3e7e`, but launcher-core still uses
`REPLACE_WITH_CORE_COMMIT` and ReLib uses `REPLACE_WITH_RELIB_COMMIT`. Shipping CI requires the exact
tested, published revision pins, not moving branches.

## Remaining boundaries

The remaining platform gaps include dynamic third-party plugin loading, a sandboxed out-of-process
step executor, checkpoint resumption after a crash, and a generic enumeration verb. Presentation and
containment now have generic commands (`present`, `contain`) and `kinds` exposes the declarations
behind them; snapshot coverage is described through the snapshotable verb for any conforming kind;
capture and restore remain product commands over the Minecraft ecosystem. The live
Minecraft/vendor journey remains outside the hermetic gate. The desktop GUI consumes the same
product commands through the declaration catalog and is documented separately. The detailed inventory lives in
[`known-gaps.md`](known-gaps.md).
