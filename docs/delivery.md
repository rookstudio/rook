# Delivery: launcher, modules and dependencies

Status: current · Owner: rook · Read next: [releasing.md](releasing.md), [key-custody.md](key-custody.md)

This is the end-to-end contract for how software reaches a user's machine. It covers the launcher
tree, user game modules, the signed registry, the typed daemon and the separate desktop bundle
update path. The canonical commands are `rl update check|apply|rollback`,
`rl update desktop check|apply|rollback` and `rl module registry install|update`. No desktop
client is packaged in this tree yet; the desktop commands operate on a bundle at `rook/app` when
one is installed.

## Install roots

| Artifact | Root | Updated by |
|---|---|---|
| CLI (`rl` + bundled platform modules) | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli` | `scripts/install.sh`, `rl update apply` |
| Desktop bundle (separate client root; not packaged here yet) | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/app` | `rl update desktop apply` |
| User modules (games, providers, shared kits) | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/user-modules` | `rl module *` |
| Product state, instances, accounts | `${XDG_DATA_HOME:-$HOME/.local/share}/rook` | product commands |
| Product database | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/product.db` | the launcher |
| Download and registry cache | `${XDG_CACHE_HOME:-$HOME/.cache}/rook` | fetchers |

The CLI and a desktop bundle never write each other's roots. A CLI update leaves the desktop
bundle alone; a desktop update leaves the CLI, user modules and product state alone. User modules
survive both.

## Trust chain

```text
update anchor (ECDSA P-256)       ├─ update.json signature, SHA256SUMS signature
registry anchor (ECDSA P-256)     ├─ registry index + child registry signatures
module anchor (ECDSA P-256)       ├─ module manifest signatures (v1 entry-only, v2 every file, v3 files + declarations, v4 dependency graph, v5 platforms)
revocation anchor (ECDSA P-256)   └─ revocations.json signature
```

A launcher embeds four distinct public anchors (`OfficialTrust`). `RL_UPDATE_TRUST_KEY`,
`RL_REGISTRY_TRUST_KEY`, `RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS` and
`RL_REVOCATION_TRUST_KEY` replace them independently. Official releases sign updates/checksums,
registry documents, module manifests and revocations with separate role keys. `RL_UPDATE_TRUST_KEY`
is the current update anchor. `RL_UPDATE_PREVIOUS_TRUST_KEY` optionally names one previous update
anchor for a rotation window: the launcher then accepts a manifest or `SHA256SUMS` signature from
either key. Both are deployment configuration; no previous key is shipped by default, and removing
`RL_UPDATE_PREVIOUS_TRUST_KEY` ends the window. `rl trust rotate CURRENT NEXT --role update|revocation
--out DIR --yes` validates two public P-256 anchors, writes normalized copies and a `rotation.env`
that names the new current and old previous keys; it never touches a private key or an embedded
anchor. The module role stages the ordered `RL_MODULE_TRUST_KEYS` set; the registry anchor has no
key set and remains a release-only anchor. Signature verification is admission control, not a sandbox: an in-process admitted module runs as trusted code in the launcher process, and host placement policy (`modules.placement`, `RL_MODULE_PLACEMENT`: `official-guest` default, `official-in-process`, `in-process`, `force-guest`) places granted modules in the Linux x86-64 guest runtime or in-process. Official and third-party registry modules follow the same grant/no-grant ladder: ungranted packages run in-process with the full API, granted packages run in the guest when available, `in-process` disables the guest sandbox for every admitted module, and `force-guest` requires signed grants and the guest runtime with no in-process fallback (every unsandboxed grant is ignored). The explicit per-module unsandboxed grant (backend/CLI/API/desktop UI) overrides guest placement for a granted package outside `in-process`/`force-guest`; protected release members stay in-process and are not grant-eligible. Missing guest controls on Linux fail closed (`sandbox.unavailable`), never falling back in-process. `sandbox.grants.json` is not a placement switch or authority grant; host consent, admission and placement decide its use.

