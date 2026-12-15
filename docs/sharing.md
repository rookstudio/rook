# Shared game profiles

Status: current · Owner: rook · Read next: [game-module.md](game-module.md)

Shared game profiles are the launcher's game-neutral answer to a modpack code: one player captures
a local instance, profile or load order, sends a compact code, and another launcher reproduces the
same build through that game's own installer. The core owns identity, revisions, transfer, consent
and durable follow state; a game module owns what its build means.

Nothing in this feature names a game. A game opts in by implementing `IShareGame` from
`Re.Product.Sharing` and adding it in `Register`:

```csharp
builder.AddShareGame(new AcmeShareGame(/* the module's own services */));
```

The rest of the surface appears automatically under `rl share`, and the desktop shell renders it
from the declared command catalog and typed payloads. The official sharing module and every
official adapter declare `contributes.commandRoots: ["share"]`, so `rl share` composes only the
sharing path and its declared dependencies; a third-party adapter must declare `share` in its
manifest too.

## Transfer without a launcher server

There are three forms of the same document:

| Form | Use | Size |
|---|---|---|
| Share code | paste into chat, a ticket or a forum | up to 48 MiB of code text; typical modpack codes are kilobytes |
| `.rlshare` file | send as a file when a code is too long | same content |
| Feed | a file, folder or `http(s)` URL the owner republishes | one code line, always the newest revision |

A code is:

```text
RLSHARE1:<base64url(gzip(canonical JSON))>
```

It is self-contained and immutable. It carries the profile identity, name, author, description,
game id, a game-owned payload, attachments, declared source prefixes and a SHA-256 revision id. The
revision id covers the canonical document and every attachment digest, and is re-derived on every
decode; a truncated, edited or partially copied code is refused before any adapter sees it. The
game payload is opaque to the core, so a future game format is a new `ShareGamePayload.Kind`, not a
core change.

A feed is just a file that contains the newest code. `rl share publish NAME --to PATH` writes it
atomically as `<profile-name>.rlshare`. The folder can be synced by Syncthing, Dropbox, Nextcloud,
a network share, or served read-only by any static web host. The launcher never runs a server and
never asks for an account. A follower imports the folder or URL with `--follow`; subsequent
`rl share sync` runs read that same location.

## Commands

```text
rl share targets
rl share create TARGET [--game GAME] [--name NAME] [--description TEXT] [--author NAME]
                        [--include-user-files]
rl share list
rl share show PROFILE
rl share code PROFILE [--out FILE|-]
rl share preview CODE_OR_FILE_OR_FOLDER_OR_URL [--replace]
rl share import CODE_OR_FILE_OR_FOLDER_OR_URL [--name NAME] [--follow] [--auto-apply]
                       [--allow-sources PREFIX[,PREFIX]|all] [--yes] [--force]
                       [--expect-plan ID] [--expect-revision ID]
                       [--allow-user-data] [--replace] [--only IDS] [--skip IDS]
rl share update PROFILE [--check] [--force]
rl share sync [PROFILE] [--check] [--force]
rl share policy PROFILE [--auto-apply|--no-auto-apply]
rl share rollback PROFILE [--revision N] [--yes] [--force]
rl share refresh PROFILE
rl share publish PROFILE --to FILE_OR_FOLDER
rl share remove PROFILE --yes
```

A complete owner path:

```bash
rl targets list --game eco:example
# the first argument is the target id printed by `rl targets list`, not a display name
rl share create my-instance --game eco:minecraft --name "Friday Coop"
rl share code "Friday Coop" --out FridayCoop.rlshare
# send the file, or publish it where friends can read it
rl share publish "Friday Coop" --to "$HOME/Sync/rl-profiles"
```

The destination is the `--to` option; it is not a second positional argument. Omit it and the
command refuses instead of guessing a path.

A friend:

