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
export RL_MODULES=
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

wait_for_status() {
  local deadline=$((SECONDS + 30))
  while (( SECONDS < deadline )); do
    if "$BIN" --json daemon status 2>/dev/null | jq -e '.data.payload.listening == true' >/dev/null; then
      return 0
    fi
    sleep 0.1
  done
  echo "daemon hot reload check: daemon did not return after reload" >&2
  return 1
}

"$BIN" daemon start >/dev/null
wait_for_status
PID="$("$BIN" --json daemon status | jq -r '.data.payload.pid')"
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
AFTER_INSTALL="$("$BIN" --json daemon status | jq -r '.data.payload.pid')"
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
AFTER_REMOVE="$("$BIN" --json daemon status | jq -r '.data.payload.pid')"
[[ "$AFTER_REMOVE" == "$PID" ]] || {
  echo "daemon hot reload check: daemon pid changed on remove" >&2
  exit 1
}
if "$BIN" --no-color module list | grep -q 'external-sample'; then
  echo "daemon hot reload check: next process still sees the removed module" >&2
  exit 1
fi

LOG="$XDG_RUNTIME_DIR/relauncher/daemon.log"
grep -q 'reloaded module generation' "$LOG" || {
  echo "daemon hot reload check: daemon log has no generation reload" >&2
  tail -20 "$LOG" >&2 || true
  exit 1
}
echo "daemon hot reload check OK: install and remove reload modules in the same daemon"
