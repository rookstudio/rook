#!/usr/bin/env bash
# Proves a module change hot-reloads the daemon without replacing its process, and that the next
# command sees the installed module. The package is the external sample; it is built only for this
# check and installed into a throwaway user module root.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BIN="${1:-$ROOT/artifacts/rl-publish/rl}"
[[ -x "$BIN" ]] || { echo "daemon hot reload check: missing $BIN" >&2; exit 1; }
command -v jq >/dev/null || { echo "daemon hot reload check: jq is required" >&2; exit 1; }

TMP="$(mktemp -d)"
PACKAGE="$TMP/package"
export HOME="$TMP/home"
export XDG_DATA_HOME="$TMP/data"
export XDG_CONFIG_HOME="$TMP/config"
export XDG_CACHE_HOME="$TMP/cache"
export XDG_RUNTIME_DIR="$TMP/run"
mkdir -p "$HOME" "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$XDG_CACHE_HOME" "$XDG_RUNTIME_DIR"
chmod 700 "$XDG_RUNTIME_DIR"

cleanup() {
  "$BIN" daemon stop >/dev/null 2>&1 || true
  rm -rf "$TMP"
}
trap cleanup EXIT

dotnet publish "$ROOT/samples/Re.Sample.ExternalModule" \
  --configuration Release --runtime linux-x64 --self-contained false \
  --output "$PACKAGE" --nologo -v:minimal >"$TMP/publish.log" 2>&1 || {
    cat "$TMP/publish.log" >&2
    exit 1
  }
[[ -f "$PACKAGE/module.json" && -f "$PACKAGE/Re.Sample.ExternalModule.dll" ]] || {
  echo "daemon hot reload check: sample package is incomplete" >&2
  exit 1
}

# Stage 3 admits in-process code only from the protected release inventory. Build a throwaway
# release image containing the launcher's base modules plus the sample entry in the protected
# inventory, then remove the pre-staged directory so `module install` is what adds exactly the
# inventoried bytes before the daemon reload.
RELEASE_MODULES="$TMP/release/modules"
mkdir -p "$RELEASE_MODULES"
BASE_MODULES="$(dirname "$BIN")/modules"
[ -d "$BASE_MODULES" ] || { echo "daemon hot reload check: base modules are missing at $BASE_MODULES" >&2; exit 1; }
cp -a "$BASE_MODULES/." "$RELEASE_MODULES/"
cp -a "$PACKAGE" "$RELEASE_MODULES/external-sample"
inventory_tool="$ROOT/tools/Re.ReleaseInventory/bin/Release/net10.0/Re.ReleaseInventory.dll"
[ -f "$inventory_tool" ] || inventory_tool="$ROOT/tools/Re.ReleaseInventory/bin/Debug/net10.0/Re.ReleaseInventory.dll"
[ -f "$inventory_tool" ] || { echo "daemon hot reload check: release inventory generator is missing" >&2; exit 1; }
RELEASE_RID="${RID:-linux-x64}"
if [ "$RELEASE_RID" = "linux-x64" ]; then
  RELEASE_RID="linux-$(uname -m | sed 's/x86_64/x64/; s/aarch64/arm64/')"
fi
dotnet "$inventory_tool" build "$RELEASE_MODULES" "daemon-hot-reload" "$RELEASE_RID" "$TMP/release-inventory.json" >/dev/null || {
  echo "daemon hot reload check: release inventory generation failed" >&2
  exit 1
}
rm -rf "$RELEASE_MODULES/external-sample"
export RL_MODULES="$RELEASE_MODULES"
export RL_RELEASE_ROOT="$RELEASE_MODULES"
export RL_RELEASE_INVENTORY="$TMP/release-inventory.json"

wait_for_status() {
  local deadline=$((SECONDS + 30))
  while (( SECONDS < deadline )); do
    if "$BIN" --json daemon status 2>/dev/null | jq -e '.data.listening == true' >/dev/null; then
      return 0
    fi
    sleep 0.1
  done
  echo "daemon hot reload check: daemon did not return after reload" >&2
  return 1
}

"$BIN" daemon start >/dev/null
wait_for_status
PID="$("$BIN" --json daemon status | jq -r '.data.pid')"
[[ -n "$PID" && "$PID" != null ]] || {
  echo "daemon hot reload check: daemon status has no pid" >&2
  exit 1
}

"$BIN" module install "$PACKAGE" >"$TMP/install.log" 2>&1 || {
  cat "$TMP/install.log" >&2
  exit 1
}
grep -q 'reloading after this command' "$TMP/install.log" || {
  echo "daemon hot reload check: install did not request a reload" >&2
  cat "$TMP/install.log" >&2
  exit 1
}
wait_for_status
AFTER_INSTALL="$("$BIN" --json daemon status | jq -r '.data.pid')"
[[ "$AFTER_INSTALL" == "$PID" ]] || {
  echo "daemon hot reload check: daemon pid changed from $PID to $AFTER_INSTALL" >&2
  exit 1
}
"$BIN" --no-color module list | grep -q 'external-sample' || {
  echo "daemon hot reload check: next process did not see the installed module" >&2
  exit 1
}

"$BIN" module remove external-sample --yes >"$TMP/remove.log" 2>&1 || {
  cat "$TMP/remove.log" >&2
  exit 1
}
wait_for_status
AFTER_REMOVE="$("$BIN" --json daemon status | jq -r '.data.pid')"
[[ "$AFTER_REMOVE" == "$PID" ]] || {
  echo "daemon hot reload check: daemon pid changed on remove" >&2
  exit 1
}
if "$BIN" --no-color module list | grep -q 'external-sample'; then
  echo "daemon hot reload check: next process still sees the removed module" >&2
  exit 1
fi

echo "daemon hot reload check OK: install and remove reload modules in the same daemon"
