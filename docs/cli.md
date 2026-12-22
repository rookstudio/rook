Status: Current
Owner: Launcher CLI
Read next: [Installation](install.md)

# CLI guide

`rl` is the primary and supported interface. The typed daemon protocol and client library expose
the same product surface as the in-tree Avalonia desktop client; the typed daemon API is the shared
transport, and desktop packaging is not yet available.

## First screen

Run `rl` to see the version, loaded-module count and a shortcut to each available game's status or
menu. The six-line Rook mark uses the terminal foreground and an orange accent. It appears on
interactive colour terminals with Unicode and enough room. An empty library points to the module
registry when available, then falls back to local package installation.

`rl status` puts games needing attention first, with setup progress and the next action for each.
It renders the host-published status snapshot without opening `product.db` or loading modules;
a missing snapshot is reported as `unknown` and an expired one as `stale` with its age. Run
`rl status --refresh` to compose the live status providers explicitly and publish a fresh snapshot.
`rl overview` keeps installation, selection and the next action together; `rl module list` shows
the inventory first, then trust settings and manifest details.

## Play-time ledger

`rl stats summary` reads the local play-time ledger: total, today/week/month, every game's time,
session count and live sessions. `rl stats game <id>`, `rl stats sessions`, `rl stats current`,
`rl stats export --out FILE` and `rl stats clear --yes` are the rest of the surface.

The launcher records the session at the launch boundary, so a game module does not keep its own
counter; the daemon also closes sessions whose process or launching child disappeared. Nothing is
uploaded.

## Help and routing

`rl --help` lists command groups and shows required inputs for individual commands.
In a group such as `rl module --help`, **Commands** shows full invocations and **Explore**
links to nested menus, while a leaf such as
`rl module install --help` puts the invocation and examples first. Commands with required options
list them before the other switches. A bare group shows its menu on
stderr and exits 2.

The route at the top identifies each result in scrollback. Prompts stay inline, a live operation
fits its stage and percentage on one line, and redirected progress prints only its final status.
Lists switch to labelled records when columns would crowd a narrow terminal.

Use `--no-color` for unstyled text without artwork and `--json` for the structured result. No
alternate screen, pager or icon font is required.

## Checking the launcher

- `rl doctor` groups findings by severity, with errors first. A warning can appear on a healthy
  report. The exit code indicates failure when a check reports an error.
- `rl plugin list --diagnostics` adds refused extension-point verdicts (trust, conflict,
  misconfiguration or an unknown point) to the plugin inventory; honored and superseded
  contributions stay quiet. `rl module list --health` attributes the same verdicts to the
  module that contributed the plugin.
- `rl settings list` groups effective values by source. Use `rl settings get <key>` to see the
  description and any allowed values. An environment override takes precedence over a saved value.
- `rl daemon status` shows the socket and suggests starting a stopped daemon or listing operations
  on a running one. A version or protocol mismatch gets its own warning.

## Version and snapshots

`rl --version` prints the launcher version, the module contract version (`5`) and the bundled
contracts assembly version.
`rl kernel snapshot SUBJECT --kind KIND` reports what a snapshot would cover for any ecosystem that
claims the snapshotable verb.

## Completion cache

`rl cache status` shows the frontend, snapshot path, age, revision and whether a Tab can be
answered without composing the CLI; it uses the passive reader without opening the product store.
`rl cache refresh` writes the snapshot from the current catalog; `--force` rewrites a fresh one.
The snapshot is completion-only: it is never consulted for command execution, and a stale or
missing file falls back to the live CLI. A direct `rl completion complete -- <line>` request
also answers from a fresh snapshot before opening `product.db` or loading modules; a miss or
unsupported form falls through to the active path and refreshes the snapshot.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | The requested state is in place, including an already-stopped daemon and an empty operation list. |
| `1` | Failure or refusal. |
| `2` | The command line was misused. |

## Modules and games

