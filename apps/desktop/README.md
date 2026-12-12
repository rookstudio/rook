# Rook desktop

Flutter desktop shell for the rook v1 wire package (protocol version 1). It talks to the local gRPC
daemon, which adapts the real `rl` core: overview, offline account creation,
instance creation, install plans, downloads, cancellation and supervised launch
all come from the same durable state as the CLI. An in-process fake remains for
tests and for a development launch; a packaged build requires the bundled daemon and never
silently falls back.

The visual language follows ReClash: a near-black surface ladder, mint accent,
large soft cards and a sidebar-first desktop layout. The UI is built on
[`prism_ui`](https://github.com/Hoxiee/prism_ui), included as a git submodule at
`plugins/prism_ui` on the `dev` branch.

## Run

From the repository root, one command builds/starts both pieces and opens the
release window on Linux:

```bash
scripts/desktop.sh
```

On Windows, use the PowerShell equivalent after building `rl` and `rookd`:

```powershell
scripts\desktop.ps1
```

For development:

```bash
git submodule update --init --recursive
flutter pub get
flutter run -d linux
```

The app tries loopback gRPC at `127.0.0.1:47654` first. Set `ROOKD_PORT` to
use an isolated edge, or start the daemon from the repository root with:

```bash
cargo run --manifest-path daemon/Cargo.toml
```

On every start the daemon writes a per-run token to the first of
`$RL_PROFILE/run/rook/daemon.token`, `ROOKD_TOKEN_FILE`,
`$XDG_RUNTIME_DIR/rook/daemon.token`, `$XDG_STATE_HOME/rook/daemon.token`,
`$HOME/.local/state/rook/daemon.token`, or on Windows
`%LOCALAPPDATA%\rook\daemon.token`, with `rookd.pid` beside it. Every client RPC must send it in the `x-rook-token`
metadata header; this client reads the same search order and reports
`DAEMON_TOKEN_MISSING` when it finds no readable file. Start the daemon before
the app, or set `ROOKD_TOKEN_FILE` for both when the runtime directory
differs. A token from a previous daemon run is invalid.

If nothing is listening, it falls back to `FakeLauncherGateway`. Force the fake
with `--dart-define=RL_BACKEND=fake`; otherwise the app tries gRPC first. The top
bar and Settings report which backend is actually driving the screen.

On a fresh profile Home points at Accounts for an offline player or a provider
sign-in. Each installed game then has its own workspace: the CLI's declarations
supply create/install/play/configure or any other module command as forms, and a
long command streams progress and logs into the operation dock. The shell does
not know a game's name or command root in advance. The Stats page reads
`rl stats summary` and renders the local play-time ledger the launch boundary
records for every module; game cards also show total time and last played.

A game workspace whose module exposes a content profile also renders a mod
table above the generated commands: one card per instance with the rows the
module reports, a drag handle for the active load order, an enable switch, a
sort action when the game owns a sort, and the conflicts and warnings the game
reports for the installed set. Every action goes back through
`rl content enable|disable|order|sort --yes`, and the page takes the profile the
command returns, so the table never guesses the new state. Add mod searches the
module's own catalog through `rl content search` and starts
`rl content install --yes --allow-download` on the streamed operation path,
because an install is declared long-running. A game without an edit capability
renders read-only rows; a game without content capability renders no section.

The optional local-library module adds a richer collection to Library. The page
runs its declared `library list` and `library status` commands, then renders a
searchable grid/list with favorites, hidden entries, playtime, runner/prefix
facts and recipe actions. Add/import/install/edit buttons are generated from the
same command catalog as every other module; the desktop does not hard-code a
game recipe. Large collections render 60 entries per page and load more on
request instead of mounting an unbounded grid. Without that module the existing
module-card library remains.

## Verify

```bash
flutter analyze
flutter test
flutter build linux --release
```

## Protocol

The source of truth is `../../protocol/rook/v1/launcher.proto`. Generated
Dart messages live under `lib/src/protocol`. Regenerate with:

```bash
dart pub global activate protoc_plugin
./tool/generate_protocol.sh
```

The screen talks to `LauncherGateway`. `GrpcLauncherGateway` is the real
transport; `FakeLauncherGateway` remains the deterministic test double and the
fallback when no daemon is listening. The gRPC stubs are generated with
`--dart_out=grpc:` by `tool/generate_protocol.sh`.

`RunCommand` runs one product command and returns its flat fields, typed payload
JSON and the whole `data` object. `StartCommand` does the same while streaming
standard error and structured progress as events; device-code sign-in, repairs,
pack imports, Java installs and game setup use it. This is what keeps the GUI at
parity with the CLI without reimplementing product rules in Dart.

`rl commands` is the module-neutral discovery seam. The shell reads every
declared command with its path, summary, examples and parameter declarations,
then draws one game workspace per installed module from `rl overview`. Production
UI code does not branch on game names; the test/fake backend seeds demos with
Minecraft, Sunrise and Terraria so that neutrality is exercised. Discover reads
the published official registry by default, or a configured local/community index;
a registry offer installs through the same module command path as a local package.

## First-run path

1. Start `rookd` (above).
2. Run the app; the badge reads `GRPC DAEMON`.
3. Discover: review the published signed registry (or pass a local/community
   index), then install only the games and optional modules you want. Modules → Install package remains available for
   a third-party archive or directory. The base launcher contains no game module.
4. Accounts: create an offline player or start a provider device-code sign-in.
5. Open a game module card. Its workspace shows readiness, instances, account
   binding and every command the module declares.
6. Run `create`, `install`/`setup`, `play` or any other module command through
   the generated form. Commands that need consent expose their
   `--allow-sources`/`--allow-launch` options like the CLI; long commands stream
   progress and logs into the operation dock and Activity.
7. Accounts binds one account per game consumer; the workspace shows which
   account the selected module resolves.
8. Tools runs doctor, manages the operation daemon and exposes the raw runner
   for low-level diagnostics such as `plan`, `plugin`, `journal`, `kernel`,
   `present`, `contain`, `kinds`, `completion` and `attach`.

## Layout

- `lib/src/ui/launcher_shell.dart` — sidebar/dock shell, top bar, install and launch consent entry points.
- `lib/src/ui/home_page.dart` — featured game, profile and library summary.
- `lib/src/ui/library_page.dart` — local-library collection plus module-owned game cards.
- `lib/src/ui/local_library_view.dart` — local grid/list, search/filter, detail, playtime and recipe actions.
- `lib/src/domain/library.dart` — tolerant local-library list/status payload models.
- `lib/src/ui/stats_page.dart` — local play-time ledger, totals and per-game sessions.
- `lib/src/ui/activity_page.dart` — live operation progress and retained logs.
- `lib/src/ui/settings_page.dart` — profile, protocol, durable product settings and signed updates.
- `lib/src/domain/payloads.g.dart` — generated typed models for every declared payload contract.
- `lib/src/state/command_data.dart` — typed payload dispatch, schema-version guard and diagnostics helpers.
- `lib/src/ui/accounts_page.dart` — account lifecycle, per-game bindings and sign-in feed.
- `lib/src/ui/game_workspace_page.dart` — the generated per-module launcher: readiness, instances, account binding and command forms.
- `lib/src/ui/command_form.dart` — draws a form from a command declaration and runs it.
- `lib/src/state/command_catalog.dart` — parses `rl commands` and builds argv from a form.
- `test_daemon/daemon_contract_test.dart` — real gRPC/daemon contract, run by `scripts/check-desktop-daemon.sh`.
- `lib/src/ui/tools_page.dart` — doctor, daemon/operations and the raw command runner.
- `lib/src/ui/components.dart` — shared cards, generic module marks and operation widgets.

## Verification

```bash
cd apps/desktop
flutter analyze
flutter test
../../scripts/check-gui-payloads.sh
../../scripts/check-desktop-daemon.sh
```

`check-gui-payloads.sh --write` regenerates the typed models and schema after a payload record
changes. `check-desktop-daemon.sh` starts an isolated core daemon and gRPC edge, then runs the
transport contract against them; it is part of `gate.sh`.

## License

`apps/desktop` is GPL-3.0-only because the GPL-3.0-only `prism_ui` submodule is compiled into the
bundle. The rest of the repository is MPL-2.0, with Apache-2.0 for the module contract package; see
[`../../LICENSING.md`](../../LICENSING.md) and [`LICENSING.md`](LICENSING.md). Replacing `prism_ui`
would allow this directory to move to MPL-2.0.
