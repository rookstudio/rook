#!/usr/bin/env bash
# Proves that a daemon-hosted operation outlives an attach view and that only an
# explicit daemon cancel stops it. Runs against a throwaway XDG home.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BIN="${1:-$ROOT/artifacts/rl-publish/rl}"
[[ -x "$BIN" ]] || { echo "daemon attach check: missing $BIN" >&2; exit 1; }
command -v jq >/dev/null || { echo "daemon attach check: jq is required" >&2; exit 1; }

TMP="$(mktemp -d)"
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

"$BIN" daemon start >/dev/null
SUBMITTED="$("$BIN" --json daemon probe --seconds 10)"
ID="$(jq -r '.. | objects | .operationId? // empty' <<<"$SUBMITTED" | head -1)"
[[ -n "$ID" ]] || { echo "daemon attach check: no operation id: $SUBMITTED" >&2; exit 1; }

# Detaching a live view must not cancel the operation. timeout(1) sends SIGTERM
# to the view only; the daemon keeps the work.
timeout 1 "$BIN" attach "$ID" --follow >/dev/null 2>&1 || [[ $? -eq 124 ]]
if ! "$BIN" --json ops list | jq -e --arg id "$ID" \
  '.. | objects | select(.operationId? == $id) | .status | ascii_downcase | test("run|pend")' \
  >/dev/null; then
  echo "daemon attach check: detaching canceled or lost $ID" >&2
  exit 1
fi

"$BIN" daemon cancel "$ID" >/dev/null
CANCELED=false
for _ in $(seq 1 25); do
  FINAL="$("$BIN" --json ops list)"
  if jq -e --arg id "$ID" \
    '.. | objects | select(.operationId? == $id) | .status | ascii_downcase | test("cancel")' \
    <<<"$FINAL" >/dev/null; then
    CANCELED=true
    break
  fi
  sleep 0.2
done
if [[ "$CANCELED" != true ]]; then
  echo "daemon attach check: cancel did not reach a terminal: $FINAL" >&2
  exit 1
fi
echo "daemon attach check OK: detach leaves work running; cancel owns termination"