The launcher base ships `library`, `library.local` and `sharing`, plus the Linux-only `proton`
module on Linux. The optional `accounts` module, account providers and games are registry packages;
the base archive contains no game module. The user module root is
`$XDG_DATA_HOME/rook/user-modules` by default; replacing the launcher bundle on upgrade leaves it
untouched. Packages from a registry can be installed with:

```bash
rl module list
rl module cleanup
rl module registry list
rl module registry install minecraft
rl status
```

After a launcher upgrade, old module folders left in the user module root are ignored by the
protected release inventory. Startup reports one summarized notice instead of one line per folder;
`rl module cleanup` previews the ignored folders and their reasons, and only `rl module cleanup --yes`
moves them to the hidden `.stale/cleanup-*` backup directory and removes their stale receipts.

`Re.LauncherHost` owns the passive router and the host-owned read models; `rl` is a thin
entrypoint over it, and the passive path constructs no `PluginHost` and loads no module code.
`rl --help`, group/command `--help`, `rl module list`, `rl module show`, `rl module audit`,
`rl module schema`, `rl module grants`, `rl library list`, `rl library show`,
`rl cache status`, default `rl status`, shell completion script generation
(`rl completion bash|zsh|fish|powershell`) and fresh-snapshot
`rl completion complete -- <line>` queries render without a product store or module loading.
`rl status --refresh` and `rl library list|show --refresh` are explicit live refreshes that
republish their snapshots; missing or stale snapshots report `unknown`/`stale` and never start a
provider. Help uses the packaged seed only when the profile has no catalog state. With profile
catalog state it reads a compatible profile snapshot: a readable snapshot with an unsupported
schema or that does not match the current build, scope, trust mode, catalog generation or catalog
mutation revision falls through to the active composition, which rebuilds and republishes the
surface, while a missing or corrupt snapshot renders minimal built-in root help. Root and
dynamic-root help also falls through to the active composition when the stored surface declares
dynamic command roots. Library renders from
its profile snapshot and reports `unknown` until one exists.

### Guest modules, grants and process consent

