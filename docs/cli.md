Status: Current
Owner: Launcher CLI
Read next: [Installation](install.md)

# CLI guide

`rl` is the primary supported interface; the typed daemon protocol/client expose the same product
surface as the Avalonia desktop in [Rook Nightly](install.md#rook-nightly).

Use `rl targets list <game-id>` to see the game's launch options. `rl library play <game-id>`
previews the active option; `--target <target-id>` chooses another. `--profile` names a launcher
data directory, not a game target. Add `--allow-launch` to
start it. If switching the profile or applying content is required, the preview also asks for
`--allow-write`. Games with dedicated setup or account flows return their own next command.

## First screen and play-time ledger

`rl` shows version, loaded-module count and shortcuts to available game status/menus. The six-line
Rook mark uses terminal foreground/orange on interactive colour Unicode terminals with room. An
empty library points to the registry when available, else local package install. `rl status` puts
games needing attention first with setup progress and next action; it renders a host-published
snapshot without opening `product.db`/loading modules (missing → `unknown`, expired → `stale` with
age). `rl status --refresh` composes live providers and republishes. `rl overview` keeps install,
selection and next action together; `rl module list` shows inventory then trust/manifest details.

`rl stats summary` reads local totals, today/week/month, per-game time, session count and live
sessions; also `rl stats game <id>`, `sessions`, `current`, `export --out FILE`, `clear --yes`. The
launcher records sessions at the launch boundary (modules keep no counter); the daemon closes
sessions whose process/launching child disappeared. Nothing is uploaded.

## Help, checking and exit codes

`rl --help` lists groups/required inputs. Group help (`rl module --help`) shows **Commands** and
**Explore**; leaf help (`rl module install --help`) puts invocation/examples first; required options
precede switches; a bare group prints its menu on stderr and exits 2. The route identifies results
in scrollback; prompts stay inline; live operations fit stage/percentage on one line; redirected
progress prints final status only; lists switch to labelled records on narrow terminals.
`--no-color` removes styling/artwork; `--json` returns structured output; no alternate screen,
pager or icon font is required.

- `rl doctor` groups findings by severity (errors first); warnings can appear on a healthy report; exit fails on errors.
- `rl plugin list --diagnostics` adds refused extension-point verdicts (trust/conflict/misconfiguration/unknown); honored/superseded stay quiet. `rl module list --health` attributes verdicts to the module.
- `rl settings list` groups effective values by source; `rl settings get <key>` shows description/allowed values; environment override beats saved value.
- `rl daemon status` shows socket, suggests start/list, warns on version/protocol mismatch.
- `rl --version` prints launcher version, module contract version (`5`) and bundled contracts assembly version. `rl kernel snapshot SUBJECT --kind KIND` reports coverage for an ecosystem claiming the snapshotable verb.
- `rl cache status` shows frontend/snapshot path/age/revision and whether Tab is passive (no product store); `rl cache refresh` writes from current catalog (`--force` rewrites). Snapshot is completion-only, never consulted for execution; stale/missing falls back live. `rl completion complete -- <line>` answers from a fresh snapshot before opening `product.db`/loading modules; a miss falls through and refreshes.

| Exit code | Meaning |
|---|---|
| `0` | Requested state in place (including already-stopped daemon / empty operations) |
| `1` | Failure or refusal |
| `2` | Command line misuse |

## Modules and games

Base ships `library`, `library.local`, `sharing`, plus Linux-only `proton` on Linux; `accounts`,
account providers and games are registry packages (no game in base). User module root:
`$XDG_DATA_HOME/rook/user-modules` (survives upgrade). `rl module cleanup` previews ignored old
folders and reasons; `--yes` moves them to hidden `.stale/cleanup-*` and removes stale receipts;
startup reports one summary after upgrade.

```bash
rl module list
rl module cleanup
rl module registry list
rl module registry install minecraft
rl status
```

`rl library collection list`, `add NAME`, `rename NAME NEW`, `remove NAME --yes` and
`member NAME ID [--remove]`, plus `rl library organize`, share one organizer with the desktop catalog:
favorites live in the library overlay, named collections in the product store, aliases resolve to
the canonical game id; `remove` deletes only the collection, games/overlay stay.

`Re.LauncherHost` owns the passive router/read models; `rl` is a thin entrypoint; the passive path
constructs no `PluginHost` and loads no module code. Passive: `--help`, group/command `--help`,
`module list|show|audit|schema|grants`, `library list|show`, `cache status`, default `status`,
completion script generation and fresh-snapshot `completion complete -- <line>`. `rl status
--refresh` / `rl library list|show --refresh` republish snapshots; missing/stale report
`unknown`/`stale` and never start a provider. Help uses the packaged seed only without profile
catalog state; with state it reads a compatible snapshot (schema/build/scope/trust mode/catalog
generation/mutation revision), falls through to active composition if incompatible, renders
minimal built-in root help if missing/corrupt; root/dynamic-root help falls through when the stored
surface has dynamic roots. Library renders from its profile snapshot, reporting `unknown` until one exists.

### Guest modules, grants and process consent

Placement (`modules.placement`/`RL_MODULE_PLACEMENT`), grants, unsandboxed semantics and supported
guest contributions are owned by [`security.md`](security.md). CLI:

```bash
rl module unsandboxed plan example-game
rl module unsandboxed grant example-game --plan-hash <hash> --yes
rl module unsandboxed revoke example-game --yes
rl module grants ./Acme.Game
rl module grants --schema [--output sandbox.grants.schema.json]
rl settings set modules.placement <value>
rl settings get modules.placement
```

`rl module grants` is passive/read-only and reports declared grant summaries (`credential <name> ->
http via <origins>`). `usage: http` requires `header`, manifest-declared secret-looking `setting`
and optional `prefix`; launch/tool remain accepted declarations. Every non-empty declaration is
fingerprinted with verified snapshot/grants/resolved roots; interactive sessions approve that exact
fingerprint into `$XDG_DATA_HOME/rook/sandbox/grant-approvals.json` (mode `0600`). Non-interactive/
daemon runs fail `sandbox.grant-consent-required`; decline `sandbox.grant-denied`; any change needs
new approval. No `rl module grant approve|revoke`: remove the module entry (or file) and restart;
removing the module ends its use.

Guest profile requires kernel ≥5.13, Landlock ABI ≥4, seccomp, compatible user namespaces/AppArmor
and a delegated cgroup v2 parent exposing `cpu`/`memory`/`pids`. Plain shell may refuse
`sandbox.unavailable cgroup_controllers_missing cpu`; use a delegated service such as
`systemd-run --user --wait --pipe --collect --property=Delegate=yes
--property=DelegateSubgroup=supervisor -- ./scripts/check-sandbox-command-mode.sh --no-build`.
Keep `native/rook-sandbox`, `sandbox/worker/Re.Sandbox.Worker`,
`sandbox/module-worker/Re.Sandbox.ModuleWorker` and the shared sandbox runtime
(`sandbox/host/fxr/<version>/libhostfxr.so`, `sandbox/shared/Microsoft.NETCore.App/<version>/`)
beside `rl`; workers resolve it via `DOTNET_ROOT=<release-root>/sandbox`. Guest
path/launch/process authority is per-dispatch consent from parsed CLI values
(`ParamEffect.Process` flags present; file/dir controls grant exact-path read, write only with
`Write`/`Delete`; no widening); selected-file CLI paths must be fully qualified. `state`/`cache`
grants are bounded (1 GiB each) and checked before/after dispatch only; guest store provides
atomic `IStore`/`IStoreAtomic`; pre-release data/old
in-process SQLite are not migrated. Details/unsupported families: [`security.md`](security.md).

Authoring/publication:

```bash
rl module new Acme.Game --template game
rl module new Acme.Plugin --template extension
rl module check Acme.Game --tests --load
rl module pack Acme.Game --key publisher.pem
rl module verify Acme.Game/artifacts/modules/acme-game-1.0.0.tar.gz \
  --trust-key publisher-public.pem --trust-mode pinned
rl module registry check registries/acme --trust-key keys/acme-public.pem
```

`registry check` hashes archives, extracts with the confined archive policy and checks manifest,
host API, entry/dependency ABI, provenance, host-owned assemblies and v6 signature without loading
code. `--allow-unsigned` is for local drafts only, refused by the official release path.

### Registry install proof

`scripts/check-registry-install.sh` creates/packs/signs a module and one-entry child registry with
ephemeral ECDSA P-256 keys, installs under pinned trust into a temp user root, runs the generated
command, checks manifest and `.receipts/<id>.json`, corrupts the package and asserts digest refusal
leaves no module. Runs offline with a temp `HOME`/`XDG` and local `rook-registry` checkout; missing
tools print a named `SKIP`, real failures exit nonzero. `scripts/check-registry-install.sh`,
optionally `RL_BINARY=artifacts/rl-publish/rl RookRegistryRoot=../rook-registry`. Registry
format/signing: [`rook-registry/docs/registry.md`](../../rook-registry/docs/registry.md). Default
index: `https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json` (jsDelivr
mirror, no GitHub REST API); override `--registry <index.json|URL>` or `RL_REGISTRY`. Trust
anchors/rotation: [`install.md`](install.md), [`delivery.md`](delivery.md), [`security.md`](security.md).
Coverage: [`support-matrix.md`](support-matrix.md).

## Content deployment and feeds

A game exposing `IContentDeployment` gets neutral file deployment (platform owns lockfile, plan,
journal, backups, recovery; separate from `content install`/`IContentApply`):

```bash
rl content status --instance main
rl content conflicts --instance main --json
rl content diff --instance main --method copy
rl content deploy --instance main --plan-hash <hash> --yes
rl content verify --instance main --json
rl content ingest --instance main --all-modified --all-untracked --yes
rl content purge --instance main --yes
```

`diff` is the read-only plan; `conflicts` adds conflicts (kind, entry ids, winner); `deploy` needs
`--yes` and reviewed `--plan-hash`; `verify` deep-hashes and reports drift but succeeds; `ingest`
records modified/untracked files as external bytes in ownership records (later plans preserve);
`purge` removes only owned files, restores backups, keeps edited files in backup. No downloads or
game names in core.

Download queue: `rl content download enqueue <url> --destination <path> --sha256 <hex>`, `list`,
`run <id> --yes`, `pause|resume|cancel <id>`. Enqueue requires digest and records intent; `run`
verifies via `ContentFetcher` and resumes a verified `.part`; transfers are not preempted
cross-process—pause/cancel finalize when transfer ends.

Archive/FOMOD: `rl content archive plan|apply <archive> --root DIR --map Data=mods [--choice
key=value] [--plan-hash HASH --yes]`; `--map` maps archive prefix to target; zip/tar/tar.gz/7z share
entry/total/link limits (RAR refused at header). `rl content archive fomod <archive> --choice
Variant=A --game-version 1.20 --json` and `fomod-apply ... --plan-hash <hash> --yes` parse
`fomod/ModuleConfig.xml`, evaluate flag/version deps and list exact files; file deps need an
installed-file inventory and stay unresolved if missing/unknown. Apply verifies plan hash, extracts
only selected sources and writes with copy semantics/backups.

Collections: `rl content collection plan collection.json [--choice optional.mod=yes] --json` and
`apply collection.json --game eco:example --instance main --yes`. Plan selects optional entries,
orders phases, checks deps/conflicts/targets; apply writes each non-empty phase through
`IContentGame`/`IContentApply` with cumulative selection; patches are plan evidence only.

Game-pack feeds: `rl feed install --from <https-dir|local-dir> [--yes]`. Source holds `index.json`,
detached `index.sig` and named pack documents under product data; host verifies exact index bytes
with pack admission, checks digests/revocation, stages and atomically replaces
`<data>/recipe-packs`. Without `--yes` it fetches/verifies but writes nothing. Refused
signature/digest/name/unavailable revocation keeps previous feed; runtime reads new feed at next start.
