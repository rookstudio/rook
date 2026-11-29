#!/usr/bin/env bash
# Build a self-contained Linux desktop directory and archive. The package
# carries the gRPC daemon, the Flutter bundle and the same game-free rl core and
# platform modules the CLI ships. Game modules are installed separately into
# the shared user-modules root.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${RL_DESKTOP_VERSION:-$(sed -n 's/^version:[[:space:]]*\([^+]*\).*/\1/p' "$root/apps/desktop/pubspec.yaml" | head -1)}"
[ -n "$version" ] || { printf 'Could not read the desktop version.\n' >&2; exit 1; }
name="relauncher-desktop-linux-x64"
out="$root/artifacts/$name"
archive="$root/artifacts/$name.tar.gz"

[ -x "$root/artifacts/rl-publish/rl" ] || {
  printf 'Publish the core first: ./gate.sh\n' >&2
  exit 1
}

printf 'Building relaunchd (release)...\n'
cargo build --release --manifest-path "$root/daemon/Cargo.toml"

printf 'Building the desktop bundle (release)...\n'
(cd "$root/apps/desktop" && flutter build linux --release \
  --build-name "$version" \
  --dart-define=RL_APP_VERSION="$version" \
  --dart-define=RL_REQUIRE_DAEMON=true)

rm -rf "$out" "$archive"
mkdir -p "$out"
cp "$root/daemon/target/release/relaunchd" "$out/"
cp -a "$root/artifacts/rl-publish/." "$out/"
cp -a "$root/apps/desktop/build/linux/x64/release/bundle/." "$out/"
install -Dm644 "$root/apps/desktop/linux/dev.relauncher.ReLauncher.desktop" \
  "$out/relauncher.desktop"
install -Dm644 "$root/apps/desktop/linux/relauncher.svg" "$out/relauncher.svg"
printf '%s\n' "$version" >"$out/VERSION"
install -Dm755 "$root/scripts/install-desktop.sh" "$out/install-desktop.sh"

cat >"$out/run.sh" <<'RUN'
#!/usr/bin/env bash
set -euo pipefail
dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
port="47654"
log="${XDG_STATE_HOME:-$HOME/.local/state}/relauncher/desktop.log"
mkdir -p "$(dirname "$log")"
export RELAUNCH_RL="$dir/rl"
version="$(cat "$dir/VERSION")"
daemon_version="$("$dir/relaunchd" --version | awk '{print $2}')"
if [ "$daemon_version" != "$version" ]; then
  printf 'relaunchd version %s does not match package %s\n' "$daemon_version" "$version" >&2
  exit 1
fi
"$dir/relaunchd" --listen "127.0.0.1:$port" >"$log" 2>&1 &
pid=$!
cleanup() {
  kill "$pid" 2>/dev/null || true
  wait "$pid" 2>/dev/null || true
}
trap cleanup EXIT INT TERM
for _ in $(seq 1 100); do
  if (exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null; then
    break
  fi
  if ! kill -0 "$pid" 2>/dev/null; then
    printf 'relaunchd exited. Log: %s\n' "$log" >&2
    tail -20 "$log" >&2 || true
    exit 1
  fi
  sleep 0.1
done
if ! (exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null; then
  printf 'relaunchd did not open 127.0.0.1:%s. Log: %s\n' "$port" "$log" >&2
  exit 1
fi
"$dir/relauncher_desktop"
RUN
chmod +x "$out/run.sh"

cat >"$out/README.txt" <<'TXT'
Rook desktop (Linux x64)

Run ./run.sh, or install the user-level entry with:
  ./install-desktop.sh .

Run starts the bundled relaunchd, opens the window, and stops the daemon when
the window closes. The package contains its own rl core and platform modules;
no system .NET runtime or separate rl installation is required. Games are
separate packages: install one from the Modules page or with
`rl module install <package>`.

The daemon listens only on loopback. Accounts, instances, mods and game files
live in the normal XDG product directories, shared with the CLI. User-installed
game modules live in $XDG_DATA_HOME/relauncher/user-modules and survive a
launcher upgrade.
TXT

tar -C "$root/artifacts" -czf "$archive" "$name"
printf 'Package: %s\nArchive: %s\n' "$out" "$archive"

# A rebuilt archive invalidates release checksums beside it. Refresh the list when this directory
# already carries one; the gate signs afterwards, and standalone use simply leaves it unsigned.
if [ -f "$root/artifacts/SHA256SUMS" ]; then
  "$root/scripts/release-checksums.sh" "$root/artifacts"
fi
