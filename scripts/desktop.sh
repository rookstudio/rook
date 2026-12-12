#!/usr/bin/env bash
# Start the operation daemon, rookd and the release desktop shell together. One command is the
# normal user path; both daemons this script started are stopped when the window closes. The C#
# operation daemon owns every command and its history; rookd is only the gRPC edge in front of
# it.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
port="${ROOKD_PORT:-47654}"
rl="${ROOK_RL:-$root/artifacts/rl-publish/rl}"
daemon="$root/daemon/target/release/rookd"
app="$root/apps/desktop/build/linux/x64/release/bundle/rook_desktop"
log="${XDG_STATE_HOME:-$HOME/.local/state}/rook/desktop-daemon.log"
started_daemon=false
started_core=false

port_open() {
  (exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null
}

# The token and pid live beside each other; resolve the same precedence the daemon uses.
token_path() {
  if [ -n "${RL_PROFILE:-}" ]; then printf '%s' "$RL_PROFILE/run/rook/daemon.token"; return; fi
  if [ -n "${ROOKD_TOKEN_FILE:-}" ]; then printf '%s' "$ROOKD_TOKEN_FILE"; return; fi
  if [ -n "${XDG_RUNTIME_DIR:-}" ]; then
    printf '%s' "$XDG_RUNTIME_DIR/rook/daemon.token"
    return
  fi
  printf '%s' "${XDG_STATE_HOME:-$HOME/.local/state}/rook/daemon.token"
}
pid_path() { printf '%s/rookd.pid' "$(dirname "$(token_path)")"; }

# The operation daemon's socket, resolved exactly like ProductPaths and rookd.
core_socket() {
  if [ -n "${RL_PROFILE:-}" ]; then printf '%s' "$RL_PROFILE/run/rook/daemon.sock"; return; fi
  if [ -n "${ROOK_RL_DAEMON_SOCKET:-}" ]; then
    printf '%s' "$ROOK_RL_DAEMON_SOCKET"
    return
  fi
  if [ -n "${XDG_RUNTIME_DIR:-}" ]; then
    printf '%s/rook/daemon.sock' "$XDG_RUNTIME_DIR"
    return
  fi
  printf '%s/rook/run/daemon.sock' "${XDG_DATA_HOME:-$HOME/.local/share}"
}

# Anything can hold a loopback port. Only attach when the pid file names a live rookd,
# so a squatter on the port cannot become the GUI's backend.
daemon_is_ours() {
  pid_file=$(pid_path)
  [ -r "$pid_file" ] || return 1
  pid=$(cat "$pid_file" 2>/dev/null) || return 1
  case "$pid" in ''|*[!0-9]*) return 1 ;; esac
  kill -0 "$pid" 2>/dev/null || return 1
  tr '\0' ' ' <"/proc/$pid/cmdline" 2>/dev/null | grep -q 'rookd' || return 1
  return 0
}

mkdir -p "$(dirname "$log")"

# The operation daemon is the one place commands run. Start it before the edge that forwards to it,
# and only stop it afterwards if this script is what started it.
if [ -S "$(core_socket)" ]; then
  printf 'Attaching to the running operation daemon\n'
else
  if [ ! -x "$rl" ]; then
    printf 'The launcher core is missing at %s. Build it with: dotnet publish src/Re.Cli.App\n' \
      "$rl" >&2
    exit 1
  fi
  printf 'Starting the operation daemon\n'
  # `run` stays in the foreground of this job; its children are killed on shutdown.
  "$rl" daemon run >>"$log" 2>&1 &
  core_pid=$!
  started_core=true
  for _ in $(seq 1 200); do
    if [ -S "$(core_socket)" ]; then
      break
    fi
    if ! kill -0 "$core_pid" 2>/dev/null; then
      # A racing daemon may have taken the socket; attach if it did, else report the failure.
      if [ -S "$(core_socket)" ]; then
        started_core=false
        break
      fi
      printf 'The operation daemon exited before opening %s. Log: %s\n' \
        "$(core_socket)" "$log" >&2
      tail -20 "$log" >&2 || true
      exit 1
    fi
    sleep 0.05
  done
  if [ ! -S "$(core_socket)" ]; then
    printf 'The operation daemon did not open %s. Log: %s\n' "$(core_socket)" "$log" >&2
    exit 1
  fi
fi

if port_open; then
  if daemon_is_ours; then
    printf 'Attaching to running rookd (pid %s)\n' "$pid"
  else
    printf "Port 127.0.0.1:%s is held by a process that is not this launcher's rookd (no live pid file at %s). Refusing to attach.\n" \
      "$port" "$(pid_path)" >&2
    exit 1
  fi
else
  if [ ! -x "$daemon" ]; then
    printf 'Building rookd (release)...\n'
    cargo build --release --manifest-path "$root/daemon/Cargo.toml"
  fi
  printf 'Starting rookd on 127.0.0.1:%s\n' "$port"
  # The edge autostarts and re-enters this exact core, so both processes share one binary.
  ROOK_RL="$rl" "$daemon" --port "$port" >"$log" 2>&1 &
  daemon_pid=$!
  started_daemon=true
  for _ in $(seq 1 100); do
    if port_open; then
      break
    fi
    if ! kill -0 "$daemon_pid" 2>/dev/null; then
      printf 'rookd exited before listening. Log: %s\n' "$log" >&2
      tail -20 "$log" >&2 || true
      exit 1
    fi
    sleep 0.1
  done
  if ! port_open; then
    printf 'rookd did not open 127.0.0.1:%s. Log: %s\n' "$port" "$log" >&2
    exit 1
  fi
  # The listener opens before the pid file is flushed; give the edge a moment
  # instead of refusing a daemon that is still starting.
  for _ in $(seq 1 40); do
    daemon_is_ours && break
    kill -0 "$daemon_pid" 2>/dev/null || break
    sleep 0.05
  done
  if ! daemon_is_ours; then
    printf 'rookd opened the port but wrote no live pid file; refusing to attach.\n' >&2
    exit 1
  fi
fi

cleanup() {
  if [ "$started_daemon" = true ] && kill -0 "$daemon_pid" 2>/dev/null; then
    kill "$daemon_pid" 2>/dev/null || true
    wait "$daemon_pid" 2>/dev/null || true
  fi
  # Stop the operation daemon last: the edge is gone, so nothing can lose a live view mid-shutdown.
  if [ "$started_core" = true ] && kill -0 "$core_pid" 2>/dev/null; then
    kill "$core_pid" 2>/dev/null || true
    wait "$core_pid" 2>/dev/null || true
  fi
}
trap cleanup EXIT INT TERM

if [ ! -x "$app" ]; then
  printf 'Building the desktop shell (release)...\n'
  (cd "$root/apps/desktop" && flutter build linux --release \
    --dart-define=RL_REQUIRE_DAEMON=true)
fi

printf 'Opening Rook\n'
export ROOKD_PORT="$port"
"$app"
