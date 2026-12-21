#!/usr/bin/env bash
# Real helper smoke test for confined command mode. It encodes one bounded
# rook-sandbox-request 1 command plan, runs the native helper, executes a script stored in a
# declared writable root, and checks stdout, exit code, writable-root I/O, rlimits, confinement
# denials (host secret, /etc, read-only /usr write, network), seccomp/no_new_privs/capabilities,
# cgroup attachment and cgroup cleanup.
#
# Run inside a delegated systemd user service when the plain shell has no usable delegated
# cgroup ancestor:
#   systemd-run --user --wait --pipe --collect --property=Delegate=yes \
#     --property=DelegateSubgroup=supervisor -- ./scripts/check-sandbox-command-mode.sh --no-build
#
# Options: [--helper PATH] [--no-build]
# Exit codes: 0 passed; 3 host controls unavailable or typed sandbox.unavailable refusal; 1 fail.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

helper="${ROOK_SANDBOX_HELPER:-}"
allow_build=1
while [ $# -gt 0 ]; do
    case "$1" in
        -h|--help)
            sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        --helper)
            [ $# -ge 2 ] || { printf 'check-sandbox-command-mode: --helper requires a path\n' >&2; exit 2; }
            helper="$2"
            shift 2
            ;;
        --helper=*)
            helper="${1#--helper=}"
            shift
            ;;
        --no-build)
            allow_build=0
            shift
            ;;
        *)
            printf 'check-sandbox-command-mode: unknown option %s\n' "$1" >&2
            exit 2
            ;;
    esac
done

fail() {
    printf 'check-sandbox-command-mode: FAIL: %s\n' "$*" >&2
    exit 1
}

unavailable() {
    printf 'check-sandbox-command-mode: UNAVAILABLE: %s\n' "$*" >&2
    exit 3
}

[ "$(uname -s)" = Linux ] || unavailable "Linux is required"
[ "$(uname -m)" = x86_64 ] || unavailable "x86_64 is required"
command -v od >/dev/null || fail "od is required"

if [ -z "$helper" ]; then
    for candidate in \
        "$root/artifacts/sandbox-helper/linux-x64/native/rook-sandbox" \
        "$root/tools/rook-sandbox/target/release/rook-sandbox" \
        "$root/artifacts/rl-publish/native/rook-sandbox"; do
        if [ -f "$candidate" ] && [ ! -L "$candidate" ] && [ -x "$candidate" ]; then
            helper="$candidate"
            break
        fi
    done
fi
if [ -z "$helper" ]; then
    [ "$allow_build" -eq 1 ] || unavailable "no executable rook-sandbox helper found and --no-build was requested"
    "$root/scripts/build-sandbox-helper.sh" >/dev/null
    helper="$root/artifacts/sandbox-helper/linux-x64/native/rook-sandbox"
fi
[ -f "$helper" ] && [ ! -L "$helper" ] && [ -x "$helper" ] \
    || fail "helper is not an executable regular file: $helper"

# Mirrors LinuxSandboxHostProbe.CaptureCgroups: prefer the nearest writable, empty-process
# delegated cgroup ancestor that exposes all required controllers.
cgroup_parent=""
cursor="$(awk -F: '$1 == "0" && $2 == "" { print $3; exit }' /proc/self/cgroup)"
[ -n "$cursor" ] || unavailable "unified cgroup v2 path is unavailable"
while :; do
    resolved="/sys/fs/cgroup"
    [ "$cursor" = / ] || resolved="/sys/fs/cgroup$cursor"
    if [ -d "$resolved" ] && [ -w "$resolved" ] \
        && [ -r "$resolved/cgroup.controllers" ] && [ -w "$resolved/cgroup.subtree_control" ] \
        && [ -r "$resolved/cgroup.procs" ]; then
        controllers=" $(tr '\n' ' ' < "$resolved/cgroup.controllers") "
        procs="$(tr -d '[:space:]' < "$resolved/cgroup.procs")"
        if [ -z "$procs" ] \
            && [[ "$controllers" == *" cpu "* ]] \
            && [[ "$controllers" == *" memory "* ]] \
            && [[ "$controllers" == *" pids "* ]]; then
            cgroup_parent="$resolved"
            break
        fi
    fi
    [ "$cursor" = / ] && break
    cursor="$(dirname "$cursor")"
done
[ -n "$cgroup_parent" ] || unavailable "no writable delegated cgroup parent exposes cpu, memory and pids"

hex() { printf '%s' "$1" | od -An -v -tx1 | tr -d ' \n'; }

