Status: current · Owner: rook · Read next: [game-module.md](game-module.md)

# Shared game profiles

Game-neutral answer to a modpack code: capture a local target, send a compact code, and another
launcher reproduces the build through that game's installer. The core owns identity, revisions,
transfer, consent and durable follow state; the game owns payload meaning.

Opt in with `IShareGame` from `Re.Product.Sharing` and `builder.AddShareGame(new AcmeShareGame(...))`
in `Configure`. The rest appears under `rl share` and typed payloads. Official sharing/adapters
declare `contributes.commandRoots: ["share"]` so `rl share` composes only the sharing path and deps;
third-party adapters must declare it too.

## Transfer without a launcher server

| Form | Use | Size |
|---|---|---|
| Share code | paste into chat/ticket/forum | up to 48 MiB; typical modpack codes are KB |
| `.rlshare` file | send when a code is too long | same content |
| Feed | file/folder/`http(s)` URL the owner republishes | one code line, always newest revision |

`RLSHARE1:<base64url(gzip(canonical JSON))>`. Self-contained and immutable: profile identity, name,
author, description, game id, game-owned payload, attachments, declared source prefixes and SHA-256
revision id. Revision id covers canonical document + every attachment digest, re-derived on decode;
truncated/edited/partial codes are refused before adapters see them. Game payload is opaque; a new
format is a new `ShareGamePayload.Kind`, not a core change.

A feed is a file holding the newest code. `rl share publish NAME --to PATH` writes it atomically as
`<profile-name>.rlshare`; sync via Syncthing/Dropbox/Nextcloud/network share or serve read-only from
static hosting. No server or account. Followers import folder/URL with `--follow`; `rl share sync`
reads the same location.

## Commands

```text
rl share targets
rl share create TARGET [--game GAME] [--name NAME] [--description TEXT] [--author NAME] [--include-user-files]
rl share list
rl share show PROFILE
rl share code PROFILE [--out FILE|-]
rl share preview CODE_OR_FILE_OR_FOLDER_OR_URL [--replace]
rl share import SRC [--name NAME] [--follow] [--auto-apply] [--allow-sources PREFIX[,PREFIX]|all]
                       [--yes] [--force] [--expect-plan ID] [--expect-revision ID]
                       [--allow-user-data] [--replace] [--only IDS] [--skip IDS]
rl share update PROFILE [--check] [--force]
rl share sync [PROFILE] [--check] [--force]
rl share policy PROFILE [--auto-apply|--no-auto-apply]
rl share rollback PROFILE [--revision N] [--yes] [--force]
rl share refresh PROFILE
rl share publish PROFILE --to FILE_OR_FOLDER
rl share remove PROFILE --yes
```

Owner flow: `rl targets list --game eco:example` (first arg is target id, not display name);
`rl share create my-instance --game eco:minecraft --name "Friday Coop"`; `rl share code "Friday Coop"
--out FridayCoop.rlshare`; `rl share publish "Friday Coop" --to "$HOME/Sync/rl-profiles"`. `--to` is
an option, not positional; omitting refuses. Follower: `rl share preview FridayCoop.rlshare`;
`rl share import FridayCoop.rlshare --yes --allow-sources all --follow`; `rl share update "Friday
Coop" --check`/`"Friday Coop"`; `rl share policy "Friday Coop" --auto-apply`. After local changes:
`rl share refresh "Friday Coop"` then publish; if adapter fingerprint changed since last capture,
publish refreshes first (`Refreshed: yes`) and never sends a stale revision.

### Content manifest, preview and output

Schema 2 adds an optional content manifest (exact files/entries with stable id, hash, size,
required); platform never parses game archives. This build accepts schema 2 only; schema 1 refused.
`rl share preview` prints rows as `add`/`update`/`remove`/`keep`/`preserve`; the desktop review
renders each row with change kind, version, size and a required lock. Import applies the reviewed
full plan; optional rows are omitted only through the CLI selection, which re-previews so `planId`
binds the exact selection. CLI `--only mods/sodium.jar,mods/iris.jar` / `--skip
mods/old.jar` are mutually exclusive, validated against the manifest before the adapter runs and
retained on followed records. No manifest refuses both flags (`--skip` of a required row and
`--only` that leaves one out are refused).

