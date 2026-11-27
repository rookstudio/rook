#!/usr/bin/env bash
# Sign one module.json with an ECDSA P-256 key. The private key never enters the
# launcher; this script is a publisher-side helper.
set -euo pipefail
package="${1:-}"
key="${2:-}"
[ -d "$package" ] && [ -f "$package/module.json" ] && [ -f "$key" ] || {
  printf 'Usage: %s <package-directory> <ec-private-key.pem>\n' "$0" >&2
  exit 1
}
id=$(jq -r '.id' "$package/module.json")
version=$(jq -r '.version // "0.0.0"' "$package/module.json")
minimum=$(jq -r '.minHostApi // 1' "$package/module.json")
assembly=$(jq -r '.assembly' "$package/module.json")
[ -f "$package/$assembly" ] || {
  printf 'Assembly %s is missing from %s\n' "$assembly" "$package" >&2
  exit 1
}
sha=$(sha256sum "$package/$assembly" | cut -d' ' -f1)
permissions=$(jq -r '(.permissions // []) | sort | join(",")' "$package/module.json")
payload=$(mktemp)
trap 'rm -f "$payload" "${payload}.sig"' EXIT
printf '%s\n%s\n%s\n%s\n%s\n' "$id" "$version" "$sha" "$minimum" "$permissions" >"$payload"
openssl dgst -sha256 -sign "$key" -out "${payload}.sig" "$payload"
signature=$(base64 -w0 "${payload}.sig")
jq --arg sha "$sha" --arg signature "$signature" \
  '.sha256 = $sha | .signature = $signature | .signatureAlgorithm = "ecdsa-p256-sha256"' \
  "$package/module.json" >"$package/module.json.new"
mv "$package/module.json.new" "$package/module.json"
printf 'Signed %s %s (%s)\n' "$id" "$version" "$sha"
