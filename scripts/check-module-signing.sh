#!/usr/bin/env bash
# Hermetic check of the module signature-v6 payload. The shell signer, the ContractGen
# canonical descriptor emitter and the launcher verifier must produce the same canonical
# text: domain-separated canonical JSON over package format 2, the manifest declarations,
# dependency graph, routes/schemas/exports/imports/scopes/limits and every file size and
# digest. Pre-cut signature versions and manifest schemas must be refused.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# shellcheck source=lib/contract-gen.sh
. "$root/scripts/lib/contract-gen.sh"
command -v openssl >/dev/null || { printf 'check-module-signing: openssl is required\n' >&2; exit 1; }
command -v jq >/dev/null || { printf 'check-module-signing: jq is required\n' >&2; exit 1; }

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
package="$tmp/package"
mkdir -p "$package"
cat >"$package/module.json" <<'JSON'
{
  "schemaVersion": 5,
  "packageFormat": 2,
  "id": "fixture",
  "version": "1.2.3",
  "kind": "Extension",
  "distribution": "registry",
  "platforms": ["windows", "linux"],
  "assembly": "Fixture.dll",
  "entry": "Fixture.Module",
  "execution": "in-process",
  "contractVersion": 5,
  "minHostApi": 5,
  "requires": [{"id": "core", "range": "^1.0.0"}],
  "after": ["alpha"],
  "afterOptional": ["accounts"],
  "settings": ["z", "a"],
  "capabilities": ["net:read", "fs:write"],
  "permissions": ["network", "filesystem"],
  "contributes": {
    "commandRoots": ["z-root", "recipe"],
    "games": [{
      "id": "eco:fixture",
      "name": "Fixture Game",
      "storeIds": {"steam": "42", "xbox": "x"},
      "executable": "Fixture.exe",
      "roots": ["data", "saves"],
      "tools": ["tool"]
    }]
  }
}
JSON
printf 'fixture\n' >"$package/Fixture.dll"
printf 'extra\n' >"$package/extra.txt"
openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/private.pem"
openssl pkey -in "$tmp/private.pem" -pubout -out "$tmp/public.pem"

"$root/scripts/sign-module.sh" "$package" "$tmp/private.pem" >/dev/null

manifest="$package/module.json"
[ "$(jq -r '.signatureVersion' "$manifest")" = 6 ] || {
  printf 'check-module-signing: signer did not emit signature version 6\n' >&2
  exit 1
}
[ "$(jq -r '.packageFormat' "$manifest")" = 2 ] || {
  printf 'check-module-signing: signer did not emit package format 2\n' >&2
  exit 1
}
printf '%s' "$(jq -r '.signature' "$manifest")" | base64 -d >"$tmp/signature.der"

jq '.files // []' "$manifest" >"$tmp/files.json"
canonical_v6() {
  local source=$1 target=$2 files=$3
  rook_contract_gen signing-payload "$source" "$files" \
    --signature-version 6 --output "$target"
}

canonical_v6 "$manifest" "$tmp/payload" "$tmp/files.json"
openssl dgst -sha256 -verify "$tmp/public.pem" \
  -signature "$tmp/signature.der" "$tmp/payload" >/dev/null || {
  printf 'check-module-signing: signature does not verify over the v6 canonical JSON payload\n' >&2
  exit 1
}

# Declaration/game/root/platform/permission/file changes must all invalidate the signature.
for tamper in \
  '.contributes.games[0].name = "Tampered Game"' \
  '.contributes.commandRoots = ["recipe", "other"]' \
  '.platforms = ["linux"]' \
  '.permissions += ["extra"]' \
  '.requires[0].range = "^2.0.0"'
do
  jq "$tamper" "$manifest" >"$tmp/tampered.json"
  canonical_v6 "$tmp/tampered.json" "$tmp/tampered-payload" "$tmp/files.json"
  if openssl dgst -sha256 -verify "$tmp/public.pem" \
      -signature "$tmp/signature.der" "$tmp/tampered-payload" >/dev/null 2>&1; then
    printf 'check-module-signing: v6 signature accepted tampered manifest: %s\n' "$tamper" >&2
    exit 1
  fi
done

# The explicit files document wins over the manifest's legacy copy; tampering the explicit file
# list must break the existing signature.
jq '(.[] | select(.path == "extra.txt") | .sha256) = "0000000000000000000000000000000000000000000000000000000000000000"' \
  "$tmp/files.json" >"$tmp/tampered-files.json"
canonical_v6 "$manifest" "$tmp/tampered-payload" "$tmp/tampered-files.json"
if openssl dgst -sha256 -verify "$tmp/public.pem" \
    -signature "$tmp/signature.der" "$tmp/tampered-payload" >/dev/null 2>&1; then
  printf 'check-module-signing: v6 signature accepted tampered explicit files\n' >&2
  exit 1
fi

# Pre-cut manifest schema and legacy signature options are refused.
for legacy in --v1 --v2 --v3 --v4 --v5; do
  if "$root/scripts/sign-module.sh" "$package" "$tmp/private.pem" "$legacy" >/dev/null 2>&1; then
    printf 'check-module-signing: signer accepted legacy option %s\n' "$legacy" >&2
    exit 1
  fi
done
jq '.schemaVersion = 4' "$manifest" >"$tmp/legacy-schema.json"
if rook_contract_gen signing-payload "$tmp/legacy-schema.json" "$tmp/files.json" \
    --signature-version 6 --output "$tmp/legacy-schema-payload" >/dev/null 2>&1; then
  printf 'check-module-signing: canonical descriptor accepted manifest schema 4\n' >&2
  exit 1
fi

printf 'module signature payload OK\n'