`rl share code` prints a panel on a terminal; when stdout is redirected or `--out -` is given, only
the bare code + newline goes to stdout and metadata moves to stderr, so `rl share code Coop >
Coop.rlshare` and `rl share code Coop --out - | pbcopy` work. `--out FILE` writes the file; `--json`
keeps the machine envelope without mixing the bare line.

`rl share preview` returns an opaque plan id derived from decoded revision, local target, adapter
preview, `--replace` and exact `--only`/`--skip` selection. Import can require it with
`--expect-plan` (`--expect-revision` binds only document hash). A changed feed/local plan between
preview and import refuses `share.plan-changed` before writes; preview is read-only.

`rl share update|sync --check` exits 0 when the check completes with outcome (`current`,
`update-available`, `local-changes`, `consent-required`, `feed-older`, `revision-conflict`, `pinned`)
in status/payload; exit 1 is a real failure (feed unreachable/unreadable, invalid code, different
profile).

## Desktop sharing

The bundled Sharing view (trusted `Re.Module.Sharing.Desktop` companion, build-time referenced by
the in-tree Desktop from the bundled Sharing module) renders the `sharing.status` route.
When the native view is absent or declines the
snapshot, the host-rendered data surface remains usable (local targets have the `Share via Rook`
form, profiles remain listed, and no private exchange is required). If the connected daemon lacks
the exchange capability, the native view reports it as unavailable instead of inventing data. The
desktop management view shows `Received` and `My shares` scope segments with counts, per-profile
cards, and explicit advanced settings per card. Its existing sidebar link shows the total
shared-profile count as a badge and activity while loading, refreshing or running an explicit
operation. The pending row appears only for explicit page operations (not passive loading,
refresh or review-embedded imports), and empty hints stay steady while loading. Nothing starts or
imports automatically.

**Creating and publishing.** Creation is offered only as **Share via Rook** on a game's Sharing tab
(reachable from the game workspace tab or the Library/Play game menu): one reviewed form names the
profile and optionally includes user-owned config files (off). It captures a local record and
never publishes. The management view has no create action; its `My shares` empty state opens
Library, while profile rows can open the matching game workspace when a live game item exists.
Owned profiles offer **Copy code** (copies the
self-contained `RLSHARE1` code only after the direct reply succeeds), **Publish to file** (host save
picker suggests `<name>.rlshare`, appends the extension when missing) and **Update** (republishes
to the recorded destination without another picker). Publishing captures the current local target
first when its fingerprint changed, increments the revision and reports that refresh; it writes
atomically through the existing publish path and never invents a hosted feed. If export or capture
fails nothing is copied.

**Receiving.** On `Received`, paste only a code that starts with `RLSHARE1:` or an `http(s)` link,
or choose **Browse file** for a local `.rlshare` file; a pasted file path is refused. The paste
field accepts at most 128 Ki characters and 256 KiB UTF-8: a larger value is refused (never
truncated) with the instruction to save it as a `.rlshare` file and use Browse. A link is read only
through the network-declared feed preview after that effect is reviewed; a code or chosen file is
previewed locally. Preview covers the exact revision and plan id, profile/game/size, warnings,
declared download sources, per-file changes and required locks, plus follow/auto-apply choices for
a file or link (both off by default; auto-apply exists only under Follow and a feed). A one-shot
code cannot be followed. **Include shared configuration files** stays off unless the adapter
declares user-data writes and the person explicitly checks it. Only the import review's **Add
profile** submits, through a host-reviewed plan and explicit consent bound to that exact plan,
revision, sources and effects; cancellation or a stale/changed plan writes nothing and refreshes
the preview. Feed loading, the background timer and opening Sharing never write a profile.

A missing game adapter is not an install grant: preview still names the game and shows a
**Required integrations** box with the provider identifiers it can derive from the manifest or
payload (bounded), stating that adding a profile will not install them, blocks Add profile, and
offers **Manage modules**. Nothing installs from a code or profile. Import failures keep the
previous generation. Received cards distinguish pinned snapshots (no feed) from tracked profiles
and expose **Sync now** only for tracked feeds, an auto-apply toggle only when the target permits it,
and **Keep my extra mods** only when the adapter declares safe preservation (below). Removing a
record deletes only the shared record and unreferenced blobs; the local game target is untouched.