**Transition signatures.** A normal release writes `update.json.sig` and `SHA256SUMS.sig` with the
current update key. A rotation release additionally writes `update.json.sig.next` and
`SHA256SUMS.sig.next` with the replacement key, while leaving the primary `.sig` signed by the old
key. Old clients verify the primary; launchers and installers that already embed the replacement
anchor fall back to `.sig.next` over the same bytes. A normal release removes a stale `.sig.next`.
The release workflow sets this mode when `UPDATE_PREVIOUS_SIGNING_KEY` is present; it requires the
repository variable `UPDATE_PREVIOUS_ANCHOR_SHA256` to match the old key's public fingerprint.
`UPDATE_SIGNING_KEY` must always match the update anchor compiled in the tagged source. The update
anchor exists in `OfficialTrust` and `scripts/install.sh`;
`scripts/check-trust-anchors.sh` refuses a release tree where they disagree.

A complete update-anchor rotation is therefore:

1. Run `rl trust rotate OLD.pem NEW.pem --role update --out rotation --yes` and keep the printed
   fingerprints.
2. Commit the normalized new public anchor to `OfficialTrust` and `scripts/install.sh`; bump the
   launcher version.
3. Set `UPDATE_SIGNING_KEY` to the new private key, `UPDATE_PREVIOUS_SIGNING_KEY` to the old private
   key, and the repository variable `UPDATE_PREVIOUS_ANCHOR_SHA256` to the old public fingerprint.
4. Tag the release. The workflow publishes old-signed `.sig` plus new-signed `.sig.next`; old clients
   install it through the primary signature, and clients already running the new anchor verify the
   same release through `.sig.next`.
5. After the rollout window, remove `UPDATE_PREVIOUS_SIGNING_KEY` and
   `UPDATE_PREVIOUS_ANCHOR_SHA256`; the next release signs `.sig` with the new key only.
6. Keep `RL_UPDATE_PREVIOUS_TRUST_KEY` only while an operator needs to accept the old anchor on a
   deployment; remove it to end the window.

**Official add-on feed.** The default snapshot URL is `https://raw.githubusercontent.com/rookstudio/rook-registry/registry/official-addons/stable/linux-x64/inventory.v1.json` for `linux-x64`; other platforms or channels set `RL_OFFICIAL_ADDONS_URL` to the published per-RID feed (for example `.../official-addons/stable/win-x64/inventory.v1.json`), still verified against the compiled update anchor(s).
The `linux-x64` snapshot is built from a protected host release inventory and binds its `rid`, host contract and channel; missing, expired or tampered evidence refuses add-on admission while bundled modules continue, and another RID cannot use it as proof.

## Launcher update

1. `rl update check` reads the manifest named by `updates.manifest` / `RL_UPDATE_MANIFEST`, or the
   official `.../releases/latest/download/update.json`. It verifies `update.json.sig` before
   trusting any field and compares version and channel with the running launcher.
2. `rl update apply` downloads the archive named by the manifest into a disposable directory.
   Transient network/IO failures and 408/429/500/502/503/504 responses are retried up to four
   attempts with a short backoff, honoring `Retry-After`; a verified `.part` and its metadata are
   kept between attempts and across invocations. Other 4xx responses and checksum mismatches are
   not retried.
3. It verifies, in order: the archive digest named by the signed manifest, the detached
   `SHA256SUMS.sig`, and the archive against the signed sums. One hash covers both checks.
4. It extracts into a staging tree beside the CLI root (same filesystem, so the final rename cannot
   fail cross-device). Unsafe paths and non-regular entries are refused.
5. It requires `rl` and `modules/`, sets the executable bit, and runs `staging/rl --version` with a
   20-second deadline. The reported version must match the version named by the signed manifest; a
   binary that cannot start or identifies as another release never replaces a working tree.
6. `update`/`rollback` first re-executes from a copy under `<data>/.updater` so the running
   single-file host never pages from a tree it is about to move. The copy takes the launcher root's
   cross-process lock, recovers any interrupted transaction, and records a journal naming the
   current tree, staging tree and `cli.previous`. The journaled swap
   moves the current tree to `cli.previous` and the staging tree into `cli`. A crash at either step
   is rolled back by the next update/rollback; the tree retains exactly one rollback point.
7. It repairs `~/.local/bin/rl` before the swap, while `cli/rl` still exists. The link target path
   does not change, so it stays valid afterwards; a failure to write only the convenience link
   does not fail the update.
8. If a daemon is running and idle, the update stops it and starts the new executable after the
   swap. A busy daemon, or one hosting the update command itself, is left running and reported as
   "restart deferred". A command-shaped request from a different daemon protocol generation is
   refused with an actionable restart message.
