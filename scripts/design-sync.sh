#!/usr/bin/env bash
# Regenerate Avalonia design tokens and sync the OpenPencil design surface from design/tokens.json.
set -euo pipefail
cd "$(dirname "$0")/.."
exec python3 scripts/design_sync.py "$@"
