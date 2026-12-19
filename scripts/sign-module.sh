#!/usr/bin/env bash
# Sign one module.json with an ECDSA P-256 key. The private key never enters the
# launcher; this script is a publisher-side helper.
#
# Contract 5 accepts only signature version 6: the domain-separated canonical JSON
# descriptor over package format 2, the manifest declarations, dependency graph,
# routes/schemas/exports/imports/scopes/limits and every covered file's path, byte size
# and SHA-256. Earlier line-oriented versions are refused by the signer and launcher.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# shellcheck source=lib/contract-gen.sh
. "$root/scripts/lib/contract-gen.sh"

usage() {
  printf 'Usage: %s <package-directory> <ec-private-key.pem> [--v6]\n' "$0" >&2
}

positional=()
for argument in "$@"; do
  case "$argument" in
    --v6) ;;
    --v1|--v2|--v3|--v4|--v5)
      printf 'sign-module: legacy signature payload %s is refused; contract 5 accepts only --v6\n' \
        "$argument" >&2
      exit 2
      ;;
    --help|-h) usage; exit 0 ;;
    -*) printf 'sign-module: unknown option %s\n' "$argument" >&2; usage; exit 2 ;;
    *) positional+=("$argument") ;;
  esac
done
package="${positional[0]:-}"
key="${positional[1]:-}"
[ "${#positional[@]}" -eq 2 ] && [ -d "$package" ] && [ -f "$package/module.json" ] \
  && [ -f "$key" ] || {
  usage
  exit 1
}

# An official module key is release-environment material. Refuse it from a developer shell
# unless the operator explicitly acknowledges a manual release; generated drill keys are allowed.
official_module=4d441e2f5f99e67aac00bc0c2cc6d7c5573899c7ac80a1c6434cac9a93ee5dca
module_sha=$(openssl pkey -in "$key" -pubout 2>/dev/null | sha256sum | awk '{print $1}')
if [ "$module_sha" = "$official_module" ] && [ "${GITHUB_ACTIONS:-}" != true ] \
    && [ "${RL_RELEASE_SIGNING:-}" != 1 ]; then
  printf 'sign-module: refusing the official module key outside CI; set RL_RELEASE_SIGNING=1 for an explicit manual release\n' >&2
  exit 1
fi

id=$(jq -r '.id' "$package/module.json")
version=$(jq -r '.version // "0.0.0"' "$package/module.json")
assembly=$(jq -r '.assembly' "$package/module.json")
[ -f "$package/$assembly" ] || {
  printf 'Assembly %s is missing from %s\n' "$assembly" "$package" >&2
  exit 1
}
sha=$(sha256sum "$package/$assembly" | cut -d' ' -f1)

payload=$(mktemp)
trap 'rm -f "$payload" "${payload}.sig" "${payload}.files" "${payload}.files.json"' EXIT

files_tsv="${payload}.files"
: >"$files_tsv"
(
  cd "$package"
  find . -type f ! -name module.json -printf '%P\n'
) | LC_ALL=C sort | while IFS= read -r relative; do
  [ -n "$relative" ] || continue
  digest=$(sha256sum "$package/$relative" | cut -d' ' -f1)
  bytes=$(wc -c <"$package/$relative" | tr -d '[:space:]')
  printf '%s\t%s\t%s\n' "$relative" "$digest" "$bytes" >>"$files_tsv"
done
[ -s "$files_tsv" ] || {
  printf 'No files to sign in %s\n' "$package" >&2
  exit 1
}
grep -qxF "$assembly"$'\t'"$sha"$'\t'"$(wc -c <"$package/$assembly" | tr -d '[:space:]')" "$files_tsv" || {
  printf 'Entry assembly %s is not in the generated file list\n' "$assembly" >&2
  exit 1
}
jq -R -s '
  split("\n")
  | map(select(length > 0) | split("\t") | {path: .[0], sha256: .[1], bytes: (.[2] | tonumber)})
' "$files_tsv" >"${payload}.files.json"
rook_contract_gen signing-payload \
  "$package/module.json" "${payload}.files.json" \
  --signature-version 6 --output "$payload"

openssl dgst -sha256 -sign "$key" -out "${payload}.sig" "$payload"
signature=$(base64 -w0 "${payload}.sig")

jq --arg sha "$sha" --arg signature "$signature" \
  --argjson files "$(cat "${payload}.files.json")" \
  '.sha256 = $sha
   | .signature = $signature
   | .signatureAlgorithm = "ecdsa-p256-sha256"
   | .signatureVersion = 6
   | .packageFormat = 2
   | .files = $files' \
  "$package/module.json" >"$package/module.json.new"
mv "$package/module.json.new" "$package/module.json"
printf 'Signed %s %s (%s, signature version 6)\n' "$id" "$version" "$sha"