9. `rl update rollback` runs the same journaled transaction in reverse: `cli.previous` becomes
   `cli`, the replaced tree is retained as `cli.failed-<id>`, and the link is recreated.
10. `rl update apply --repair` reinstalls the signed release when its version already equals the
    running launcher; the digest, signature, staged smoke and version binding still apply.

The same signed manifest may name a desktop bundle. `rl update desktop check` compares
`app/VERSION` with the manifest version and `rl update desktop apply` verifies the desktop archive
against the same signed `SHA256SUMS` and its manifest digest, checks the bundle layout and version,
and swaps `app` through the same journal; `rl update desktop rollback` restores `app.previous`.
`--stage` places the validated tree at `app.pending` for the desktop launcher to swap on its next
start. An immediate swap requires the desktop client stopped unless `--allow-running` is explicit.
The desktop tree and CLI tree are never replaced by each other's command. No desktop client is
packaged in this tree yet, so these commands operate only on a bundle installed there.

A missing manifest (HTTP 404 before the first release) is a successful "not configured" read.
A present manifest with a missing or invalid signature is a hard refusal. A publisher error that
names a different archive, version, channel or build fails closed before the swap.

**Channel rule.** A `stable` launcher accepts a `stable` manifest. A `beta` launcher accepts
`stable` and `beta`. The single official `update.json` is the latest release; a stable launcher
therefore never applies a beta build even when the manifest is newer.

**Daemon rule.** `rl update apply` never kills active work. It drains and restarts a running typed
daemon only when the daemon reports no active operations, no game session is running and it is not
already draining; an incompatible daemon is reported as restart required, never stopped. Otherwise it
reports a deferred restart (naming the active operations or running game sessions when present).
`rl daemon status` compares the daemon's launcher version and wire-protocol version with the CLI and
prints a `Skew` field when they differ. Direct `rl` commands that submit work first refuse a daemon
from another protocol generation instead of executing a shape it may misread.

## Module install and update

The registry is a signed discovery document, not a package index: every offer names its own URL and
whole-archive SHA-256, so official games can live in independent repositories and static hosts. A
schema-3 offer may carry optional closed `triggers` tokens such as `app-installed:steam`; the host's
bounded local detector may use them as discovery suggestions only, never as execution authority.

```text
rl module registry install ID
  ├─ load + verify index/child registry (signature, schema, expiry + offline grace)
  ├─ resolve ID + required dependencies; optional ids only when named with --with
  ├─ resolve constraints with deterministic bounded backtracking (10,000 candidate steps);
  │  installed/provided versions and signed offers are candidates
  ├─ filter offers whose minHostApi exceeds this host per candidate (registry warning)
  ├─ for updates, add unchanged installed dependency ranges and validate reverse dependents
  ├─ reject a cycle or a range no single version satisfies
  ├─ for every selection: download over https, verify the archive digest
  ├─ stage the whole resolution under <modules>/.staging/<id>
  ├─ validate once through the production module loader and the revocation feed
  ├─ write a receipt per package below <modules>/.receipts/<id>.json
  ├─ journal + lock the module root, move packages and receipts into place,
  |  retaining each replaced tree under .backups/<id>
  └─ on any commit failure or crash: restore every moved path in reverse order
```

An install or update request is **atomic per resolved set**. A new root and the dependency versions
it selected are installed together or not at all. Download and validation failures happen before
any installed directory moves.

`rl module update` is the same transaction for an explicit local package. `rl module rollback ID`
restores the newest backup and its receipt after staging and validating them; a version revoked by
the signed feed is refused even when it is still on disk. `rl module remove ID` refuses while a
loaded module declares an `after` edge or a receipt records a dependency on it, and always needs
`--yes`.

**Receipts and lockfile.** A receipt records the installed id/version/digest, the source, the
whole-archive URL/digest when one exists, and every resolved dependency edge (id, range, concrete
version). `rl module audit` checks those promises against the modules actually present and fails on
a missing, mismatched or unsatisfied dependency. Receipts live outside the signed module directory,
so the signature-version-6 descriptor still covers exactly the publisher's files. After every successful module
mutation the launcher refreshes `modules.lock.json` from the receipts; `rl module lock` does the same
explicitly. The lock is a local, unsigned snapshot in dependency-first order. `rl module restore`
downloads the exact archives it names, verifies their archive digests, validates the set through the
production loader, and replaces the installed copies in one journaled transaction. A local archive
keeps its absolute path and digest and can be restored while that file exists; a local directory
install carries no archive, so restore names and refuses it.