```bash
rl share preview FridayCoop.rlshare
rl share import FridayCoop.rlshare --yes --allow-sources all --follow
# after that, check or apply explicitly
rl share update "Friday Coop" --check
rl share update "Friday Coop"
# opt in if the background timer should apply newer revisions without asking
rl share policy "Friday Coop" --auto-apply
```

After a local mod change, the owner refreshes and republishes:

```bash
rl share refresh "Friday Coop"
rl share publish "Friday Coop" --to "$HOME/Sync/rl-profiles"
```

`rl share refresh` captures the local target again and increments the revision. `publish` writes
the current target atomically: if its adapter fingerprint changed since the last capture, publish
refreshes first and writes the new revision, so a stale saved revision is never sent. A follower's
next manual `sync` or explicit `update` applies it; the background timer only checks unless
auto-apply is on for that profile.


### Content manifest and per-file review

Schema 2 adds an optional content manifest to the same `RLSHARE1` document. The manifest lists the
exact files or content entries the adapter captured, with a stable id, hash, size and whether the
entry is required. The platform does not parse a game archive: the game adapter supplies the
manifest and remains the only component that understands it. This build writes and accepts schema 2
only; a schema 1 document is refused.

`rl share preview` prints the manifest rows as `add`, `update`, `remove` or `keep`. The desktop
renders every row with a required lock, its change kind, version, size and trust mark; clearing an
optional row re-previews with `--skip` so the plan id binds the exact selection. A one-shot import
can select entries explicitly from the CLI too:

```bash
rl share preview Coop.rlshare
rl share import Coop.rlshare --yes --allow-sources all --only mods/sodium.jar,mods/iris.jar
rl share import Coop.rlshare --yes --allow-sources all --skip mods/old.jar
```

`--only` and `--skip` are mutually exclusive, are validated against the manifest before the game
adapter runs, and are retained on a followed record so later `rl share sync` runs use the same
selection. A profile without a manifest refuses both flags rather than silently applying
everything.

### Code output

`rl share code PROFILE` prints a panel on a terminal. When stdout is redirected, or when
`--out -` is given explicitly, stdout carries only the bare code and one newline; the profile,
game, revision and next-step metadata move to stderr. Nothing wraps, quotes or prefixes the code,
so `rl share code Coop > Coop.rlshare` and `rl share code Coop --out - | pbcopy` both work.
`--out FILE` still writes the file instead. `--json` keeps the machine envelope and its payload;
it never mixes the bare line into stdout.

### Preview and import identity

`rl share preview` returns an opaque plan id derived from the decoded revision, the existing local
target, the adapter's preview, the `--replace` choice and the exact `--only`/`--skip` selection. An
import can require it with `--expect-plan`; `--expect-revision` binds only the document hash. A feed that changed between
preview and import, or a local target whose plan changed, is refused as `share.plan-changed` before
any adapter write. The desktop passes the plan id from its preview automatically. Preview remains
read-only: it does not reserve a target or lock the feed.

### Check exits

`rl share update PROFILE --check` and `rl share sync --check` share one rule: exit 0 when the
check completed, with the outcome (`current`, `update-available`, `local-changes`,
`consent-required`, `feed-older`, `revision-conflict`, `pinned`) in the status fields and typed
payload. Exit 1 is reserved for a real failure: the feed could not be reached or read, it did not
contain a valid code, or it served a different profile. A CI job can therefore poll for the
outcome without treating every drift as an error.

## Update policy and safety

- **pinned** is the default for a one-shot code. The exact revision is reproduced once and never
  polled.
- **track** is set by `--follow` from a file, folder or URL. The follow records the exact source
  prefixes granted at import time, so `rl share sync` does not re-ask for those hosts. A later
  revision that declares a new prefix reports `consent-required` instead of inheriting the old
  grant. A one-shot code cannot be followed; without a feed there is nothing to poll, and the
  command says so instead of pretending.
