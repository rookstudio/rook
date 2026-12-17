#!/usr/bin/env bash
# Hermetic check of the module signature-v5 and signature-v6 payloads. The shell signer, the
# ContractGen canonical descriptor emitter and the launcher verifier must produce the same
# canonical text: line-oriented v5 (afterOptional, game, commandRoot, requires and platforms lines)
# and domain-separated canonical JSON v6 over the static descriptor with package format 2,
# declarations, routes/schemas/exports/imports/scopes/limits and every file size and digest. A
# missing line or field signs a different payload than the loader verifies, which only shows up
# after a real key signs a real package.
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
  "schemaVersion": 4,
  "id": "fixture",
  "version": "1.2.3",
  "kind": "Extension",
  "distribution": "registry",
  "platforms": ["windows", "linux"],
  "assembly": "Fixture.dll",
  "entry": "Fixture.Module",
  "execution": "in-process",
  "contractVersion": 4,
  "minHostApi": 4,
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
[ "$(jq -r '.signatureVersion' "$manifest")" = 5 ] || {
  printf 'check-module-signing: signer did not emit signature version 5\n' >&2
  exit 1
}
printf '%s' "$(jq -r '.signature' "$manifest")" | base64 -d >"$tmp/signature.der"

canonical() {
  local source=$1 target=$2 id version sha minimum permissions schema kind distribution
  local assembly entry execution contract after after_optional settings capabilities games command_roots requires platforms
  id=$(jq -r '.id' "$source")
  version=$(jq -r '.version' "$source")
  sha=$(sha256sum "$package/Fixture.dll" | cut -d' ' -f1)
  minimum=$(jq -r '.minHostApi // 1' "$source")
  permissions=$(jq -r '(.permissions // []) | sort | join(",")' "$source")
  schema=$(jq -r '.schemaVersion // 1' "$source")
  kind=$(jq -r '(.kind // "") | ascii_downcase' "$source")
  distribution=$(jq -r '(.distribution // "") | ascii_downcase' "$source")
  assembly=$(jq -r '.assembly' "$source")
  entry=$(jq -r '.entry' "$source")
  execution=$(jq -r '(.execution // "in-process") | ascii_downcase' "$source")
  contract=$(jq -r '.contractVersion // ""' "$source")
  after=$(jq -r '(.after // []) | join(",")' "$source")
  after_optional=$(jq -r '(.afterOptional // []) | join(",")' "$source")
  settings=$(jq -r '(.settings // []) | sort | join(",")' "$source")
  capabilities=$(jq -r '(.capabilities // []) | sort | join(",")' "$source")
  games=$(jq -r '
    (.contributes.games // [])
    | sort_by(.id)[]
    | [
        "game", .id, .name,
        ((.storeIds // {}) | to_entries | sort_by(.key)
          | map("\(.key)=\(.value)") | join(",")),
        (.executable // ""),
        ((.roots // []) | join(",")),
        ((.tools // []) | join(","))
      ] | join("\t")
  ' "$source")
  command_roots=$(jq -r '
    (.contributes.commandRoots // [])
    | unique
    | .[]
    | "commandRoot\t" + .
  ' "$source")
  requires=$(jq -r '
    (
      [(.requires // [])[]
        | {
            id: .id,
            range: ((.range // "*") | gsub("^\\s+|\\s+$"; "")
              | if . == "" then "*" else . end),
            optional: (.optional // false)
          }]
      + [(.after // [])[] | {id: ., range: "*", optional: false}]
      + (if (.schemaVersion // 1) >= 2
         then [(.afterOptional // [])[] | {id: ., range: "*", optional: true}]
         else [] end)
    )
    | sort_by(.id)[]
    | ["requires", .id, .range, (if .optional then "1" else "0" end)]
    | join("\t")
  ' "$source")

  platforms=$(jq -r '(.platforms // []) | sort | join(",")' "$source")

  {
    printf '%s\n%s\n%s\n%s\n%s\n%s\n' \
      "$id" "$version" "$sha" "$minimum" "$permissions" "5"
    printf '%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n' \
      "$schema" "$kind" "$distribution" "$assembly" "$entry" "$execution" \
      "$contract" "$after" "$after_optional" "$settings" "$capabilities"
    if [ -n "$games" ]; then
      printf '%s\n' "$games"
    fi
    if [ -n "$command_roots" ]; then
      printf '%s\n' "$command_roots"
    fi
    if [ -n "$requires" ]; then
      printf '%s\n' "$requires"
    fi
    printf 'platforms\t%s\n' "$platforms"
    while IFS= read -r relative; do
      [ -n "$relative" ] || continue
      printf '%s\t%s\n' "$relative" "$(sha256sum "$package/$relative" | cut -d' ' -f1)"
    done < <(cd "$package" && find . -type f ! -name module.json -printf '%P\n' | LC_ALL=C sort)
  } >"$target"
}

canonical "$manifest" "$tmp/payload"
openssl dgst -sha256 -verify "$tmp/public.pem" \
  -signature "$tmp/signature.der" "$tmp/payload" >/dev/null || {
  printf 'check-module-signing: signature does not verify over the documented v4 payload\n' >&2
  exit 1
}

jq '.contributes.games[0].name = "Tampered Game"' "$manifest" >"$tmp/tampered.json"
canonical "$tmp/tampered.json" "$tmp/tampered-payload"
if openssl dgst -sha256 -verify "$tmp/public.pem" \
    -signature "$tmp/signature.der" "$tmp/tampered-payload" >/dev/null 2>&1; then
  printf 'check-module-signing: signature accepted a changed game declaration\n' >&2
  exit 1
fi

jq '.contributes.commandRoots = ["recipe", "other"]' "$manifest" >"$tmp/tampered-roots.json"
canonical "$tmp/tampered-roots.json" "$tmp/tampered-roots-payload"
if openssl dgst -sha256 -verify "$tmp/public.pem" \
    -signature "$tmp/signature.der" "$tmp/tampered-roots-payload" >/dev/null 2>&1; then
  printf 'check-module-signing: signature accepted changed command roots\n' >&2
  exit 1
fi

jq '.platforms = ["linux"]' "$manifest" >"$tmp/tampered-platforms.json"
canonical "$tmp/tampered-platforms.json" "$tmp/tampered-platforms-payload"
if openssl dgst -sha256 -verify "$tmp/public.pem" \
    -signature "$tmp/signature.der" "$tmp/tampered-platforms-payload" >/dev/null 2>&1; then
  printf 'check-module-signing: signature accepted changed platforms\n' >&2
  exit 1
fi

"$root/scripts/sign-module.sh" "$package" "$tmp/private.pem" --v6 >/dev/null
[ "$(jq -r '.signatureVersion' "$manifest")" = 6 ] || {
  printf 'check-module-signing: --v6 did not emit signature version 6\n' >&2
  exit 1
}
[ "$(jq -r '.packageFormat' "$manifest")" = 2 ] || {
  printf 'check-module-signing: --v6 did not emit packageFormat 2\n' >&2
  exit 1
}
printf '%s' "$(jq -r '.signature' "$manifest")" | base64 -d >"$tmp/signature-v6.der"

v6_files="$tmp/v6-files.json"
(
  cd "$package"
  find . -type f ! -name module.json -printf '%P\n' | LC_ALL=C sort |
    while IFS= read -r relative; do
      [ -n "$relative" ] || continue
      printf '%s\t%s\t%s\n' "$relative" \
        "$(sha256sum "$package/$relative" | cut -d' ' -f1)" \
        "$(wc -c <"$package/$relative" | tr -d '[:space:]')"
    done
) | jq -R -s '
  split("\n")
  | map(select(length > 0) | split("\t") | {path: .[0], sha256: .[1], bytes: (.[2] | tonumber)})
' >"$v6_files"

jq -e --slurpfile actual "$v6_files" '.files == $actual[0]' "$manifest" >/dev/null || {
  printf 'check-module-signing: --v6 manifest files do not match package files\n' >&2
  exit 1
}

canonical_v6() {
  local source=$1 target=$2
  jq '.files // []' "$source" >"$tmp/v6-source-files.json"
  rook_contract_gen signing-payload "$source" "$tmp/v6-source-files.json" \
    --signature-version 6 --output "$target"
}

canonical_v6 "$manifest" "$tmp/v6-payload"
openssl dgst -sha256 -verify "$tmp/public.pem" \
  -signature "$tmp/signature-v6.der" "$tmp/v6-payload" >/dev/null || {
  printf 'check-module-signing: signature does not verify over the v6 canonical JSON payload\n' >&2
  exit 1
}

jq '.permissions += ["extra"]' "$manifest" >"$tmp/tampered-v6-permissions.json"
canonical_v6 "$tmp/tampered-v6-permissions.json" "$tmp/tampered-v6-payload"
if openssl dgst -sha256 -verify "$tmp/public.pem" \
    -signature "$tmp/signature-v6.der" "$tmp/tampered-v6-payload" >/dev/null 2>&1; then
  printf 'check-module-signing: v6 signature accepted changed permissions\n' >&2
  exit 1
fi

jq '(.files[] | select(.path == "extra.txt") | .sha256) = "0000000000000000000000000000000000000000000000000000000000000000"' \
  "$manifest" >"$tmp/tampered-v6-files.json"
canonical_v6 "$tmp/tampered-v6-files.json" "$tmp/tampered-v6-files-payload"
if openssl dgst -sha256 -verify "$tmp/public.pem" \
    -signature "$tmp/signature-v6.der" "$tmp/tampered-v6-files-payload" >/dev/null 2>&1; then
  printf 'check-module-signing: v6 signature accepted changed file digests\n' >&2
  exit 1
fi

# Uppercase manifest sha256: signing must cover the lowercase digest the signer writes, so the
# payload still verifies when reconstructed from the signed manifest.
uppercase_sha=$(sha256sum "$package/Fixture.dll" | cut -d' ' -f1 | tr 'a-f' 'A-F')
jq --arg sha "$uppercase_sha" '.sha256 = $sha' "$manifest" >"$tmp/uppercase-v6.json"
mv "$tmp/uppercase-v6.json" "$manifest"
"$root/scripts/sign-module.sh" "$package" "$tmp/private.pem" --v6 >/dev/null
expected_sha=$(sha256sum "$package/Fixture.dll" | cut -d' ' -f1)
[ "$(jq -r '.sha256' "$manifest")" = "$expected_sha" ] || {
  printf 'check-module-signing: v6 signer did not write the lowercase entry digest\n' >&2
  exit 1
}
printf '%s' "$(jq -r '.signature' "$manifest")" | base64 -d >"$tmp/signature-v6-uppercase.der"
canonical_v6 "$manifest" "$tmp/v6-uppercase-payload"
openssl dgst -sha256 -verify "$tmp/public.pem" \
  -signature "$tmp/signature-v6-uppercase.der" "$tmp/v6-uppercase-payload" >/dev/null || {
  printf 'check-module-signing: uppercase manifest sha256 broke v6 verification parity\n' >&2
  exit 1
}

printf 'module signature payload OK\n'
