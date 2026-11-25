#!/usr/bin/env bash
# Start relaunchd and the release desktop shell together. One command is the
# normal user path; the daemon is stopped when the window closes.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
port="47654"
daemon="$root/daemon/target/release/relaunchd"
app="$root/apps/desktop/build/linux/x64/release/bundle/relauncher_desktop"
log="${XDG_STATE_HOME:-$HOME/.local/state}/relauncher/desktop-daemon.log"
started_daemon=false

port_open() {
  (exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null
}

mkdir -p "$(dirname "$log")"

if ! port_open; then
  if [ ! -x "$daemon" ]; then
    printf 'Building relaunchd (release)...\n'
    cargo build --release --manifest-path "$root/daemon/Cargo.toml"
  fi
  printf 'Starting relaunchd on 127.0.0.1:%s\n' "$port"
  "$daemon" --listen "127.0.0.1:$port" >"$log" 2>&1 &
  daemon_pid=$!
  started_daemon=true
  for _ in $(seq 1 100); do
    if port_open; then
      break
    fi
    if ! kill -0 "$daemon_pid" 2>/dev/null; then
      printf 'relaunchd exited before listening. Log: %s\n' "$log" >&2
      tail -20 "$log" >&2 || true
      exit 1
    fi
    sleep 0.1
  done
  if ! port_open; then
    printf 'relaunchd did not open 127.0.0.1:%s. Log: %s\n' "$port" "$log" >&2
    exit 1
  fi
fi

cleanup() {
  if [ "$started_daemon" = true ] && kill -0 "$daemon_pid" 2>/dev/null; then
    kill "$daemon_pid" 2>/dev/null || true
    wait "$daemon_pid" 2>/dev/null || true
  fi
}
trap cleanup EXIT INT TERM

if [ ! -x "$app" ]; then
  printf 'Building the desktop shell (release)...\n'
  (cd "$root/apps/desktop" && flutter build linux --release)
fi

printf 'Opening ReLauncher\n'
"$app"