- **Auto-apply is off by default.** `--follow` makes the launcher check the feed; it does not make
  it write a newer revision. `rl share import ... --follow --auto-apply` or
  `rl share policy PROFILE --auto-apply` opts one profile in. The background timer only applies
  profiles with that flag; every other tracked profile is reported as `check-only`. A manual
  `rl share update` or `rl share sync` applies regardless, because a person asked for it.
  `rl share policy PROFILE --no-auto-apply` turns the permission off again.
- **Publish is current.** `rl share publish` compares the owned target's adapter fingerprint with
  the last capture. If it changed, publish captures and increments the revision before writing;
  the panel says `Refreshed: yes`. This removes the old failure where Publish announced success
  while followers received the previous build. It does not create a new revision when nothing
  changed.
- **Rollback is local and explicit.** `rl share rollback PROFILE --yes` restores the previous
  distinct applied generation from a stored snapshot; `--revision N` names one. It reads no feed,
  requires the adapter preview to succeed, and turns auto-apply off so the next background check
  cannot immediately undo it. Only generations applied by this build carry a snapshot; an older
  record reports `share.rollback-unavailable` instead of guessing.
- **Local edits stop an automatic update.** Each adapter computes a fingerprint of its managed
  state at apply time. If the local target changed before a newer revision arrives, `sync` reports
  `local-changes` and leaves the current generation active. `--force` overrides this for that one
  run only; it is never stored on the record or inherited by a later sync.
- **A failed apply keeps the previous generation.** For a first import the adapter may publish a
  `ShareStagePlan`; the platform creates that fresh target through the game's target lifecycle,
  passes its id to the adapter, and deletes it when the adapter refuses or any later step fails.
  A successful apply keeps the staged target and records its platform kind. Before a write to an
  existing target, the platform takes a checkpoint from the target's declared backup sets and
  records its id on the applied generation. A failed adapter write, cancellation, or post-apply
  fingerprint or record-store failure restores that checkpoint and removes a staged target; cleanup
  uses a live token rather than the canceled one. Checkpoints dropped by history trimming or
  `share remove` are reclaimed only after the record store commits. A target that changes shared
  state but declares no checkpoint is refused. The checkpoint is platform-owned and game-neutral;
  the game only supplies `IBackupGame` sets. `rl content install` uses the same checkpoint service
  around a content target that declares `Backup`.
- **A feed read failure is reported per profile and does not blank other results.** Feed reads
  use the redirect-safe client: at most three redirects, only `http`/`https`, a 30-second deadline
  and the existing body cap. A redirect to a file or another scheme is refused before it is read.
- **Required manifest entries cannot be omitted.** `--skip` refuses a required entry and `--only`
  refuses a selection that leaves one out. The adapter still owns what "required" means; the core
  rejects a selection that contradicts the declared manifest.
- **Removing a record reclaims its bytes.** `share remove` deletes the durable record, scans every
  remaining current and historical document, removes only blob files no record references, and
  deletes checkpoint snapshots referenced by the removed record. The local game target is still
  untouched.
- **A feed cannot silently change identity.** A feed serving a different profile id than the
  record is refused as invalid. A feed that switches to another game id or moves the local target
  to another platform target kind (`instance`, `profile`, `global`) is refused as
  `share.feed-identity-changed`; the planner never applies it to the followed target. A reused
  revision number with different content is a conflict; a lower revision is reported as
  `feed-older` and is not applied by sync. An explicit `rl share import --force` is the separate
  downgrade path for a new revision, not for a new identity.
- **Consent is explicit and prefix-scoped.** `--yes` covers local writes; `--allow-sources`
  accepts the exact prefixes `preview` printed (or the explicit broad shortcut `all`). A prefix the
  document does not declare is refused rather than granted, and a prefix added by a later revision
  needs a new grant. Re-importing a followed record from a different feed resets the inherited
  auto-apply, user-data and replace consent and source-prefix grants unless they are granted again.
  The game adapter still uses its own bounded installer and its own source declarations; the share
  consent does not widen what the ecosystem can reach.
