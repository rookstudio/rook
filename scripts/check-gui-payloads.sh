#!/usr/bin/env bash
# Holds the typed payload contract the desktop decodes: every command declaration that names a
# PayloadType must resolve to a real record, and the generated Dart model and schema must match
# that reflection. --write regenerates both files; the gate uses --check.
set -euo pipefail

cd "$(dirname "$0")/.."

write=false
case "${1:-}" in
    --write) write=true ;;
    --check|'') ;;
    *)
        echo "usage: $0 [--write|--check]" >&2
        exit 2
        ;;
esac

dart=apps/desktop/lib/src/domain/payloads.g.dart
schema=protocol/payload-schemas.json
args=(--dart "$dart" --schema "$schema")
if [ "$write" = true ]; then
    dotnet run --project tools/Re.PayloadGen -- "${args[@]}"
else
    dotnet run --project tools/Re.PayloadGen -- "${args[@]}" --check
fi
