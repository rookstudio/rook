#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
command -v protoc >/dev/null || {
  echo "protoc is required" >&2
  exit 1
}
command -v protoc-gen-dart >/dev/null || {
  echo "protoc-gen-dart is required; run: dart pub global activate protoc_plugin" >&2
  exit 1
}
mkdir -p "$root/apps/desktop/lib/src/protocol"
protoc \
  -I "$root/protocol" \
  --dart_out=grpc:"$root/apps/desktop/lib/src/protocol" \
  "$root/protocol/relauncher/v1/launcher.proto"