- **No credentials travel.** Adapters strip sessions, tokens and machine paths at capture time.
  The core has no secret field.

## What each adapter contributes

| Game | Targets | Content | User files |
|---|---|---|---|
| Minecraft | named instances | game version, loader and an embedded `.mrpack` generation with a content manifest and per-file rows; overrides travel in the pack | only what the pack's overrides already carry |
| Hytale | named instances | catalog mods with an exact manifest and per-file preview; local file-only mods warn and stay local | none |
| RimWorld | saved load-order profiles | ordered `ActiveMods`, game version, an optional exact manifest and per-file rows | none; mods must already be installed and missing ids are reported |
| Terraria | the `install` state | Workshop ids, names, versions, enabled state, an optional exact manifest and per-file rows | none |
| Space Station 14 | the server profile | favorites and user hubs (local official hubs are preserved on `--replace`); game-owned server-state payload with no content manifest | none |
| Recipes profiles | recipe profiles | exact packages, load order and config attachments with a content manifest and per-file rows | optional config files under the pack's config roots (requires user-data consent) |

A game that has no adapter still works normally; it simply has no `rl share` target. Removing the
game module removes its adapter, and the core's sharing module keeps working for every other game.

## Adapter contract

`IShareGame` has five operations:

- `ListTargetsAsync` - local, exportable targets only.
- `CaptureAsync` - read one target into a payload, attachments and declared sources.
- `PreviewAsync` - inspect an import with no network and no writes.
- `ApplyAsync` - materialize and activate one generation, honouring `AllowNetwork`, `AllowWrite`,
  `AllowUserData`, `Replace` and `Force`.
- `FingerprintAsync` - hash managed desired state so the core can detect local edits.

An adapter should reuse the game's existing install/mod/profile machinery, not grow a second
installer. A generation that cannot be made atomic should materialize a new instance/profile and
switch to it; the previous target is then the rollback. `SharePreview.Stage` is that recipe when a
first import needs a fresh target: the platform owns creation and cleanup, the adapter names the
target kind and the game-owned options. Adapters must never read a credential into
the payload, and must confine attachment paths under their own target root.

Rollback is a normal `ApplyAsync` of the stored document, not a separate adapter operation. The
core stores the document snapshot and supplies the old generation; the adapter's preview must
refuse if it cannot remove newer files or otherwise restore that generation cleanly.

## Storage and limits

Durable records live in the product SQLite component `re.sharing/profile`. Attachment bytes live
under `<data>/sharing/blobs/<sha256>.blob`; the record stores only path, digest and size, so a list
read does not deserialize base64 and duplicate configs share one blob.

- maximum code text: 48 MiB
- maximum expanded document: 32 MiB
- maximum single attachment: 16 MiB
- maximum attachment total: 24 MiB
- canonical attachment paths only: relative, `/`-separated, no `..`, no drive or absolute prefix
- every digest is rechecked on encode and decode

These are deliberately generous for configs and small user data, not for worlds. A world or a large
custom asset pack belongs in the game's own distribution, not in a share code.

## Desktop shell

The Sharing page is generated from the same commands the terminal uses: a profile list, a target
picker for capture, a code preview with sources and byte counts, one-click copy, join, check,
rollback and publish. It decodes every command through the generated `LauncherShare*` models and
shows contract errors in the page rather than crashing. Join exposes separate Follow and
Auto-apply switches; `--auto-apply` is only passed when Follow is enabled, and both reset on each
new preview, because auto-apply without follow has nothing to poll. It runs `rl share sync --check`
when it opens for a read-only status; a failed feed check stays visible in the Feed check card
until the next successful check. "Check for updates" asks before applying a newer revision; "Sync
now" is the explicit manual apply for every tracked profile. The desktop's `rookd` daemon runs a
tracked-profile check every fifteen minutes, but applies only profiles whose auto-apply switch is
on; a one-shot CLI process schedules nothing.
