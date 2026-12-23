# Delivery: launcher, modules and dependencies

Status: current · Owner: rook · Read next: [releasing.md](releasing.md), [key-custody.md](key-custody.md)

End-to-end delivery contract: launcher tree, user modules, signed registry, typed daemon and
separate desktop bundle update path. Commands: `rl update check|apply|rollback`,
`rl update desktop check|apply|rollback`, `rl module registry install|update`. No desktop client is
packaged yet; desktop commands target `rook/app` when present.

## Install roots

| Artifact | Root | Updated by |
|---|---|---|
| CLI (`rl` + bundled modules) | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli` | `scripts/install.sh`, `rl update apply` |
| Desktop bundle (future) | `.../rook/app` | `rl update desktop apply` |
| User modules | `.../rook/user-modules` | `rl module *` |
| Product state/instances/accounts, `product.db` | `.../rook` | product commands / launcher |
| Download/registry cache | `${XDG_CACHE_HOME:-$HOME/.cache}/rook` | fetchers |

CLI and desktop never write each other's roots; user modules survive both updates.

## Trust chain

Four distinct ECDSA P-256 role anchors are embedded (`OfficialTrust`): update signs `update.json`,
`SHA256SUMS` and detached add-on inventories; registry signs `index.json`, child `registry.json`,
`relays.json`/`relay-revocations.json`; module signs `module.json` v6 canonical descriptors;
revocation signs `revocations.json`. Overrides: `RL_UPDATE_TRUST_KEY`, `RL_REGISTRY_TRUST_KEY`,
`RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS`, `RL_REVOCATION_TRUST_KEY`.
`RL_UPDATE_PREVIOUS_TRUST_KEY` permits one previous update anchor during rotation (none ships by
default; removing it ends the window). `rl trust rotate CURRENT NEXT --role update|revocation --out
DIR --yes` validates two public P-256 anchors, writes normalized copies and `rotation.env`
(current=new, previous=old); it never touches private keys or embedded anchors. Module role stages
ordered `RL_MODULE_TRUST_KEYS`; registry anchor is single-key release-only. Signatures are admission
control, not sandbox ([`security.md`](security.md)).

**Transition signatures.** Normal releases sign `.sig` with the current key. A rotation release also
writes `.sig.next` signed by the replacement while primary stays old-signed; old clients verify
primary, new-anchor clients fall back to `.sig.next` over identical bytes. Normal releases remove
stale `.sig.next`. Rotation mode is set when `UPDATE_PREVIOUS_SIGNING_KEY` is present and requires
repository variable `UPDATE_PREVIOUS_ANCHOR_SHA256` matching the old public fingerprint;
`UPDATE_SIGNING_KEY` must match the compiled anchor; `scripts/check-trust-anchors.sh` refuses
disagreement among `OfficialTrust` and `scripts/install.sh`. Procedure: run `rl trust rotate`; commit
the new anchor in both files and bump launcher version; set new/old signing keys + old fingerprint;
tag; after rollout remove previous key/variable and `RL_UPDATE_PREVIOUS_TRUST_KEY` from deployments.

**Official add-on feed.** Default
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/official-addons/stable/linux-x64/inventory.v1.json`;
other RIDs/channels set `RL_OFFICIAL_ADDONS_URL` (e.g. `.../stable/win-x64/inventory.v1.json`),
verified against compiled update anchors. The `linux-x64` snapshot comes from a protected host
release inventory and binds `rid`, host contract and channel; missing/expired/tampered evidence
refuses add-on admission while bundled modules continue; another RID cannot use it.

## Launcher update

1. `rl update check` reads `updates.manifest`/`RL_UPDATE_MANIFEST` or the official
   `.../releases/latest/download/update.json`, verifies `update.json.sig`, compares version/channel.
2. `rl update apply` downloads to a disposable dir. Transient network/IO failures and
   408/429/500/502/503/504 retry up to four attempts with backoff honoring `Retry-After`; verified
   `.part` + metadata persist across attempts/invocations; other 4xx and checksum mismatches do not retry.
3. Verifies archive digest from the signed manifest, detached `SHA256SUMS.sig`, then archive
   against signed sums.
4. Extracts to staging beside the CLI root (same filesystem); unsafe paths/non-regular entries refused.
5. Requires `rl` and `modules/`, sets executable bit, runs `staging/rl --version` with 20 s deadline;
   reported version must match the signed manifest or the tree is not replaced.
