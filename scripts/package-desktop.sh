#!/usr/bin/env bash
# Build a self-contained Linux desktop directory and archive. The package
# carries the Flutter bundle and the same game-free rl core and platform modules
# the CLI ships. Game modules are installed separately into the shared
# user-modules root.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${RL_DESKTOP_VERSION:-$(sed -n 's/^version:[[:space:]]*\([^+]*\).*/\1/p' "$root/apps/desktop/pubspec.yaml" | head -1)}"
[ -n "$version" ] || { printf 'Could not read the desktop version.\n' >&2; exit 1; }
name="rook-desktop-linux-x64"
out="$root/artifacts/$name"
archive="$root/artifacts/$name.tar.gz"

[ -x "$root/artifacts/rl-publish/rl" ] || {
  printf 'Publish the core first: ./gate.sh\n' >&2
  exit 1
}

printf 'Building the desktop bundle (release)...\n'
(cd "$root/apps/desktop" && flutter build linux --release \
  --build-name "$version" \
  --dart-define=RL_APP_VERSION="$version" \
  --dart-define=RL_REQUIRE_DAEMON=true)

rm -rf "$out" "$archive"
mkdir -p "$out"
cp -a "$root/artifacts/rl-publish/." "$out/"
cp -a "$root/apps/desktop/build/linux/x64/release/bundle/." "$out/"
install -Dm644 "$root/apps/desktop/linux/dev.rookstudio.Rook.desktop" \
  "$out/rook.desktop"
install -Dm644 "$root/apps/desktop/linux/rook.svg" "$out/rook.svg"
printf '%s\n' "$version" >"$out/VERSION"
install -Dm755 "$root/scripts/install-desktop.sh" "$out/install-desktop.sh"

cat >"$out/run.sh" <<'RUN'
#!/usr/bin/env bash
set -euo pipefail
dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# An in-app update is staged beside the live tree. Swap it before any Flutter asset is loaded;
# a running shell is never renamed underneath its own file mappings.
if [ -d "$dir.pending" ] && [ -f "$dir.pending/VERSION" ] && [ -x "$dir.pending/run.sh" ]; then
  rm -rf "$dir.previous"
  mv "$dir" "$dir.previous" || exit 1
  if ! mv "$dir.pending" "$dir"; then
    mv "$dir.previous" "$dir" || true
    printf 'could not activate the staged Rook desktop bundle\n' >&2
    exit 1
  fi
  exec "$dir/run.sh" "$@"
fi
exec "$dir/rook_desktop" "$@"
RUN
chmod +x "$out/run.sh"

cat >"$out/README.txt" <<'TXT'
Rook desktop (Linux x64)

Run ./run.sh, or install the user-level entry with:
  ./install-desktop.sh .

Run opens the desktop window. The package contains its own rl core and
platform modules; no system .NET runtime or separate rl installation is
required. Games are separate packages: install one from the Modules page or
with `rl module install <package>`.

Accounts, instances, mods and game files live in the normal XDG product
directories, shared with the CLI. User-installed game modules live in
$XDG_DATA_HOME/rook/user-modules and survive a launcher upgrade.
TXT

tar -C "$root/artifacts" -czf "$archive" "$name"
printf 'Package: %s\nArchive: %s\n' "$out" "$archive"

# A rebuilt archive invalidates release checksums beside it. Refresh the list when this directory
# already carries one; the gate signs afterwards, and standalone use simply leaves it unsigned.
if [ -f "$root/artifacts/SHA256SUMS" ]; then
  "$root/scripts/release-checksums.sh" "$root/artifacts"
fi