**Dependency rules.**

- One version per module id is installed. A diamond is accepted only when one selected version
  satisfies every range.
- Resolution is deterministic bounded backtracking over signed offers and installed/provided
  versions; it fails if no single version satisfies every range.
- An installed version that satisfies every range is preferred and not re-downloaded.
- An installed dependency outside the range may be upgraded to a compatible offer only when the
  whole graph resolves; updates also enforce the dependency ranges of unchanged installed
  receipts/manifests in bounded passes and refuse a plan that breaks a reverse dependent.
- Signed offers requiring a newer `minHostApi` remain structurally valid but are hidden per
  candidate with a registry warning instead of invalidating the registry; a range met only by
  such offers fails with the newer-host-API diagnostic.
- A resolution that would move an installed id to an older version fails unless `--replace`
  explicitly permits the downgrade. Updates never silently downgrade a root or a dependency.
- Bundled modules (`library`, `library.local`, `sharing` and Linux-only `proton`) cannot be replaced by a registry package. A dependency
  that requires a newer bundled module refuses the install and asks for a launcher update.
- `modules.lock.json` pins what is installed, not what a future update should choose. `registry
  update` still resolves fresh signed ranges and then rewrites the lock. Restore is explicit and
  refuses local directory archives.
- `rl module registry update --all` resolves every installed root against one version selection and
  commits the whole plan in one transaction. A cross-root conflict or any failed package leaves the
  profile untouched; it is not a sequence of independent per-module updates.

**Local packages.** `rl module install DIR|ARCHIVE` copies into staging, inspects it data-only
(manifest, trust, revocation, ABI, entry metadata, declared dependencies and file tree), moves it
into place and records the trust history. Package code does not execute during install, update,
rollback, verify or registry mutation; the next startup places an admitted module according to
host placement policy. `rl module verify` uses the same data-only inspection and never loads the
assembly.

**Daemon reload.** A successful module mutation asks a running daemon to reload its module
generation in place. The acknowledgement is observed before the command ends; the next process,
including a one-shot CLI, sees the new manifests immediately. A reload failure is reported but does
not turn a completed on-disk install into a failed one.

**Typed module install.** Over the typed application API, `IModulesApi.PlanModuleInstallAsync`
and `InstallModuleAsync` accept only a module id plus optional exact version/range, resolve the
offer from a signed registry, and require explicit grants for the applicable `Network`
(registry/inventory fetch), `Write` (module store/receipts) and `Execute` (module activation)
effects before a journaled install and daemon generation reload. An official add-on must match the
current verified official-addon inventory and is promoted into the host-owned content-addressed
store; a missing or stale inventory is refreshed through the host single-flight service as part of
the consent-visible network preflight. Signed third-party offers install and reload through the
same path and report `Activated` from generation observation; host placement policy decides
whether the reloaded module runs in-process or in the guest. The explicit dangerous per-module
unsandboxed grant (`rl module unsandboxed plan|grant|revoke`, typed API and desktop UI) only
changes a granted package from guest to in-process outside `in-process`/`force-guest`; `force-guest`
ignores every grant and fails closed. Official and third-party packages are accepted with or
without grants; official packages without grants are accepted in transition in-process only (not
`force-guest` eligible).
trusted. After durable commit, the daemon reload runs under the operation lease
while the previous generation keeps serving; a reload failure leaves the previous generation,
state identity and disk catalog pointer current and returns a typed installed-but-not-activated
outcome.

**Application-install trigger snapshot.** `IModulesApi.QueryApplicationInstallTriggersAsync`
returns the host's bounded, ordinal-sorted snapshot of detected closed application-install trigger
tokens with its observation time and cache flag (`refresh: true` bypasses a fresh TTL cache). The
host owns one lazy, cached, read-only detector per runtime; it never probes at startup, starts no
process and carries no paths, commands or per-probe observations across the typed API. Triggers are
advisory discovery suggestions only and never authorize installation or execution. A runtime
without the trigger source fails closed with `api.capability-unavailable`.

## Version axes