6. `update`/`rollback` re-execute from `<data>/.updater` so the running single-file host is not paged
   from a moved tree. The copy takes the CLI root lock, recovers interrupted transactions and
   journals current/staging/`cli.previous`; the swap moves current→`cli.previous`, staging→`cli`.
   Crash rolls back on next update/rollback; one rollback point.
7. Repairs `~/.local/bin/rl` before swap while `cli/rl` exists; target path is unchanged and a failed
   link write does not fail the update.
8. Idle daemon is stopped/restarted after swap; busy daemon or one hosting the update reports
   "restart deferred"; commands from another protocol generation are refused with restart message.
9. `rl update rollback` reverses the journal (`cli.previous`→`cli`, replaced kept as
   `cli.failed-<id>`, link recreated).
10. `rl update apply --repair` reinstalls the same version; digest/signature/staged smoke/version binding still apply.

Desktop bundle uses the same signed manifest: `update desktop check` compares `app/VERSION` with
the manifest; `apply` verifies archive against signed sums/manifest digest, checks layout/version
and swaps via the same journal; `rollback` restores `app.previous`; `--stage` places the validated
tree at `app.pending` for next desktop start; immediate swap needs desktop stopped unless
`--allow-running`. CLI/desktop never replace each other. Missing manifest (404 before first release)
is a successful "not configured" read; present invalid/missing signature is a hard refusal; publisher
errors naming another archive/version/channel/build fail closed.

**Channel rule.** `stable` accepts `stable`; `beta` accepts `stable` and `beta`. Official
`update.json` is the latest release, so stable never applies a newer beta.

**Daemon rule.** `apply` never kills active work. It restarts an idle daemon only when it reports no
active operations, no running game session and is not draining; incompatible daemon reports
restart-required; otherwise restart is deferred naming active operations/sessions. `rl daemon status`
compares launcher/wire versions and prints `Skew`; direct commands refuse another protocol generation.

## Module install and update

The registry is a signed discovery document: each offer names its URL and whole-archive SHA-256, so
games live in independent repos/static hosts. Schema-3 offers may carry closed `triggers` tokens
(e.g. `app-installed:steam`) used by the host detector only as discovery suggestions, never
authority. `rl module registry install ID` loads/verifies index/child registry (signature, schema,
expiry + offline grace), resolves ID + required dependencies (optional only with `--with`) via
deterministic bounded backtracking (10,000 steps) over installed/provided versions and signed
offers, filters offers whose `minHostApi` exceeds this host per candidate with a warning, validates
reverse dependents for updates, rejects cycles/unsatisfiable ranges, downloads over https and
verifies archive digest, stages under `<modules>/.staging/<id>`, validates through the production
loader and revocation feed, writes `.receipts/<id>.json`, then journals/locks the module root,
moves packages/receipts and retains replaced trees under `.backups/<id>`; any commit failure/crash
restores every moved path in reverse. Install/update is **atomic per resolved set**; download and
validation failures happen before installed directories move.

`rl module update` is the same transaction for a local package. `rollback ID` stages/validates and
restores the newest backup+receipt; revoked versions refused even when on disk. `remove ID` refuses
while a loaded module declares an `after` edge or a receipt records a dependency, and needs `--yes`.
A receipt records id/version/digest, source, archive URL/digest and every resolved dependency edge;
`rl module audit` checks them and fails on missing/mismatched/unsatisfied deps; receipts live outside
the signed module dir so v6 covers only publisher files. Successful mutations refresh
`modules.lock.json` from receipts (`rl module lock` explicit). The lock is local/unsigned,
dependency-first; `rl module restore` downloads exact named archives, verifies digests, validates
and replaces copies in one journaled transaction; local archives keep absolute path+digest and
restore while present; local directory installs cannot restore.

**Dependency rules.** One version per module id (diamond only if one version satisfies all ranges);
deterministic bounded backtracking; installed in-range version preferred/not redownloaded;
out-of-range dependency upgrades only when graph resolves and reverse dependents stay valid; offers
requiring newer `minHostApi` stay structurally valid but hidden per candidate (range met only by
them fails with newer-host-API diagnostic); downgrade needs `--replace` (updates never silently
downgrade roots/deps); bundled modules (`library`, `library.local`, `sharing`, Linux-only `proton`)
cannot be replaced by registry packages (dependency needing newer bundled module refuses and asks
for launcher update); `modules.lock.json` pins installed state, not future resolution; `registry
update` resolves fresh signed ranges and rewrites lock; `restore` refuses local dirs; `registry
update --all` resolves every installed root against one selection and commits one transaction; a
conflict/failure leaves the profile untouched.

