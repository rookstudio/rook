#!/usr/bin/env bash
# Starts the real operation daemon and gRPC edge in an isolated profile, then
# runs the desktop's transport contract tests against them. This is the step a
# fake-gateway unit test cannot provide: token auth, the wire schema, typed
# payload metadata and streamed operation replay all cross a real process boundary.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
rl="$root/src/Re.Cli.App/bin/Debug/net10.0/rl"
edge="$root/daemon/target/debug/relaunchd"
profile="$(mktemp -d)"
core_pid=""
edge_pid=""
cleanup() {
    if [ -n "$edge_pid" ] && kill -0 "$edge_pid" 2>/dev/null; then
        kill "$edge_pid" 2>/dev/null || true
        wait "$edge_pid" 2>/dev/null || true
    fi
    if [ -n "$core_pid" ] && kill -0 "$core_pid" 2>/dev/null; then
        kill "$core_pid" 2>/dev/null || true
        wait "$core_pid" 2>/dev/null || true
    fi
    rm -rf "$profile"
}
trap cleanup EXIT INT TERM

fail() { printf 'desktop daemon integration: %s\n' "$1" >&2; exit 1; }

command -v flutter >/dev/null || fail 'flutter is required'
command -v cargo >/dev/null || fail 'cargo is required'

printf 'Building the launcher core and edge...\n'
dotnet build "$root/src/Re.Cli.App/Re.Cli.App.csproj" --nologo -v:q >/dev/null
cargo build --quiet --manifest-path "$root/daemon/Cargo.toml"
[ -x "$rl" ] || fail "the debug launcher is missing at $rl"
[ -x "$edge" ] || fail "the debug edge is missing at $edge"

export HOME="$profile/home"
export XDG_DATA_HOME="$profile/data"
export XDG_CONFIG_HOME="$profile/config"
export XDG_CACHE_HOME="$profile/cache"
export XDG_RUNTIME_DIR="$profile/run"
export RELAUNCH_RL_DAEMON_SOCKET="$profile/run/relauncher/daemon.sock"
export RELAUNCHD_TOKEN_FILE="$profile/run/relauncher/daemon.token"
mkdir -p "$HOME" "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$XDG_CACHE_HOME" "$XDG_RUNTIME_DIR"

# Pick a free loopback port; retry if a process races us to it.
port=""
for _ in $(seq 1 20); do
    candidate=$(shuf -i 20000-45000 -n 1)
    if ! (exec 3<>"/dev/tcp/127.0.0.1/$candidate") 2>/dev/null; then
        port="$candidate"
        break
    fi
done
[ -n "$port" ] || fail 'could not find a free loopback port'

"$rl" daemon run >"$profile/core.log" 2>&1 &
core_pid=$!
for _ in $(seq 1 200); do
    [ -S "$RELAUNCH_RL_DAEMON_SOCKET" ] && break
    kill -0 "$core_pid" 2>/dev/null || { tail -20 "$profile/core.log" >&2; fail 'the core daemon exited'; }
    sleep 0.05
done
[ -S "$RELAUNCH_RL_DAEMON_SOCKET" ] || { tail -20 "$profile/core.log" >&2; fail 'the core socket never appeared'; }

RELAUNCH_RL="$rl" "$edge" --listen "127.0.0.1:$port" >"$profile/edge.log" 2>&1 &
edge_pid=$!
for _ in $(seq 1 200); do
    [ -s "$RELAUNCHD_TOKEN_FILE" ] && (exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null && break
    kill -0 "$edge_pid" 2>/dev/null || { tail -20 "$profile/edge.log" >&2; fail 'the edge exited'; }
    sleep 0.05
done
[ -s "$RELAUNCHD_TOKEN_FILE" ] || { tail -20 "$profile/edge.log" >&2; fail 'the token file never appeared'; }
(exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null || fail 'the edge never listened'

defines=(--dart-define=RL_DAEMON_INTEGRATION=true --dart-define=RL_TEST_PORT="$port")
if [ "${RL_LIBRARY_INTEGRATION:-0}" = 1 ]; then
    defines+=(--dart-define=RL_LIBRARY_INTEGRATION=true)
    printf 'Library acceptance enabled (RL_MODULES=%s)\n' "${RL_MODULES:-unset}"
fi

printf 'Running desktop daemon contracts on 127.0.0.1:%s...\n' "$port"
(cd "$root/apps/desktop" && \
    RL_DAEMON_INTEGRATION=1 flutter test \
        "${defines[@]}" \
        test_daemon/daemon_contract_test.dart \
        test_daemon/library_contract_test.dart)
