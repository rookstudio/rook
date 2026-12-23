#!/usr/bin/env bash
# Keep the session lock in this process, never in a launched game or daemon.
set -euo pipefail
rl=${1:?expected CLI executable}
desktop=${2:?expected desktop executable}
profile=${3:?expected profile root}
log="$profile/daemon.log"
socket="$profile/run/rook/daemon.sock"
mkdir -p "$profile"

status() { timeout 10 "$rl" --profile "$profile" --json daemon status 8>&-; }
if [[ -S $socket ]] && status | jq -e '.data.listening' >/dev/null; then
    echo "dev: another daemon owns $profile; choose a different ROOK_DEV_PROFILE" >&2
    exit 1
fi

# Signal only our own jobs, not a possibly different daemon now serving this profile.
cleanup() {
    trap - EXIT INT TERM HUP
    local pid
    for pid in ${gui:-} ${daemon:-}; do
        if jobs -pr | grep -qx "$pid"; then
            kill -TERM "$pid" 2>/dev/null || true
            timeout 10 tail -s 0.1 --pid="$pid" -f /dev/null || kill -KILL "$pid" 2>/dev/null || true
        fi
        wait "$pid" 2>/dev/null || true
    done
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP

"$rl" --profile "$profile" daemon run </dev/null >>"$log" 2>&1 8>&- &
daemon=$!
echo "dev: daemon $daemon (log: $log)"
deadline=$((SECONDS + 60))
until [[ -S $socket ]] && status | jq -e --argjson pid "$daemon" \
    '.data | .listening and .pidAlive and .pid == $pid and .skew == null' >/dev/null; do
    if ! kill -0 "$daemon" 2>/dev/null || (( SECONDS >= deadline )); then
        echo 'dev: daemon failed to become ready' >&2
        tail -n 20 "$log" >&2
        exit 1
    fi
    sleep 0.2
done
"$(dirname "$0")/check-dev-modules.sh" "$profile" 8>&-
if [[ ${4:-} == --check ]]; then exit 0; fi

"$desktop" --profile "$profile" 8>&- &
gui=$!
rc=0
wait -n -p finished "$gui" "$daemon" || rc=$?
if [[ $finished == "$daemon" ]]; then
    echo "dev: daemon exited before the desktop; see $log" >&2
    exit 1
fi
exit "$rc"