**Local packages.** `rl module install DIR|ARCHIVE` stages and inspects data-only (manifest, trust,
revocation, ABI, entry metadata, dependencies, file tree), moves into place and records trust
history. Package code never runs during install/update/rollback/verify/registry mutation; next
startup places by host policy; `rl module verify` uses the same inspection without loading.
Successful mutation asks a running daemon to reload its generation in place; acknowledgement is
observed before command end; reload failure is reported without failing the on-disk install.

**Typed install.** `IModulesApi.PlanModuleInstallAsync`/`InstallModuleAsync` accept id + optional
version/range, resolve from a signed registry and require explicit `Network`/`Write`/`Execute`
grants before a journaled install and generation reload. Official add-ons must match the verified
official-addon inventory and are promoted into the content-addressed store; missing/stale inventory
refreshes via host single-flight service during network preflight. Third-party offers use the same
path and report `Activated` from generation observation; policy selects placement. Per-module
unsandboxed grants (`rl module unsandboxed plan|grant|revoke`, typed API/desktop) only move a
granted package guest→in-process outside `in-process`/`force-guest`; `force-guest` ignores grants
and fails closed. After durable commit, reload runs under the operation lease while the previous
generation serves; failure leaves previous generation/state identity/catalog pointer current and
returns typed installed-but-not-activated.

`IModulesApi.QueryApplicationInstallTriggersAsync` returns a bounded ordinal-sorted snapshot of
detected closed trigger tokens with observation time and cache flag (`refresh: true` bypasses fresh
TTL cache). One lazy cached read-only detector per runtime; never probes at startup, starts no
process, carries no paths/commands/observations; triggers never authorize. Without a source:
`api.capability-unavailable`.

## Version axes and failure matrix

| Axis | Owner | Rule |
|---|---|---|
| Launcher | `Directory.Build.props` / tag | `update.json` version; `rl --version` |
| Module contract | `Re.Module.Contracts` assembly | Other contract refused before load |
| Manifest schema | `module.json` `schemaVersion` | Exact 5; missing/duplicate/other refused |
| Signature version | `module.json` `signatureVersion` | Exact 6 canonical v6 descriptor; 1–5/missing refused |
| Registry schema | signed registry `schemaVersion` | Exact 3; 1/2/unknown refuse document |
| Daemon wire | `DaemonWire.WireVersion` | Reported in handshake |
| Desktop bundle | `VERSION` | `update desktop apply` refuses mismatch |

| Failure | Result |
|---|---|
| Manifest missing | "not configured"; nothing changes |
| Manifest/signature/sums/archive invalid or unsafe | refusal before trusting/extracting/swapping |
| Transient download failure | bounded retry; verified `.part` kept |
| Staged `rl --version` fails/times out/wrong version; swap fails | refusal; current tree untouched/restored |
| Registry stale beyond grace / invalid signature / digest mismatch / resolution conflict | refusal; installed set and cached doc untouched as applicable |
| Module validation/commit fails | staged tree deleted; journal restores moved packages/receipts |
| Lockfile malformed/stale or local directory | `audit` finding; `restore` refuses before download, installed copy untouched |
| Crash mid-install/update or launcher/desktop swap | next module operation/startup or update/rollback recovers journal |
| Daemon reload fails | install stays; field reports deferred reload |
| Desktop manifest lacks `desktop`/not installed/`VERSION` mismatch | desktop apply refuses; CLI update unaffected |

## Verification and limits

```bash
dotnet test tests/Re.Cli.Tests --filter FullyQualifiedName~UpdateTests
scripts/check-release-update.sh artifacts/rl-linux-x64.tar.gz
dotnet test tests/Re.Cli.Tests --filter "FullyQualifiedName~ModuleRegistryTests|FullyQualifiedName~ModuleManagementTests"
dotnet test tests/Re.GameKit.Tests --filter FullyQualifiedName~DeliveryTransactionTests
dotnet test tests/Re.Daemon.Tests
scripts/check-daemon-hot-reload.sh artifacts/rl-publish/rl
./gate.sh
```

Limits: distinct update/registry/module/revocation keys; update/revocation anchors have a current +
optional previous window, registry remains single-key (rotation is a trusted launcher/installer
change + re-sign), module manifests accept a key set. Windows endpoint/token paths and per-user
package are implemented/covered by native CI; Windows install roots/live game checks and macOS
packaging/install roots are unverified. Desktop update targets separate `rook/app`; `--stage` leaves
swap to desktop launcher; no desktop client/updater is packaged here. `modules.lock.json` is
unsigned, does not pin future resolution and records exact archives for explicit restore.
