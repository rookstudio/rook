# Packaging

## CLI and module artifacts

`./gate.sh` produces the game-free base:

- `artifacts/rl-linux-x64.tar.gz`: self-contained `rl` plus `modules/accounts` and
  `modules/sharing`; optional providers and games are separate packages.

Official game packages are built by the sibling
[rook-games](https://github.com/rookstudio/rook-games) repository, not by this gate. Its
`gate.sh` builds each game, runs its tests, creates the module archive under
`games/<id>/artifacts/`, and regenerates the child registry. The launcher gate deliberately does
not install games, so a green launcher result proves the base and never depends on one game being
present.

`scripts/publish-modules.sh` selects bundled modules by the manifest's `kind` and rejects game
modules, so the base archive cannot grow a game by accident. Host-owned platform assemblies,
native Skia/SQLite assets and XML documentation are stripped from every package, so a module
carries only its own code and private libraries. User installs target
`$XDG_DATA_HOME/relauncher/user-modules`, outside the launcher tree.

## Desktop packaging

The Linux x64 package is built and layout-checked by `gate.sh` when Flutter is available; the
Windows and macOS runners remain unexercised. The Flutter
project contains `linux/`, `windows/` and `macos/` runners, but Windows and macOS have not been
built or launched on their native runners here.

`.github/workflows/desktop-packaging.yml` is a manual workflow that builds the Windows and macOS
bundles on their native GitHub runners and uploads them. It is not part of the Linux gate and has
not been run from this workstation; a push to a configured remote is required to execute it.

## Linux x64 (verified)

```bash
cd launcher/apps/desktop
flutter build linux --release
```

The bundle is `build/linux/x64/release/bundle/`; `scripts/desktop.sh` starts it with the local
daemon and the published `rl` modules.

## Windows (not exercised here)

Run on a Windows host with the Visual Studio C++ workload:

```powershell
cd launcher\apps\desktop
flutter config --enable-windows-desktop
flutter build windows --release
```

The expected bundle is `build\windows\x64\runner\Release\`; the daemon and `rl` modules are
separate artifacts and must be placed beside the app according to the deployment layout. Do not
treat a successful Linux build as evidence for Windows path, credential-store or process-boundary
behavior.

## macOS (not exercised here)

Run on a macOS host with Xcode command-line tools:

```bash
cd launcher/apps/desktop
flutter config --enable-macos-desktop
flutter build macos --release
```

The expected bundle is `build/macos/Build/Products/Release/relauncher_desktop.app`. Signing,
notarization and Keychain behavior are untested.

## Known gaps

- The Steam path fixtures cover Windows/macOS/macOS Application Support/Flatpak shapes, but not a
  real client on those platforms.
- Windows/macOS daemon sockets, secret storage, process supervision and single-file `rl` packaging
  have not been exercised.
- The desktop package currently targets Linux x64 only in the repository's automated gate.