**Private exchange and desktop limits.** The native view uses only the surface's declared private
exchange actions over `DesktopSurfaceContext.ExchangeAsync`; it never shells out or calls the
daemon directly. Declared actions are `list`, `preview` and `code` (read-only), `previewFeed`
(`network`), `import` (`network`, `write`), `publish` (`write`), `sync` (`network`, `write`),
`setAutoApply`, `setKeepLocalExtras` and `refresh` (`write`), and `remove` (`delete`). The host plans every effectful action
and requires explicit consent; item actions carry the live profile's opaque item id and
provider-owned write revision, and import also binds the preview plan id, revision id, sources and
choices. The surface snapshot contains no codes, feed URLs, filesystem paths or raw adapter errors;
direct replies are short-lived and only `code` returns a share code. Reply size is bounded by the
exchange transport: a profile whose code is too large to copy through the exchange is refused with
advice to publish a `.rlshare` file, and an oversized preview asks for the file picker instead;
inputs are never silently cut. Desktop feed checks are the explicit **Sync now** action (after host
consent, using the record's stored source/write/user-data/replace consent and stopping on local
changes, new sources or preservation conflicts) or the daemon's tracked-profile timer; opening
Sharing or previewing never applies a revision.

## Update policy and safety

- **pinned** (default one-shot): reproduce exact revision once, never poll. **track** (`--follow` from file/folder/URL): records exact source prefixes granted at import; a later revision declaring a new prefix reports `consent-required`; one-shot code cannot be followed.
- **Auto-apply off by default.** `--follow` checks; `--auto-apply` on import or `rl share policy PROFILE --auto-apply` opts one profile in (`--no-auto-apply` turns off). Background timer applies only opted-in profiles; others report `check-only`. Manual `update`/`sync` always applies.
- **Publish is current:** compares adapter fingerprint with last capture; changed → captures/increments before write; unchanged → no increment.
- **Rollback is local/explicit:** `rl share rollback PROFILE --yes` restores previous distinct applied generation from stored snapshot (`--revision N` selects one); reads no feed, requires adapter preview, turns auto-apply off; older records report `share.rollback-unavailable`.
- **Local edits stop automatic update:** adapters fingerprint managed state at apply; changed target reports `local-changes` and keeps current generation; `--force` overrides for one run only (never stored/inherited).
- **Failed apply keeps previous generation:** first import may return `SharePreview.Stage` (platform creates fresh target, passes id to adapter, deletes on refusal/failure; success records platform kind). Existing-target writes take a platform-owned checkpoint from declared backup sets; failure/cancellation/post-apply mismatch restores it and removes staged targets (live token); checkpoints reclaimed only after record-store commit. A target changing shared state without a checkpoint is refused. `rl content install` uses the same checkpoint service.
- **Feed read failure is per-profile;** redirect-safe client: ≤3 redirects, `http`/`https` only, 30 s deadline, body cap; file/other schemes refused before read.
- **Required manifest entries cannot be omitted:** `--skip` refuses required; `--only` leaving one out refuses.
- **Remove reclaims bytes:** deletes record, scans remaining current/historical documents, removes unreferenced blobs and checkpoints; local game target untouched.
- **Feed cannot change identity:** different profile id refused; switching game id or platform target kind (`instance`/`profile`/`global`) is `share.feed-identity-changed`; reused revision with different content is a conflict; lower revision is `feed-older` (sync does not apply). Explicit `import --force` downgrades a new revision, never a new identity.
- **Consent is explicit and prefix-scoped:** `--yes` covers local writes; `--allow-sources` accepts exact preview prefixes (or `all`); undeclared prefixes refused; later prefixes need new grant; re-import from another feed resets inherited auto-apply/user-data/replace/prefix consent. Adapter keeps its own bounded installer/source declarations.
- **No credentials travel:** adapters strip sessions/tokens/machine paths at capture; core has no secret field.

### Keeping genuine local additions

