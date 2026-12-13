#!/usr/bin/env bash
# Opt-in live journey: install the Minecraft module, fetch a real vendor JVM and the game files,
# run the assembled client, prove it reached LWJGL, then close the real window and require exit
# code 0. Downloads roughly 1 GB and needs an X11 display plus xdotool.
#
# Usage: check-minecraft-live.sh [RL_BINARY] [MODULE_PACKAGE]
# The module package may be a local directory, a .tar.gz produced by
# rook-games/games/minecraft/scripts/package-module.sh, or omitted to install the signed registry
# module. A local package is what proves the checkout under test rather than the last release.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BIN="${1:-$ROOT/artifacts/rl-publish/rl}"
MODULE="${2:-${RL_MINECRAFT_MODULE:-}}"
[[ -x "$BIN" ]] || { echo "minecraft live: missing $BIN" >&2; exit 1; }
[[ -n "${DISPLAY:-}" ]] || { echo "minecraft live: DISPLAY is required" >&2; exit 1; }
command -v xdotool >/dev/null || { echo "minecraft live: xdotool is required" >&2; exit 1; }
command -v cc >/dev/null || { echo "minecraft live: a C compiler is required" >&2; exit 1; }

TMP="$(mktemp -d)"
export HOME="$TMP/home"
export XDG_DATA_HOME="$TMP/data"
export XDG_CONFIG_HOME="$TMP/config"
export XDG_CACHE_HOME="$TMP/cache"
export XDG_RUNTIME_DIR="$TMP/run"
mkdir -p "$HOME" "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$XDG_CACHE_HOME" "$XDG_RUNTIME_DIR"
chmod 700 "$XDG_RUNTIME_DIR"

cat > "$TMP/xclose.c" <<'C'
#include <X11/Xlib.h>
#include <stdlib.h>
int main(int argc, char **argv) {
  if (argc < 2) return 2;
  Display *d = XOpenDisplay(NULL);
  if (!d) return 3;
  Window w = (Window)strtoul(argv[1], NULL, 0);
  XEvent ev = {0};
  ev.xclient.type = ClientMessage;
  ev.xclient.window = w;
  ev.xclient.message_type = XInternAtom(d, "WM_PROTOCOLS", False);
  ev.xclient.format = 32;
  ev.xclient.data.l[0] = (long)XInternAtom(d, "WM_DELETE_WINDOW", False);
  ev.xclient.data.l[1] = CurrentTime;
  XSendEvent(d, w, False, NoEventMask, &ev);
  XFlush(d);
  XCloseDisplay(d);
  return 0;
}
C
cc "$TMP/xclose.c" -o "$TMP/xclose" -lX11

cleanup() { rm -rf "$TMP"; }
trap cleanup EXIT

if [[ -n "$MODULE" ]]; then
  "$BIN" --no-color module install "$MODULE" --replace >/dev/null
else
  "$BIN" --no-color module registry install minecraft --replace >/dev/null
fi

# The official demo is the account-free path; it needs no Microsoft sign-in.
"$BIN" --no-color minecraft instance create live --game-version 1.20.1 >/dev/null
"$BIN" --no-color minecraft instance use live >/dev/null
"$BIN" --no-color minecraft instance install live --demo --allow-sources all >/dev/null
"$BIN" --no-color minecraft java install 17 --allow-sources all >/dev/null
JAVA="$(find "$XDG_DATA_HOME" -type f -path '*/runtime/*/bin/java' -print -quit)"
[[ -x "$JAVA" ]] || { echo "minecraft live: no projected runtime" >&2; exit 1; }
"$JAVA" -version 2>&1 | grep -q 'openjdk version' || {
  echo "minecraft live: projected runtime is not a working OpenJDK" >&2
  exit 1
}

OUT="$TMP/launch.out"
EXITFILE="$TMP/launch.exit"
("$BIN" --no-color minecraft instance launch live --demo --allow-launch >"$OUT" 2>&1
 echo $? >"$EXITFILE") &
LAUNCHER=$!
WINDOW=""
for _ in $(seq 1 120); do
  WINDOW="$(xdotool search --onlyvisible --name 'Minecraft' 2>/dev/null | head -1 || true)"
  [[ -n "$WINDOW" ]] && break
  sleep 1
done
if [[ -z "$WINDOW" ]]; then
  kill "$LAUNCHER" >/dev/null 2>&1 || true
  echo "minecraft live: the client never opened a window" >&2
  cat "$OUT" >&2
  exit 1
fi
sleep 8
"$TMP/xclose" "$WINDOW"
for _ in $(seq 1 60); do
  [[ -f "$EXITFILE" ]] && break
  sleep 1
done
CODE="$(cat "$EXITFILE" 2>/dev/null || echo missing)"
LOG="$XDG_DATA_HOME/rook/kernel/world/eco.minecraft/instance/live/logs/latest.log"
grep -q 'Setting user: Player' "$LOG" || { echo "minecraft live: demo client did not set its local player" >&2; exit 1; }
grep -q 'Backend library: LWJGL' "$LOG" || { echo "minecraft live: client did not reach LWJGL" >&2; exit 1; }
[[ "$CODE" == 0 ]] || { echo "minecraft live: close exited $CODE" >&2; tail -30 "$OUT" >&2; exit 1; }
echo "minecraft live OK: real JVM $( "$JAVA" -version 2>&1 | head -1 ); client reached LWJGL and closed with exit 0"