| Axis | Owner | Rule |
|---|---|---|
| Launcher version | `Directory.Build.props` / release tag | `update.json` version; `rl --version` |
| Module contract | `Re.Module.Contracts` assembly | A module built against another contract is refused before load |
| Manifest schema | `module.json` `schemaVersion` | Exact 5; missing, duplicate or any other version is refused by every surface |
| Signature version | `module.json` `signatureVersion` | Exact 6: canonical domain-separated descriptor binding schema 5, package format 2, declarations, graph, platforms, routes/exports and every file; versions 1-5 and missing/0 are refused |
| Registry schema | signed registry `schemaVersion` | Exact 3; schema 1/2 and unknown versions refuse the whole document |
| Daemon wire | `DaemonWire.WireVersion` | Reported in the typed daemon handshake |
| Desktop bundle | `VERSION` | `rl update desktop apply` refuses a mismatched archive |

## Failure matrix

| Failure | Result |
|---|---|
| Manifest missing | successful "not configured"; nothing changes |
| Manifest signature invalid | refusal before any field is trusted |
| Transient download failure (network, 408/429/5xx) | bounded retry with backoff; verified `.part` kept |
| Archive digest differs from manifest | refusal before extraction |
| `SHA256SUMS` or its signature invalid | refusal before extraction |
| Archive unsafe or not a tar.gz | refusal before extraction |
| Staged `rl --version` fails, times out or names another version | refusal; current tree untouched |
| Swap fails | previous tree restored; error names the root |
| Registry index stale beyond grace | refusal |
| Registry document signature invalid | refusal; cached document not used for a failed signature |
| Package digest mismatch | refusal; installed set untouched |
| Resolution cycle / conflicting ranges | refusal with the conflicting ids |
| Module validation fails | staged tree deleted; installed set untouched |
| Commit fails mid-set | journal rollback restores every moved package and receipt |
| Lockfile malformed or stale | `module audit` reports a lock finding; `module restore` refuses before download |
| Lockfile entry is a local directory | restore refuses and names the module; installed copy is untouched |
| Crash mid-install/update | the next module operation **or launcher/daemon startup** rolls the journal back |
| Daemon reload fails | install stays; field says reload deferred |
| Crash mid-launcher-swap | the next update/rollback recovers the journal; `cli.previous` is the anchor |
| Desktop manifest has no `desktop` object | `update desktop apply` refuses; CLI update still works |
| Desktop archive `VERSION` differs from manifest | refusal before the tree swap |
| Desktop not installed | `update desktop apply` refuses and names the missing desktop root |
| Crash mid-desktop-swap | the next update/rollback recovers the journal; `app.previous` is the anchor |

## Verification

```bash
# launcher and module update and rollback paths
dotnet test tests/Re.Cli.Tests --filter FullyQualifiedName~UpdateTests
scripts/check-release-update.sh artifacts/rl-linux-x64.tar.gz

# module transaction, dependency resolution, receipts and revocation
dotnet test tests/Re.Cli.Tests --filter "FullyQualifiedName~ModuleRegistryTests|FullyQualifiedName~ModuleManagementTests"
dotnet test tests/Re.GameKit.Tests --filter FullyQualifiedName~DeliveryTransactionTests

# daemon handshake and generation reload
dotnet test tests/Re.Daemon.Tests
scripts/check-daemon-hot-reload.sh artifacts/rl-publish/rl

# whole repository
./gate.sh
```

## Deliberate limits

- The official release uses distinct update, registry, module and revocation keys. The update and
  revocation anchors each have a current + optional previous key window (`RL_UPDATE_TRUST_KEY` with
  `RL_UPDATE_PREVIOUS_TRUST_KEY`, and `RL_REVOCATION_TRUST_KEY` with
  `RL_REVOCATION_PREVIOUS_TRUST_KEY`); no previous key is shipped by default. The registry anchor
  is still single-key, so rotating it remains a trusted launcher/installer change followed by
  re-signing that role. Module manifests already accept a configured key set.
- Windows daemon endpoint, token paths and the per-user CLI package are implemented and covered by
  the native Windows workflow; Windows install roots and live game checks remain unverified. macOS
  daemon packaging and install roots are unverified.
- The desktop update commands target a separate `rook/app` bundle; `--stage` leaves the swap for
  the desktop launcher on its next start. No desktop client is packaged in this tree yet, so there
  is no in-app updater or background updater to exercise here.
- `modules.lock.json` is not a signature and does not pin future resolution; it records exact
  archives for explicit restore.