A followed profile can opt in per profile to **Keep my extra mods**
(`ShareRecord.PreserveLocalAdditions`, off by default; toggled in desktop advanced settings or via
`ShareManager.SetPreserveLocalAdditionsAsync`). Only adapters implementing
`IShareGameLocalAdditions` with `SupportsLocalAdditions = true` may use it. Recipes profiles
(including R.E.P.O. and other pack profiles) declare it; Minecraft and the other current adapters
do not, so enabling it there is refused with `share.preserve-unsupported` and desktop does not
offer the toggle. A different feed resets the opt-in; a same-feed re-import keeps it unless
changed.

Preservation keeps only genuine local extra packages: packages in the local profile that neither
the previously applied generation nor the incoming one manages. Publisher-managed packages and
config attachments remain exact. The update stops with `share.preserve-conflict` (check status
`preserve-conflict`; the previous generation stays active) when a previously managed
package/config was changed, deleted or made unreadable locally, when an extra package collides
with a package or config path the incoming profile owns, or when the local target/profile is
unknown or unreadable. `--force` never bypasses these refusals. Preservation does not relax source
consent, required manifest entries, module availability or preview plan binding: new sources
still need a fresh grant, required entries cannot be skipped, a missing adapter is never installed
from code, and background apply runs only for opted-in auto-apply profiles whose target policy
permits it.

## Adapters, storage and limits

| Game | Targets | Content | User files |
|---|---|---|---|
| Minecraft | named instances | version, loader, embedded `.mrpack` with manifest/per-file rows; overrides in pack | only pack overrides |
| Hytale | named instances | catalog mods with exact manifest/per-file preview; local file-only mods stay local | none |
| RimWorld | saved load-order profiles | ordered `ActiveMods`, version, optional exact manifest/per-file rows | none; mods must be installed; missing ids reported |
| Terraria | `install` state | Workshop ids/names/versions/enabled, optional exact manifest/per-file rows | none |
| Space Station 14 | server profile | favorites/user hubs (local official hubs preserved on `--replace`); server-state payload, no manifest | none |
| Recipes profiles | recipe profiles | exact packages, load order, config attachments with manifest/per-file rows | optional config files under pack config roots (needs user-data consent) |

Games without an adapter have no `rl share` target; removing the module removes its adapter.

`IShareGame`: `ListTargetsAsync`, `CaptureAsync`, `PreviewAsync` (no network/writes), `ApplyAsync`
(honouring `AllowNetwork`, `AllowWrite`, `AllowUserData`, `Replace`, `Force`), `FingerprintAsync`.
Reuse the game's install/mod/profile machinery; atomic generation should be a new instance/profile
(previous target is rollback); `SharePreview.Stage` handles a first import's fresh target; adapters
never read credentials into payloads and confine attachment paths under the target root. Rollback is
a normal `ApplyAsync` of the stored document; preview must refuse if it cannot restore cleanly.

Durable records live in SQLite component `re.sharing/profile`; attachment blobs under
`<data>/sharing/blobs/<sha256>.blob` (record stores path/digest/size; duplicate configs share one
blob). Limits: code text 48 MiB, expanded document 32 MiB, single attachment 16 MiB, total
attachments 24 MiB; canonical relative `/`-separated paths only (no `..`, drive or absolute prefix);
digests rechecked on encode/decode. Generous for configs/small user data, not worlds.

Clients render from these commands and typed `LauncherShare*` payloads: profile list, target picker,
code preview with sources/bytes, copy, join, check, rollback, publish. Join keeps Follow and
Auto-apply separate (`--auto-apply` only passed when Follow is enabled). `rl share sync --check` is
the read-only status read; failed feed checks stay visible until next success. Daemon checks tracked
profiles every 15 minutes and applies only auto-apply profiles; one-shot CLI schedules nothing.
The desktop native view uses the surface's private exchange for the same operations plus explicit
**Keep my extra mods**; link preview carries the network effect, and import, publish, sync and
toggles use the private exchange's effect consent. Host pickers choose local `.rlshare` source and
destination files; pasted text accepts only a code or `http(s)` link, and no local directory is
scanned implicitly. Feed reads are explicit or the daemon's auto-apply timer.