Host placement policy is set by `modules.placement` (`RL_MODULE_PLACEMENT`): `official-guest`
(default: official modules with grants -> guest, official without grants -> in-process; an
explicit per-module unsandboxed grant overrides guest placement for that exact identity),
`official-in-process` (official -> trusted in-process even with grants; a valid unsandboxed grant
also authorizes an eligible publisher/third-party registry module in-process) or `force-guest` (all
official and publisher-registry modules must run guest; packages without grants are refused with no
in-process fallback; unsandboxed grants are ignored). Publisher/third-party registry modules are
guest-only by default, with an explicit per-module unsandboxed grant as the sole exception outside
`force-guest`; protected release members stay in-process and are not grant-eligible; guest placement
is Linux x86-64 only. `sandbox.grants.json` is a signed capability declaration for guest execution,
not a module-selected mode and not an authority grant; official packages are accepted with or
without it. A grants-bearing module is placed in the Linux x86-64 guest runtime when policy selects
the guest, the helper/profile controls are available and the declaration is approved for the
profile. On platforms without a guest runtime (Windows and macOS), `official-guest` resolves
admitted official add-ons in-process, while publisher/third-party modules require a valid
per-module unsandboxed grant or are refused with `module.placement.guest-unavailable`;
`force-guest` refuses grants-bearing modules with no in-process fallback. On Linux, a missing
control or absent approval fails closed (`sandbox.unavailable` or
`sandbox.grant-consent-required`), and a guest dispatch failure never falls back in-process. Policy
is host-owned; no module or guest toggles placement, and changes apply on startup or the next
generation, never per invocation. `rl settings set modules.placement <value>`
stores the policy (the `RL_MODULE_PLACEMENT` environment override wins over the stored value); see
also `rl settings get modules.placement`. Official packages without grants are accepted in
transition in-process only and are not `force-guest` eligible. Sunrise, SS14, the HoYo family
(Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG are guest-migrated;
all new/migrated official games must ship signed grants and pass guest acceptance, with CI covering
both placements. DRG's required `drg-codec` pak codec is a host-trusted component inside the
single `drg` package (`components.json`), invoked through generic contract lanes with
`ExtensionOperationScope`; `force-guest` refuses/skips it, so DRG pak operations fail closed there
while the main guest module still loads. `drg-mint` is a separate optional package contributing
through `drg/integration@2`; it is not part of the `drg` package or source.
Persistent setup roots need explicit settings: RimWorld uses `RL_RIMWORLD_DIR`,
`RL_RIMWORLD_CONFIG`; Terraria uses `RL_TERRARIA_DATA`; Minecraft uses `RL_PRISM_INSTANCES` for
Prism discovery; Hytale uses `RL_HYTALE_ROOT`, `RL_HYTALE_GAME_DIR`, `RL_HYTALE_USER_DATA`; HoYo
family `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`; DRG uses
`RL_DRG_DIR`; Steam handoff roots use `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`. In-process official code
remains trusted and can technically bypass API conventions; the guest placement is the enforced
boundary.

### Per-module unsandboxed opt-in (dangerous)

A per-module, per-profile grant is the explicit dangerous exception that runs one module
in-process instead of in the guest. The backend, CLI, typed API and desktop UI are implemented. An
in-process module has the launcher user's full filesystem,
network and process rights; a signature is admission control, not a sandbox, and declared
`sandbox.grants.json` grants are not enforced for in-process execution.

```bash
rl module unsandboxed plan example-game
rl module unsandboxed grant example-game --plan-hash <hash> --yes
rl module unsandboxed revoke example-game --yes
```

- `plan` is read-only and prints a deterministic plan id/hash, exact module identity/version,
  descriptor/tree/package digests, signer evidence, platform RID, profile scope, placement policy,
  current placement/grant state, risks, warnings and `CanApply`.
- `grant` requires the exact `--plan-hash` from the reviewed plan and `--yes` (double
  confirmation). The plan is re-checked under the mutation lock; a stale plan, `force-guest`,
  protected host/bundled module, malformed grant store, failed trust/revocation/package check or
  already-active grant is refused with a typed error. A running daemon reloads after the command;
  the new grant is rolled back if that reload fails.
- `revoke` requires `--yes` and keeps an audited durable tombstone even when the daemon reload is
  deferred. The grant binds the exact module id/version, canonical descriptor digest, tree digest,
  package/assembly digest, verification/signer evidence, platform RID and profile; any update or
  identity change invalidates it. `force-guest` ignores every grant and fails closed; a malformed
  grant-store row fails closed and refuses overwrite; there is no automatic fallback on guest
  failure. `rl module list`, `rl module show` and `rl module audit` include grant state and
  warnings.
- Typed API equivalents are `IModulesApi.PlanModuleUnsandboxedGrantAsync`,
  `GrantModuleUnsandboxedAsync`, `PlanModuleUnsandboxedRevokeAsync` and
  `RevokeModuleUnsandboxedAsync`; mutations require a matching `ConsentGrant` that explicitly
  grants both `Write` and `Execute`.

### Guest seams and supported contributions

Launch requests carry optional bounded `Arguments`. `IExternalHandoff` hands declared `store-app`
and `external-uri` targets to the host (one-shot per-dispatch process consent, declared
`launchables` grants, no PATH search). `ISelectedFileAccess` stages one selected host file or
exports one guest file to an exact selected destination (2 GiB bound, no links/special files);
for guest dispatch, file/directory inputs grant exact-path read consent and output parameters need
`ParamEffect.Write` or `ParamEffect.Delete` for write consent; CLI paths must be fully qualified.
Directory import staging remains `IImportStaging`. `sandbox.grants.json` credential grants with
`usage: http` require `header` and a secret-looking host `setting` declared in the module manifest
(optional printable-ASCII `prefix`); the host resolves the `RELIB_*`/`RL_*` deployment value and
injects the header per request/redirect hop only for granted origins, never exposes it to the
guest, refuses a guest-supplied header with the same name, and fails closed on missing required,
invalid, ambiguous or overlapping bindings (`optional: true` skips a missing value). `usage: launch`
and `usage: tool` credential grants remain unsupported (required ones refused, optional ones
skipped). Account-derived launch secrets use the host-proxied `IAccountLaunchWorkflow` seam: the
guest supplies a bounded account id, declared capability, bounded parameters and material-name to
placeholder map; the host requires a selected/authorized account and manifest-declared capability,
acquires the material host-side, injects `LaunchSecretMaterial` placeholders at the process
boundary, returns only explicitly non-secret visible facts and disposes the lease; direct guest
broker material/token calls remain refused. Supported guest contributions are game/status
providers, doctor probes, content-sort, share, netplay, server-browser (including join), launch
extensions, plugin attachments, vocabulary and fixed plugin exports. Module-defined contract
extension points use the generic bounded-JSON contract lane (`IExtensionContractRuntime`); legacy
CLR extension points are in-process only and guest registration rejects them with
`guest.legacy-extension-point`. ContractGen schema v2 accepts optional `extensionPoints`
declarations and generates typed provider/client adapters with payload validation for their named
operations; large share payloads and documents use host-owned chunked blob staging under the
unchanged 48 KiB inner request and 64 KiB host-call envelopes, and guest share apply receives
host-derived one-shot dispatch consent only for declared source prefixes and launchables needed by
the approved apply.
Unsupported families remain account providers, store integrations and daemon handlers.

Inspect a module's declaration without loading its assembly (passive, read-only):

```bash
rl module grants ./Acme.Game
rl module grants --schema
rl module grants --schema --output sandbox.grants.schema.json
```

`rl module grants` reports the declared grant count and noun-scoped summary lines; it does not
approve, apply or change grants. For `credentials`, a `usage: http` grant prints as
`credential <name> -> http via <origins>` and requires `header`, `setting` (a secret-looking host
deployment setting declared in `module.json`'s `settings`) and optional `prefix`; `usage: launch`
and `usage: tool` remain accepted declaration values without an injection path. The secret value is
supplied to the host as an `RL_*`/`RELIB_*` deployment setting, never placed in the declaration or
granted to the guest. Every non-empty declaration is bound to a fingerprint of the verified package
snapshot, declared grants and resolved read-only/read-write/host storage roots; credential
declarations are included in the verified snapshot/declaration evidence. An interactive session
prompts for that exact fingerprint and stores the approval under the profile's data directory
(`$XDG_DATA_HOME/rook/sandbox/grant-approvals.json` on Linux, mode `0600`). A non-interactive or
daemon run fails with `sandbox.grant-consent-required` until the same fingerprint was approved;
declining prompts fails with `sandbox.grant-denied`. Any package, grant, access mode or resolved-root
change requires a new approval.

There is no dedicated `rl module grant approve|revoke` command in this release. To revoke an
approval or force re-approval, remove the module's entry from `grant-approvals.json` (or delete the
file to clear all approvals) and restart; the next interactive start asks again. Removing the
module also ends its use of the approval. Do not treat the approval file as portable authority.

The Linux x86-64 guest profile requires kernel 5.13 or newer, Landlock ABI 4 or newer, seccomp,
compatible user namespaces/AppArmor, and a delegated cgroup v2 parent exposing `cpu`, `memory` and
`pids`. A plain user shell commonly refuses with
`sandbox.unavailable cgroup_controllers_missing cpu`; run the qualification or command-mode smoke
under a delegated service such as:

```bash
systemd-run --user --wait --pipe --collect --property=Delegate=yes \
  --property=DelegateSubgroup=supervisor -- ./scripts/check-sandbox-command-mode.sh --no-build
```

The release image carries `native/rook-sandbox`, `sandbox/worker/Re.Sandbox.Worker` and
`sandbox/module-worker/Re.Sandbox.ModuleWorker`; keep them beside `rl`.

Guest path, launch and process authority is derived host-side per dispatch from the command
declaration and the values the host CLI parsed. A flag or option marked `ParamEffect.Process`
(for example a game module's `--allow-launch`) must be present and non-empty; directory or file
input controls grant read consent only for the exact selected path, and grant write consent only
when the parameter's effect includes `ParamEffect.Write` or `ParamEffect.Delete`. Consent matching
is exact after normalization and never widens to a parent, child or prefix. A guest cannot create,
widen or reuse this consent. Selected-file CLI paths must be fully qualified; a relative CLI path
is not covered by guest consent even if a module normalizes it inside the guest. Guest
`process-session.start` requires that consent, checks the executable and working directory stay
inside granted roots without symlink traversal, and runs through the native helper in command mode
under the same namespaces, private mount root, Landlock, seccomp, cgroup and rlimit confinement,
with a restricted command allowlist (no network sockets, no `kill(2)`, no namespaces/mount, no
W^X; local AF_UNIX socketpairs are permitted for the runtime; declared writable roots may execute
in command mode). Some JVM or tool features may fail under that allowlist. Host `LaunchWorkflow`
remains the only approved game launch path; an approved game process runs as the launcher user and
is trusted at that level.

`state` and `cache` grants are bounded per declaration (1 GiB maximum each) and map to the module's
host-owned state/cache directories. Budgets are checked before and after each guest dispatch only;
there is no in-flight filesystem or cgroup quota, so concurrent writes can overrun until the next
check. Pre-release `<data>/<id>` directories and old in-process SQLite records are not migrated or
imported into the guest store (clean slate). The guest store provides atomic `IStore` and
`IStoreAtomic` semantics. Unsupported guest contributions (account providers, store integrations
and daemon handlers) are recorded and remain unavailable; see the supported matrix above.

The same CLI is the authoring surface; no source checkout is required:

```bash
rl module new Acme.Game --template game
rl module new Acme.Plugin --template extension
rl module check Acme.Game --tests --load
rl module pack Acme.Game --key publisher.pem
rl module verify Acme.Game/artifacts/modules/acme-game-1.0.0.tar.gz \
  --trust-key publisher-public.pem --trust-mode pinned
```

A registry maintainer runs the publication gate over one child registry before signing or
uploading it:

```bash
rl module registry check registries/acme --trust-key keys/acme-public.pem
```

It hashes each archive, extracts it with the confined archive policy, and checks the manifest,
host API, entry and dependency ABI, provenance, host-owned assemblies and version-6 signature. It
never loads package code. `--allow-unsigned` is only for a local draft and is refused by the
official release path.

### Registry install proof

`scripts/check-registry-install.sh` proves consumption, not just verification: it creates and packs
a module, signs it and a one-entry child registry with ephemeral ECDSA P-256 keys, installs the
package with `rl module registry install --registry <registry.json>` into a temporary user module
root under pinned trust, runs the generated command, checks the installed manifest and
`.receipts/<id>.json`, then corrupts the package and asserts the digest refusal leaves no module.

```bash
scripts/check-registry-install.sh
RL_BINARY=artifacts/rl-publish/rl RookRegistryRoot=../rook-registry \
  scripts/check-registry-install.sh
```

It uses a temporary `HOME`/`XDG` profile, a local `rook-registry` checkout and no network. A missing
`rl`, builder, SDK feed or `openssl`/`python3`/`jq`/`dotnet` prints a named `SKIP`; a real install or
command failure exits nonzero. The registry format and signing stay owned by
[`rook-registry/docs/registry.md`](../../rook-registry/docs/registry.md).

The default index is a static file from
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json`, with a jsDelivr
mirror and no GitHub REST API use; pass `--registry <index.json|URL>` or set `RL_REGISTRY` for a
local or community source. The trust anchors, key rotation and update rules are in
[`install.md`](install.md), [`delivery.md`](delivery.md) and [`security.md`](security.md).

A game adds its own command group when its module is installed. See the
[support matrix](support-matrix.md) for what each integration actually covers.

## Content deployment

A game that exposes `IContentDeployment` gets a neutral file-deployment surface. The game supplies
the desired files and roots; the platform owns the lockfile, plan, journal, backups and recovery.
These commands are separate from `content install`, which installs packages through the game's own
`IContentApply`.

```bash
rl content status --instance main
rl content conflicts --instance main --json
rl content diff --instance main --method copy
rl content deploy --instance main --plan-hash <hash> --yes
rl content verify --instance main --json
rl content ingest --instance main --all-modified --all-untracked --yes
rl content purge --instance main --yes
```

`diff` is the read-only plan; `conflicts` returns the same plan plus every conflict the ownership
record already reports, with stable kind, entry ids and winner. `deploy` refuses without `--yes` and
requires `--plan-hash` from the reviewed `diff` plan. `verify` deep-hashes every recorded target and reports
drift as findings while the command itself succeeds. `ingest` records modified or untracked files as
external bytes: it writes only the ownership record, and a later plan preserves those bytes rather
than deleting them. `purge` removes only files the ownership record names, restores displaced
backups and keeps edited files in the backup area. No command downloads content or names a game in
the platform core.

The download queue is a separate explicit surface, so a catalog install and a transfer are never
confused:

```bash
rl content download enqueue https://example.invalid/mod.jar --destination /tmp/mod.jar --sha256 <hex>
rl content download list
rl content download run dl-0123456789abcdef --yes
rl content download pause dl-0123456789abcdef
rl content download resume dl-0123456789abcdef
rl content download cancel dl-0123456789abcdef
```

An enqueue requires the digest and records intent only; `run` verifies the destination through
`ContentFetcher` and resumes a verified `.part`. A running transfer is not preempted from another
process: pause/cancel win when it finishes, and a resume starts from the part.

A mapped archive can be previewed and applied without a game-specific installer:

```bash
rl content archive plan mod.zip --root /games/example --map Data=mods --json
rl content archive apply mod.zip --root /games/example --map Data=mods --plan-hash <hash> --yes
```

`--map` is an explicit archive-prefix to target-prefix mapping; `--choice key=value` supplies
headless choices. Zip, tar, tar.gz and 7z are supported under the same entry/total/link limits;
RAR is still refused by its container header before any entry is parsed.

A portable schema-3 collection can be validated and ordered without resolving or downloading it:

```bash
rl content collection plan collection.json --json
rl content collection plan collection.json --choice optional.mod=yes --json
rl content collection apply collection.json --game eco:example --instance main --yes
```

The plan selects optional entries from explicit choices, orders the declared phases, checks
dependencies/conflicts and validates patch targets. Apply resolves and writes each non-empty phase
in order through the game's own `IContentGame`/`IContentApply`; each phase carries the cumulative
selection so a later barrier does not drop an earlier one. Patches remain plan evidence, not a
platform mutation.

A FOMOD archive can be reviewed without a game-specific module:

```bash
rl content archive fomod mod.zip --choice Variant=A --game-version 1.20 --json
rl content archive fomod-apply mod.zip --root /games/example --choice Variant=A \
  --plan-hash <hash> --yes
```

The planner reads `fomod/ModuleConfig.xml`, applies explicit group selections, evaluates flag and
game-version dependencies, and lists exact source/destination files. A file dependency needs an
installed-file inventory and is reported as unresolved instead of guessed. The apply command
verifies the plan hash, extracts only the selected sources and writes them through the deployment
engine with copy semantics and backups.

## Game-pack feeds

A separately shipped game-pack feed is signed data under the product data root, not a module
package. The host owns the install command at the `feed` root; `recipe` stays owned by the
dynamic game-pack module, so a compiled command never claims part of that tree.

```bash
rl feed install --from https://example.invalid/recipe-packs/
rl feed install --from ./recipe-packs --yes
rl feed install --from /srv/rook/recipe-packs --yes
```

The source is an https directory URL or a local directory holding `index.json`, the detached
`index.sig` and the pack documents named by the signed index. The launcher verifies the exact index
bytes with its pack admission, checks every digest and revocation entry, stages the tree and
replaces `<data>/recipe-packs` atomically. Without `--yes` it fetches and verifies but writes
nothing. A refused signature, digest, name or unavailable revocation keeps the previous feed; the
game-pack runtime reads the new one at the next start.