base="$(mktemp -d "${TMPDIR:-/tmp}/rook-command-mode.XXXXXX")"
cleanup() { rm -rf "$base"; }
trap cleanup EXIT
work="$base/work"
mkdir -p "$work"
printf 'HOST_SECRET_MARKER\n' > "$base/secret"
tool="$work/run-tool.sh"
cat > "$tool" <<'TOOL'
#!/usr/bin/bash
printf 'tool-ok\n'
echo "pwd=$(pwd)"
echo 'write-proof' > ./proof
printf 'proof=%s\n' "$(cat ./proof)"
if cat "@BASE@/secret" >/dev/null 2>&1; then echo SECRET_LEAK; else echo secret-blocked; fi
if cat /etc/passwd >/dev/null 2>&1; then echo ETC_LEAK; else echo etc-blocked; fi
if touch /usr/rook-command-mode-write 2>/dev/null; then echo READONLY_VIOLATION; else echo readonly-blocked; fi
if (exec 3<>/dev/tcp/127.0.0.1/1) 2>/dev/null; then echo NETWORK_CONNECTED; else echo network-blocked; fi
while IFS= read -r line; do
    case "$line" in NoNewPrivs:*|Seccomp:*|CapEff:*) printf '%s\n' "$line" ;; esac
done < /proc/self/status
echo "cgroup=$(cat /proc/self/cgroup)"
while IFS= read -r line; do
    case "$line" in "Max open files"*|"Max processes"*) printf '%s\n' "$line" ;; esac
done < /proc/self/limits
exit 7
TOOL
sed -i "s|@BASE@|$base|g" "$tool"
chmod 755 "$tool"
# The sed above inserts a host path that does not exist inside the private mount root.

baseline_children="$(ls -d "$cgroup_parent"/rook-sandbox-* 2>/dev/null | sort || true)"
request="$base/request.txt"
{
    echo 'rook-sandbox-request 1'
    echo "profile-id $(hex 'linux-x64-managed')"
    echo 'profile-version 1'
    echo 'minimum-landlock-abi 4'
    echo "controller $(hex cpu)"
    echo "controller $(hex memory)"
    echo "controller $(hex pids)"
    echo 'memory-bytes 268435456'
    echo 'swap-bytes 0'
    echo 'cpu-millicores 500'
    echo 'pids 64'
    echo 'scratch-bytes 16777216'
    echo 'file-descriptors 1024'
    echo 'output-bytes 1048576'
    echo 'wall-time-millis 30000'
    echo "mode $(hex command)"
    echo "executable $(hex "$tool")"
    echo "private-runtime-root $(hex /usr/lib)"
    echo "read-only-root $(hex /usr)"
    echo "writable-root $(hex "$work")"
    echo "working-directory $(hex "$work")"
    echo "environment $(hex PATH) $(hex '/usr/local/bin:/usr/bin:/bin')"
    echo "environment $(hex TMPDIR) $(hex /tmp)"
    echo "environment $(hex LANG) $(hex C)"
    echo "environment $(hex DOTNET_EnableDiagnostics) $(hex 0)"
    echo "environment $(hex DOTNET_NOLOGO) $(hex 1)"
    echo "environment $(hex DOTNET_ROOT) $(hex /usr/lib)"
    echo "cgroup-parent $(hex "$cgroup_parent")"
} > "$request"

set +e
"$helper" < "$request" > "$base/stdout" 2> "$base/stderr"
rc=$?
set -e
stdout="$(cat "$base/stdout")"
stderr="$(cat "$base/stderr")"

if [ "$rc" -eq 125 ]; then
    printf '%s\n' "$stderr" >&2
    case "$stderr" in
        "rook-sandbox-refusal sandbox.unavailable "*) unavailable "helper typed refusal" ;;
        *) fail "helper refused the command request (exit 125)" ;;
    esac
fi
[ "$rc" -eq 7 ] || fail "helper exit code was $rc, expected 7 (stderr: $stderr)"
[ -z "$stderr" ] || fail "helper wrote unexpected stderr: $stderr"

for expected in \
    'tool-ok' \
    "pwd=$work" \
    'proof=write-proof' \
    'secret-blocked' \
    'etc-blocked' \
    'readonly-blocked' \
    'network-blocked' \
    'NoNewPrivs:	1' \
    'Seccomp:	2' \
    'CapEff:	0000000000000000' \
    "cgroup=0::" \
    'Max processes' \
    'Max open files'; do
    grep -Fq -- "$expected" "$base/stdout" || fail "stdout is missing '$expected'"
done
grep -Fq '/rook-sandbox-' "$base/stdout" || fail "stdout does not show the child cgroup"
grep -Fq 'Max processes' "$base/stdout" && grep -Eq 'Max processes[[:space:]]+64[[:space:]]' "$base/stdout" \
    || fail "RLIMIT_NPROC was not 64"
grep -Eq 'Max open files[[:space:]]+1024[[:space:]]' "$base/stdout" \
    || fail "RLIMIT_NOFILE was not 1024"
for forbidden in SECRET_LEAK ETC_LEAK READONLY_VIOLATION NETWORK_CONNECTED; do
    ! grep -Fq -- "$forbidden" "$base/stdout" || fail "confinement violation marker: $forbidden"
done
[ "$(cat "$work/proof" 2>/dev/null || true)" = 'write-proof' ] \
    || fail "host-side writable-root proof file is missing or wrong"

after_children="$(ls -d "$cgroup_parent"/rook-sandbox-* 2>/dev/null | sort || true)"
[ "$after_children" = "$baseline_children" ] || fail "helper left a child cgroup behind"

printf 'check-sandbox-command-mode: passed (helper=%s cgroup_parent=%s)\n' "$helper" "$cgroup_parent"
printf '%s\n' "$stdout"
