#!/usr/bin/env bash
# Build the release-owned Linux x86-64 confinement helper and stage it where the launcher's
# SandboxHelperLocator expects it: <release-root>/native/rook-sandbox.
#
# Usage: scripts/build-sandbox-helper.sh [output-directory]
#   output-directory defaults to artifacts/sandbox-helper/linux-x64/native
#   pass artifacts/rl-publish/native to stage directly into a published release tree.
set -euo pipefail
cd "$(dirname "$0")/.."

while [ $# -gt 0 ]; do
    case "$1" in
        -h|--help)
            sed -n '2,9p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        --)
            shift
            break
            ;;
        -*)
            printf 'build-sandbox-helper: unknown option %s\n' "$1" >&2
            exit 2
            ;;
        *)
            break
            ;;
    esac
done

output_directory="${1:-artifacts/sandbox-helper/linux-x64/native}"
[ $# -le 1 ] || { printf 'build-sandbox-helper: too many arguments\n' >&2; exit 2; }

os=$(uname -s)
arch=$(uname -m)
[ "$os" = Linux ] || { printf 'build-sandbox-helper: Linux is required (found %s)\n' "$os" >&2; exit 1; }
[ "$arch" = x86_64 ] || { printf 'build-sandbox-helper: x86_64 is required (found %s)\n' "$arch" >&2; exit 1; }
command -v cargo >/dev/null || { printf 'build-sandbox-helper: cargo is required\n' >&2; exit 1; }

cargo build --release --manifest-path tools/rook-sandbox/Cargo.toml --quiet
helper="tools/rook-sandbox/target/release/rook-sandbox"
[ -f "$helper" ] || { printf 'build-sandbox-helper: cargo did not produce %s\n' "$helper" >&2; exit 1; }

mkdir -p "$output_directory"
install -m 0755 "$helper" "$output_directory/rook-sandbox"
printf 'sandbox helper staged at %s/rook-sandbox\n' "$output_directory"
