#!/usr/bin/env bash
# Stage an independent, single-generation Nightly feed. Never uses production secrets or publishes.
# Usage: workspace/with-build-lock.sh scripts/package-nightly-catalog.sh nightly-<stamp> <output>
set -euo pipefail
[[ $# == 2 && $1 =~ ^nightly-[0-9]{8}-[0-9]{6}$ && ! -e $2 ]] || exit 2
unset RL_UPDATE_SIGNING_KEY RL_UPDATE_PREVIOUS_SIGNING_KEY UPDATE_PREVIOUS_ANCHOR_SHA256 RL_UPDATE_PREVIOUS_ANCHOR_SHA256
root=$(cd "$(dirname "$0")/.." && pwd)
registry=${RookRegistryRoot:-$root/../rook-registry}
base=https://github.com/rookstudio/rook-registry/releases/download/$1
out=$(realpath -m "$2")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
umask 077
mkdir "$work/keys" "$work/feed"
feed=$work/feed
for role in registry module enrollment revocation update; do
    openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:prime256v1 -out "$work/keys/$role.pem"
    openssl pkey -in "$work/keys/$role.pem" -pubout -out "$feed/$role-public.pem"
done
# Keep the signed, relative registry beside its archives for offline validation before release.
"$root/scripts/build-nightly-catalog.sh" "$work/stage" "$work/keys"
child=$work/stage/registries/nightly
tar -xzf "$root/artifacts/rook-nightly-linux-x64.tar.gz" -C "$work" cli
"$work/cli/rl" --profile "$work/profile" --no-color module registry check "$child" \
    --trust-key "$feed/module-public.pem"
python3 "$registry/scripts/build-registry.py" --dir "$child" --name 'Rook Nightly' \
    --key "$work/keys/registry.pem" --package-base-url "$base" --out "$feed/registry.json"
jq -n --slurpfile registry "$feed/registry.json" --arg dir "$feed" \
    '[$registry[0].modules[].id] as $ids |
     # Enrollment covers descendants; listing both a parent and its child is invalid.
     [$ids[] as $id | $id | select(any($ids[]; . as $ns |
       ($id | startswith($ns + ".") or startswith($ns + "/"))) | not)] as $roots |
     {domains:[{domain:"rook",authority:"official",namespaces:$roots,
      publisherKeyFile:($dir+"/module-public.pem"),revocationKeyFile:($dir+"/revocation-public.pem")}]}' \
    >"$work/enrollment-config.json"
python3 "$registry/scripts/build-enrollment.py" --config "$work/enrollment-config.json" \
    --key "$work/keys/enrollment.pem" --out "$feed/enrollment.json"
generation=$(date +%s)
"$registry/scripts/build-revocations.sh" --key "$work/keys/revocation.pem" \
    --public-key "$feed/revocation-public.pem" --sequence "$generation" --expires-days 90 --out "$feed/revocations.json"
"$root/scripts/official-addons-inventory.sh" build --registry-root "$work/stage" \
    --host-release "$work/cli/release-inventory.json" --out "$work/snapshot" --channel nightly --generation "$generation" \
    --rid linux-x64 --module-trust-key "$feed/module-public.pem" --registry-trust-key "$feed/registry-public.pem" \
    --update-key "$work/keys/update.pem" --update-public-key "$feed/update-public.pem"
cp "$work/snapshot/official-addons/nightly/linux-x64/"inventory.v1.json{,.sig} "$feed/"
printf '%s\n' "$base/registry.json" >"$feed/source"
mkdir -p "$out/offline"
mv "$child/registry.json" "$child/packages" "$out/offline/"
mv "$feed" "$out/feed"
(cd "$out" && sha256sum feed/* offline/packages/*.tar.gz | sed 's|  .*/|  |' >SHA256SUMS)
