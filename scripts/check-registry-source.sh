#!/usr/bin/env bash
# Proves the native publication gate against a real package produced by `rl module pack`.
# A source registry entry is not enough: the checker reads the archive, matches its manifest and
# assembly ABI, checks provenance and rejects a deliberately altered entry version.
set -euo pipefail
cd "$(dirname "$0")/.."

root=$(mktemp -d "${TMPDIR:-/tmp}/rook-registry-source.XXXXXX")
trap 'rm -rf "$root"' EXIT
rl=${RL_BINARY:-$PWD/artifacts/rl-publish/rl}
[ -x "$rl" ] || {
  printf 'registry source check: no executable rl at %s\n' "$rl" >&2
  exit 1
}
command -v jq >/dev/null || {
  printf 'registry source check: jq is required\n' >&2
  exit 1
}
mkdir -p "$root/publish" "$root/packages" "$root/registry/modules" "$root/registry/packages" \
  "$root/modules"

dotnet publish samples/Re.Sample.ExternalModule/Re.Sample.ExternalModule.csproj \
  --configuration Release \
  --self-contained false \
  --output "$root/publish" \
  --nologo >/dev/null

# The sample is a bundled-style fixture. Give the copied manifest the fields an official registry
# package must declare before packing, so the checker sees a registry-shaped package.
manifest="$root/publish/module.json"
jq '.version = "1.0.0" | .kind = "extension" | .distribution = "registry"' \
  "$manifest" >"$manifest.tmp"
mv "$manifest.tmp" "$manifest"

RL_MODULES="$root/modules" "$rl" --no-color module pack \
  --from-publish "$root/publish" \
  --output "$root/packages" >/dev/null

archive=$(find "$root/packages" -maxdepth 1 -name '*.tar.gz' -print -quit)
[ -n "$archive" ] || {
  printf 'registry source check: pack produced no archive\n' >&2
  exit 1
}
cp "$archive" "$root/registry/packages/"
id=$(jq -r '.id' "$manifest")
version=$(jq -r '.version' "$manifest")
kind=$(jq -r '.kind // "extension"' "$manifest")
jq -n --arg id "$id" --arg version "$version" --arg kind "$kind" \
  --arg archive "packages/$(basename "$archive")" --argjson api "$(jq '.minHostApi' "$manifest")" \
  '{id:$id,version:$version,kind:$kind,displayName:"Registry sample",summary:"A package used to prove the publication gate.",package:{url:$archive},minHostApi:$api}' \
  >"$root/registry/modules/$id.json"

RL_MODULES="$root/modules" "$rl" --no-color module registry check \
  "$root/registry" --allow-unsigned >/dev/null

# A central entry that disagrees with the archive must fail even though every file is present.
jq '.version = "9.9.9"' "$root/registry/modules/$id.json" >"$root/registry/modules/$id.json.tmp"
mv "$root/registry/modules/$id.json.tmp" "$root/registry/modules/$id.json"
if RL_MODULES="$root/modules" "$rl" --no-color module registry check \
    "$root/registry" --allow-unsigned >/dev/null 2>&1; then
  printf 'registry source check: a mismatched entry version passed\n' >&2
  exit 1
fi

printf 'registry source gate passed: %s %s\n' "$id" "$version"
