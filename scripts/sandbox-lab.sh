#!/usr/bin/env bash
# Keep the experiment out of the shipped solution and serialize shared project builds.
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ ${ROOK_BUILD_LOCK_HELD:-} != 1 ]]; then
    exec ./workspace/with-build-lock.sh ./scripts/sandbox-lab.sh "$@"
fi
export MSBUILDDISABLENODEREUSE=1
dotnet build tools/Re.SandboxLab -c Release --nologo
exec python3 tools/Re.SandboxLab/lab.py "$@"
