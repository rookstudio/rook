# Shared game profiles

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
from the declared command catalog and typed payloads.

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
rl share preview CODE_OR_FILE_OR_FOLDER_OR_URL
rl share import CODE_OR_FILE_OR_FOLDER_OR_URL [--name NAME] [--follow]
                       [--allow-sources all] [--yes] [--force]
                       [--allow-user-data] [--replace] [--only IDS] [--skip IDS]
rl share update PROFILE [--check] [--force]
rl share sync [PROFILE] [--check] [--force]
rl share refresh PROFILE
rl share publish PROFILE --to FILE_OR_FOLDER
rl share remove PROFILE --yes
```

A complete owner path:

```bash
rl share targets
# the first argument is the target id printed by `rl share targets`, not a display name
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
# after that, any of these keeps the build current
rl share sync
```

After a local mod change, the owner refreshes and republishes:

```bash
rl share refresh "Friday Coop"
rl share publish "Friday Coop" --to "$HOME/Sync/rl-profiles"
```

`rl share refresh` captures the local target again and increments the revision. `publish` writes
that revision atomically; a follower's next `sync` applies it.


### Content manifest and per-file review

Schema 2 adds an optional content manifest to the same `RLSHARE1` document. The manifest lists the
exact files or content entries the adapter captured, with a stable id, hash, size and whether the
entry is required. The platform does not parse a game archive: the game adapter supplies the
manifest and remains the only component that understands it. Schema 1 documents still decode; a
schema 1 document with a manifest is refused.

`rl share preview` prints the manifest rows as `add`, `update`, `remove` or `keep`. A one-shot
import can select entries explicitly:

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

### Check exits

`rl share update PROFILE --check` and `rl share sync --check` share one rule: exit 0 when the
check completed, with the outcome (`current`, `update-available`, `local-changes`, `feed-older`,
`revision-conflict`, `pinned`) in the status fields and typed payload. Exit 1 is reserved for a
real failure: the feed could not be reached or read, it did not contain a valid code, or it served
a different profile. A CI job can therefore poll for the outcome without treating every drift as
an error.

## Update policy and safety

- **pinned** is the default for a one-shot code. The exact revision is reproduced once and never
  polled.
- **track** is set by `--follow` from a file, folder or URL. The follow records the consent flags
  in force, so `rl share sync` does not re-ask on every run. A one-shot code cannot be followed;
  without a feed there is nothing to poll, and the command says so instead of pretending.
- **Local edits stop an automatic update.** Each adapter computes a fingerprint of its managed
  state at apply time. If the local target changed before a newer revision arrives, `sync` reports
  `local-changes` and leaves the current generation active. `--force` (or following with `--force`)
  is the explicit override.
- **A failed apply keeps the previous generation.** The adapter materializes into a new local
  target where its game allows one; the durable record only moves after the adapter reports
  success. A feed read failure is reported per profile and does not blank other results.
- **A feed cannot silently change identity.** A feed serving a different profile id than the
  record is refused as invalid. A reused revision number with different content is a conflict; a
  lower revision is reported as `feed-older` and is not applied unless `--force`.
- **Consent is explicit and coarse.** `--yes` covers local writes; `--allow-sources all` covers
  every source prefix the profile declares, which `preview` lists with its purpose. The game
  adapter still uses its own bounded installer and its own source declarations; the share consent
  does not widen what the ecosystem can reach.
- **No credentials travel.** Adapters strip sessions, tokens and machine paths at capture time.
  The core has no secret field.

## What each adapter contributes

| Game | Targets | Content | User files |
|---|---|---|---|
| Minecraft | named instances | game version, loader and an embedded `.mrpack` generation; overrides travel in the pack | only what the pack's overrides already carry |
| Valheim | BepInEx profiles | exact Thunderstore package versions and enabled state | `BepInEx/config` files with `--include-user-files`, capped |
| RimWorld | saved load-order profiles | ordered `ActiveMods` and game version | none; mods must already be installed and missing ids are reported |
| Terraria | the `enabled` mod set | Workshop ids, names, versions and enabled state | none |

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
switch to it; the previous target is then the rollback. Adapters must never read a credential into
the payload, and must confine attachment paths under their own target root.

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
picker for capture, a code preview with sources and byte counts, one-click copy, join, update and
publish. It runs `rl share sync --check` when it opens for a read-only status, and the explicit
"Sync now" action applies what the recorded consent allows. The desktop's `rookd` daemon also
runs a tracked-profile check every fifteen minutes, so a followed build stays current while the
launcher is running; a one-shot CLI process schedules nothing.
