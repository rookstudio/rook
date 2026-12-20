#!/usr/bin/env bash
# Hermetic end-to-end check of the production official add-on pipeline and admission path.
#
# With throwaway ECDSA P-256 keys and the local sample module it:
#   * publishes, strips, signs and archives a schema-5/package-2/signature-6 module;
#   * builds and signs a schema-3 child registry and schema-2 root index (with the real
#     rook-registry builders) and runs the native publication gate;
#   * builds, signs and verifies an update-key-authorized official-addons inventory using the
#     exact staged-package allowlist and a valid host release inventory;
#   * proves the real launcher CLI refreshes the signed feed, installs the approved package from
#     the signed registry into the host-owned content-addressed official store, and activates it;
#   * proves tampered packages/inventories/signatures, expired snapshots, RID mismatches and
#     missing enrollment/update authority fail closed without admitting the add-on.
#
# Nothing touches the network or a production key; all temporary artifacts are removed.
set -euo pipefail

cd "$(dirname "$0")/.."
rook_root=$(pwd)
rl=${RL_BINARY:-$rook_root/artifacts/rl-publish/rl}
registry_root=${RookRegistryRoot:-$rook_root/../rook-registry}
tool=${RL_RELEASE_INVENTORY_TOOL:-}

skip() {
    printf 'SKIP official addons check: %s\n' "$1"
    exit 2
}
fail() {
    printf 'official addons check: %s\n' "$1" >&2
    exit 1
}

[ -x "$rl" ] || skip "no executable rl at $rl (set RL_BINARY or build artifacts/rl-publish/rl)"
for command in openssl python3 jq dotnet tar sha256sum cmp; do
    command -v "$command" >/dev/null || skip "$command is not installed"
done
[ -f "$registry_root/scripts/build-registry-set.py" ] || skip \
    "registry builder not found at $registry_root (set RookRegistryRoot)"
[ -f "$registry_root/scripts/build-enrollment.py" ] || skip "enrollment builder not found at $registry_root"
[ -f "$registry_root/scripts/build-revocations.sh" ] || skip "revocation builder not found at $registry_root"
[ -f "$rook_root/samples/Re.Sample.ExternalModule/Re.Sample.ExternalModule.csproj" ] || skip \
    "sample module project is missing"

case "$(uname -s):$(uname -m)" in
    Linux:x86_64) host_rid=linux-x64 ;;
    Linux:aarch64|Linux:arm64) host_rid=linux-arm64 ;;
    Darwin:x86_64) host_rid=osx-x64 ;;
    Darwin:arm64) host_rid=osx-arm64 ;;
    *) skip "official-addon admission is probed only on supported host RIDs" ;;
esac
rid=${RID:-$host_rid}
[ "$rid" = "$host_rid" ] || fail \
    "RID='$rid' does not match this host RID '$host_rid'; the signed snapshot is RID-bound"

base_modules="$(dirname "$rl")/modules"
[ -d "$base_modules" ] || skip \
    "the launcher base modules are missing beside $rl (expected $(dirname "$rl")/modules)"

work=$(mktemp -d "${TMPDIR:-/tmp}/rook-official-addons-e2e.XXXXXX")
cleanup() {
    if [ -n "${daemon_started:-}" ]; then
        env HOME="$work/home" XDG_DATA_HOME="$work/data-daemon" \
            XDG_CONFIG_HOME="$work/config" XDG_CACHE_HOME="$work/cache" \
            XDG_RUNTIME_DIR="$work/runtime" "$rl" daemon stop >/dev/null 2>&1 || true
    fi
    rm -rf "$work"
}
trap cleanup EXIT

if [ -z "$tool" ]; then
    for candidate in \
        "$rook_root/tools/Re.ReleaseInventory/bin/Release/net10.0/Re.ReleaseInventory.dll" \
        "$rook_root/tools/Re.ReleaseInventory/bin/Debug/net10.0/Re.ReleaseInventory.dll"; do
        if [ -f "$candidate" ]; then
            tool=$candidate
            break
        fi
    done
fi
if [ -z "$tool" ] || [ ! -f "$tool" ]; then
    tool_dir="$work/release-inventory"
    mkdir -p "$tool_dir"
    if [ -x "$rook_root/workspace/with-build-lock.sh" ]; then
        (cd "$rook_root" && ./workspace/with-build-lock.sh dotnet build \
            tools/Re.ReleaseInventory/Re.ReleaseInventory.csproj \
            --configuration Release --nologo -v:minimal \
            --artifacts-path "$tool_dir/artifacts" >/dev/null) ||
            fail "could not build tools/Re.ReleaseInventory into the isolated temp directory"
    else
        (cd "$rook_root" && dotnet build \
            tools/Re.ReleaseInventory/Re.ReleaseInventory.csproj \
            --configuration Release --nologo -v:minimal \
            --artifacts-path "$tool_dir/artifacts" >/dev/null) ||
            fail "could not build tools/Re.ReleaseInventory into the isolated temp directory"
    fi
    tool=$(find "$tool_dir/artifacts/bin" -type f -name Re.ReleaseInventory.dll -print -quit 2>/dev/null || true)
    if [ -z "$tool" ]; then
        tool=$(find "$tool_dir" -type f -path '*/bin/*' -name Re.ReleaseInventory.dll -print -quit)
    fi
fi
[ -n "$tool" ] && [ -f "$tool" ] || fail "Re.ReleaseInventory tool is missing"
tool=$(realpath "$tool")

mkdir -p "$work/keys" "$work/home" "$work/state" "$work/config" \
    "$work/cache" "$work/runtime" "$work/host" "$work/registry" \
    "$work/publish" "$work/stage/modules/external-sample" "$work/data"
chmod 700 "$work/runtime"

gen_key() {
    local name=$1
    openssl ecparam -name prime256v1 -genkey -noout -out "$work/keys/$name-private.pem" 2>/dev/null ||
        fail "could not generate $name key"
    openssl pkey -in "$work/keys/$name-private.pem" -pubout -out "$work/keys/$name-public.pem" 2>/dev/null ||
        fail "could not derive $name public key"
}
for key in module registry update update-previous enrollment revocation wrong-update; do
    gen_key "$key"
done

time_iso() {
    python3 - "$1" <<'PY'
import sys
from datetime import datetime, timedelta, timezone

value = datetime.now(timezone.utc) + timedelta(seconds=int(sys.argv[1]))
print(value.strftime("%Y-%m-%dT%H:%M:%S") + f".{value.microsecond:06d}0Z")
PY
}
issued_ago=$(time_iso -3600)
enrollment_issued=$(time_iso -3600)
enrollment_expires=$(time_iso 172800)
revocation_issued=$(time_iso -3600)
inv_issued=$(time_iso -1800)
inv_expires=$(time_iso 172800)
expired_issued=$(time_iso -10800)
expired_expires=$(time_iso -3600)
registry_issued=$(time_iso -600)

# 1. Package and sign the local sample module in a staging tree.
dotnet publish "$rook_root/samples/Re.Sample.ExternalModule/Re.Sample.ExternalModule.csproj" \
    --configuration Release --self-contained false --runtime "$rid" \
    -p:DebugType=None -p:DebugSymbols=false --output "$work/publish" --nologo -v:minimal \
    >"$work/publish.log" 2>&1 || {
    cat "$work/publish.log" >&2
    fail "could not build the sample module"
}
cp -a "$work/publish/." "$work/stage/modules/external-sample/"
find "$work/stage/modules/external-sample" -type f \
    \( -name '*.pdb' -o -name '*.xml' \) -delete
jq -n --arg version "1.4.0" \
    '{schemaVersion:5, packageFormat:2, kind:"extension", distribution:"registry",
      version:$version, id:"external-sample", assembly:"Re.Sample.ExternalModule.dll",
      entry:"Re.Sample.ExternalModule.ExternalModule", minHostApi:5,
      capabilities:["sample:official-addon"]}' \
    >"$work/stage/modules/external-sample/module.json"
"$rook_root/scripts/check-module-provenance.sh" --strip "$work/stage" >/dev/null ||
    fail "module provenance strip failed"
"$rook_root/scripts/sign-module.sh" "$work/stage/modules/external-sample" \
    "$work/keys/module-private.pem" >/dev/null || fail "sample module signing failed"
jq -e '.signatureVersion == 6 and .signatureAlgorithm == "ecdsa-p256-sha256"
    and (.signature | length) > 10' \
    "$work/stage/modules/external-sample/module.json" >/dev/null ||
    fail "sample module was not signed with signature version 6"

archive="$work/registry/registries/external-sample/packages/external-sample-1.4.0.tar.gz"
mkdir -p "$(dirname "$archive")" "$work/registry/registries/external-sample/modules" \
    "$work/registry/scripts"
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
    -C "$work/stage/modules" -czf "$archive" external-sample
cp "$registry_root/scripts/build-registry.py" "$work/registry/scripts/build-registry.py"

jq -n '{id:"external-sample", displayName:"External sample", publisher:"Rook Studio",
    tier:"official", enabled:true, tags:["sample","official"],
    homepage:"https://github.com/rookstudio/rook-registry"}' \
    >"$work/registry/registries/external-sample/source.json"
jq -n --arg url "packages/external-sample-1.4.0.tar.gz" \
    '{id:"external-sample", version:"1.4.0", kind:"extension",
      displayName:"External sample", summary:"Hermetic official add-on admission fixture.",
      package:{url:$url}, optional:true, default:false, group:"providers",
      tags:["sample","official"], license:"MPL-2.0", minHostApi:5}' \
    >"$work/registry/registries/external-sample/modules/external-sample.json"

mkdir -p "$work/registry/registries/dev/modules" \
    "$work/registry/registries/dev/packages"
cat >"$work/registry/registries/dev/source.json" <<'JSON'
{
  "id": "dev",
  "displayName": "Developer tools",
  "publisher": "Rook Studio",
  "tier": "official",
  "enabled": false,
  "channel": "developer",
  "developerOnly": true,
  "tags": ["developer"],
  "homepage": "https://github.com/rookstudio/rook-registry"
}
JSON
cat >"$work/registry/registries/dev/modules/dev.json" <<'JSON'
{
  "id": "dev",
  "version": "0.1.0-pre",
  "kind": "extension",
  "displayName": "Developer tools",
  "summary": "Disabled developer fixture that must never enter the official allowlist.",
  "package": {"url": "packages/dev-0.1.0-pre.tar.gz"},
  "minHostApi": 5,
  "license": "MPL-2.0"
}
JSON
printf 'developer fixture\n' >"$work/registry/registries/dev/packages/dev-0.1.0-pre.tar.gz"

python3 "$registry_root/scripts/build-registry.py" \
    --dir "$work/registry/registries/external-sample" --name "External sample registry" \
    --issued-at "$registry_issued" --expires-days 30 \
    --key "$work/keys/registry-private.pem" >/dev/null ||
    fail "could not build/sign the schema-3 child registry"
python3 "$registry_root/scripts/build-registry-set.py" --root "$work/registry" \
    --name "Rook sample registries" --issued-at "$registry_issued" --expires-days 30 \
    --key "$work/keys/registry-private.pem" >/dev/null ||
    fail "could not build/sign the root index"
jq -e '.schemaVersion == 2 and (.registries | length) == 1' "$work/registry/index.json" >/dev/null ||
    fail "root index does not route exactly the fixture registry"
jq -e '.schemaVersion == 3 and (.modules | length) == 1' \
    "$work/registry/registries/external-sample/registry.json" >/dev/null ||
    fail "child registry is not schema 3"
[ ! -e "$work/registry/registries/dev/registry.json" ] ||
    fail "registry builder produced a disabled developer child registry"
rm -rf "$work/registry/scripts"

# Native publication gate and signed registry verification before the inventory is built.
if ! RL_REGISTRY_TRUST_KEY="$work/keys/registry-public.pem" \
    "$rl" module registry check "$work/registry/registries/external-sample" \
    --trust-key "$work/keys/module-public.pem" >"$work/native-check.log" 2>&1; then
    cat "$work/native-check.log" >&2
    fail "sample package failed the native publication gate"
fi
if ! RL_REGISTRY_TRUST_KEY="$work/keys/registry-public.pem" \
    "$rl" module registry verify --registry "$work/registry/index.json" >"$work/registry-verify.log" 2>&1; then
    cat "$work/registry-verify.log" >&2
    fail "signed sample registry failed verification"
fi

# 2. Valid host release inventory for the bundled base modules beside rl.
cp -a "$base_modules" "$work/host/modules"
dotnet "$tool" build "$work/host/modules" "official-addon-host" "$rid" \
    "$work/host-release-inventory.json" >/dev/null ||
    fail "could not generate the host release inventory"
dotnet "$tool" verify "$work/host-release-inventory.json" "$work/host/modules" >/dev/null ||
    fail "host release inventory does not match the bundled base modules"

# 3. Signed enrollment and revocation documents for the same RID/host trust domain.
cat >"$work/enrollment-config.json" <<JSON
{
  "issuedAt": "$enrollment_issued",
  "expiresAt": "$enrollment_expires",
  "domains": [
    {
      "domain": "rook",
      "authority": "official",
      "namespaces": ["external-sample"],
      "publisherKeyFile": "$work/keys/module-public.pem",
      "revocationKeyFile": "$work/keys/revocation-public.pem"
    }
  ]
}
JSON
python3 "$registry_root/scripts/build-enrollment.py" \
    --config "$work/enrollment-config.json" \
    --key "$work/keys/enrollment-private.pem" \
    --out "$work/enrollment.json" >/dev/null ||
    fail "could not build the signed enrollment statement"
"$registry_root/scripts/build-revocations.sh" \
    --key "$work/keys/revocation-private.pem" \
    --public-key "$work/keys/revocation-public.pem" \
    --domain rook --sequence 1 --issued-at "$revocation_issued" --expires-days 30 \
    --out "$work/revocations.json" >/dev/null ||
    fail "could not build the signed revocation document"

# 4. Build/sign/verify the official-addons inventory with the update-role key.
inventory_tool="$rook_root/scripts/official-addons-inventory.sh"
build_inventory_at() {
    local registry_root_path=$1 out_dir=$2 generation=$3 update_key=$4 update_public=$5
    shift 5
    "$inventory_tool" build \
        --registry-root "$registry_root_path" \
        --host-release "$work/host-release-inventory.json" \
        --out "$out_dir" \
        --channel stable \
        --generation "$generation" \
        --issued-at "$inv_issued" --expires-at "$inv_expires" \
        --rid "$rid" \
        --module-trust-key "$work/keys/module-public.pem" \
        --registry-trust-key "$work/keys/registry-public.pem" \
        --update-key "$update_key" \
        --update-public-key "$update_public" \
        --tool "$tool" \
        "$@"
}
build_inventory() {
    local out_dir=$1 generation=$2 update_key=$3 update_public=$4
    shift 4
    build_inventory_at "$work/registry" "$out_dir" "$generation" "$update_key" \
        "$update_public" "$@"
}
build_inventory "$work/published" 1 "$work/keys/update-private.pem" \
    "$work/keys/update-public.pem" >/dev/null ||
    fail "could not build/sign the official-addons inventory"
inventory_path_rel="official-addons/stable/$rid/inventory.v1.json"
inventory="$work/published/$inventory_path_rel"
[ -s "$inventory" ] && [ -s "$inventory.sig" ] || fail "official-addons inventory or signature is missing"
jq -e --arg rid "$rid" '.rid == $rid and .channel == "stable" and .generation == 1
    and (.entries | length) == 1 and .entries[0].id == "external-sample"
    and .entries[0].role == "official-addon" and .entries[0].version == "1.4.0"' \
    "$inventory" >/dev/null || fail "official-addons inventory does not describe the sample module"
"$inventory_tool" verify --inventory "$inventory" --registry-root "$work/registry" \
    --host-release "$work/host-release-inventory.json" --rid "$rid" \
    --module-trust-key "$work/keys/module-public.pem" \
    --registry-trust-key "$work/keys/registry-public.pem" \
    --update-public-key "$work/keys/update-public.pem" --tool "$tool" >/dev/null ||
    fail "official-addons inventory failed independent verification"
if grep -R -I -l -- 'PRIVATE KEY' "$work/published" >/dev/null 2>&1; then
    fail "private key material leaked into the published inventory"
fi

# Relative key/input paths must be canonicalized before any sibling subshell or cd.
if ! (
    cd "$work" && "$inventory_tool" build \
        --registry-root registry --host-release host-release-inventory.json \
        --out relative-output --channel stable --generation 1 \
        --issued-at "$inv_issued" --expires-at "$inv_expires" --rid "$rid" \
        --module-trust-key keys/module-public.pem \
        --registry-trust-key keys/registry-public.pem \
        --update-key keys/update-private.pem \
        --update-public-key keys/update-public.pem --tool "$tool"
) >"$work/relative-keys.log" 2>&1; then
    cat "$work/relative-keys.log" >&2
    fail "inventory builder rejected relative key paths"
fi
[ -s "$work/relative-output/$inventory_path_rel" ] ||
    fail "relative key path build did not publish the inventory"

# Rotation shape: previous-key .sig plus current-key .sig.next, both verifying under their anchors.
build_inventory "$work/published-rotation" 2 "$work/keys/update-private.pem" \
    "$work/keys/update-public.pem" \
    --update-previous-key "$work/keys/update-previous-private.pem" \
    --update-previous-public-key "$work/keys/update-previous-public.pem" >/dev/null ||
    fail "could not build the rotation-signed official-addons inventory"
rot_inventory="$work/published-rotation/$inventory_path_rel"
[ -s "$rot_inventory.sig" ] && [ -s "$rot_inventory.sig.next" ] ||
    fail "rotation inventory did not write .sig and .sig.next"
verify_rotation_at() {
    local target=$1
    "$inventory_tool" verify --inventory "$target" --registry-root "$work/registry" \
        --host-release "$work/host-release-inventory.json" --rid "$rid" \
        --module-trust-key "$work/keys/module-public.pem" \
        --registry-trust-key "$work/keys/registry-public.pem" \
        --update-public-key "$work/keys/update-public.pem" \
        --update-previous-public-key "$work/keys/update-previous-public.pem" --tool "$tool"
}
verify_rotation_at "$rot_inventory" >/dev/null ||
    fail "rotation inventory did not verify with current and previous anchors"

# Rotation verification is role-bound: both signatures are required, .sig belongs to the previous
# anchor and .sig.next to the current anchor, and identical anchors are refused.
cp -a "$work/published-rotation" "$work/reject-next-missing"
rm -f "$work/reject-next-missing/$inventory_path_rel.sig.next"
if verify_rotation_at "$work/reject-next-missing/$inventory_path_rel" \
    >"$work/reject-next-missing.log" 2>&1; then
    fail "rotation verification accepted a missing .sig.next"
fi
grep -Eiq 'next|missing' "$work/reject-next-missing.log" || {
    cat "$work/reject-next-missing.log" >&2
    fail "missing .sig.next refusal did not name the missing rotation signature"
}
cp -a "$work/published-rotation" "$work/reject-swapped"
mv "$work/reject-swapped/$inventory_path_rel.sig" "$work/reject-swapped/$inventory_path_rel.sig.current"
mv "$work/reject-swapped/$inventory_path_rel.sig.next" "$work/reject-swapped/$inventory_path_rel.sig"
mv "$work/reject-swapped/$inventory_path_rel.sig.current" "$work/reject-swapped/$inventory_path_rel.sig.next"
if verify_rotation_at "$work/reject-swapped/$inventory_path_rel" \
    >"$work/reject-swapped.log" 2>&1; then
    fail "rotation verification accepted swapped .sig/.sig.next roles"
fi
grep -Eiq 'signature|previous|current' "$work/reject-swapped.log" || {
    cat "$work/reject-swapped.log" >&2
    fail "swapped rotation signatures were not rejected for signature roles"
}
if build_inventory "$work/reject-identical-rotation" 3 \
    "$work/keys/update-private.pem" "$work/keys/update-public.pem" \
    --update-previous-key "$work/keys/update-private.pem" \
    --update-previous-public-key "$work/keys/update-public.pem" \
    >"$work/reject-identical-rotation.log" 2>&1; then
    fail "rotation builder accepted identical current and previous update keys"
fi
grep -Eiq 'distinct' "$work/reject-identical-rotation.log" || {
    cat "$work/reject-identical-rotation.log" >&2
    fail "identical rotation keys did not fail for distinctness"
}
if "$inventory_tool" verify --inventory "$rot_inventory" --registry-root "$work/registry" \
    --host-release "$work/host-release-inventory.json" --rid "$rid" \
    --module-trust-key "$work/keys/module-public.pem" \
    --registry-trust-key "$work/keys/registry-public.pem" \
    --update-public-key "$work/keys/update-public.pem" \
    --update-previous-public-key "$work/keys/update-public.pem" --tool "$tool" \
    >"$work/reject-identical-verify.log" 2>&1; then
    fail "rotation verifier accepted identical current and previous update anchors"
fi
grep -Eiq 'distinct' "$work/reject-identical-verify.log" || {
    cat "$work/reject-identical-verify.log" >&2
    fail "identical rotation anchors did not fail for distinctness during verification"
}

# 5. Fail-closed producer cases.
if build_inventory "$work/reject-wrong-key" 1 "$work/keys/update-private.pem" \
    "$work/keys/wrong-update-public.pem" >"$work/reject-wrong-key.log" 2>&1; then
    fail "inventory builder accepted an update key that does not match its anchor"
fi
if build_inventory "$work/reject-missing-key" 1 "$work/keys/missing.pem" \
    "$work/keys/update-public.pem" >"$work/reject-missing-key.log" 2>&1; then
    fail "inventory builder accepted a missing update key"
fi
if "$inventory_tool" build --registry-root "$work/registry" \
    --host-release "$work/host-release-inventory.json" --out "$work/reject-rid-mismatch" \
    --channel stable --generation 1 --issued-at "$inv_issued" --expires-at "$inv_expires" \
    --rid win-x64 --module-trust-key "$work/keys/module-public.pem" \
    --registry-trust-key "$work/keys/registry-public.pem" \
    --update-key "$work/keys/update-private.pem" \
    --update-public-key "$work/keys/update-public.pem" --tool "$tool" \
    >"$work/reject-rid-mismatch.log" 2>&1; then
    fail "inventory builder accepted a host release inventory for the wrong RID"
fi
cp -a "$work/registry" "$work/reject-registry"
rm -f "$work/reject-registry/registries/external-sample/packages/external-sample-1.4.0.tar.gz"
if "$inventory_tool" build --registry-root "$work/reject-registry" \
    --host-release "$work/host-release-inventory.json" --out "$work/reject-missing-archive" \
    --channel stable --generation 1 --issued-at "$inv_issued" --expires-at "$inv_expires" \
    --rid "$rid" --module-trust-key "$work/keys/module-public.pem" \
    --registry-trust-key "$work/keys/registry-public.pem" \
    --update-key "$work/keys/update-private.pem" \
    --update-public-key "$work/keys/update-public.pem" --tool "$tool" \
    >"$work/reject-missing-archive.log" 2>&1; then
    fail "inventory builder accepted a missing staged package archive"
fi
mkdir -p "$work/reject-missing-signature/$(dirname "$inventory_path_rel")"
cp "$inventory" "$work/reject-missing-signature/$inventory_path_rel"
if "$inventory_tool" verify \
    --inventory "$work/reject-missing-signature/$inventory_path_rel" \
    --registry-root "$work/registry" --host-release "$work/host-release-inventory.json" \
    --rid "$rid" --module-trust-key "$work/keys/module-public.pem" \
    --registry-trust-key "$work/keys/registry-public.pem" \
    --update-public-key "$work/keys/update-public.pem" --tool "$tool" \
    >"$work/reject-missing-signature.log" 2>&1; then
    fail "inventory verifier accepted a missing detached signature"
fi

# Negative allowlist/inventory cases: unsafe archives, forged package and child-registry
# signatures, reserved host ids and disabled developer sources.
rebuild_child_registry() {
    local tree=$1 registry_id=${2:-external-sample}
    python3 "$registry_root/scripts/build-registry.py" \
        --dir "$tree/registries/$registry_id" --name "$registry_id registry" \
        --issued-at "$registry_issued" --expires-days 30 \
        --key "$work/keys/registry-private.pem" >/dev/null ||
        fail "could not rebuild the mutated child registry '$registry_id'"
}
expect_inventory_tree_failure() {
    local label=$1 tree=$2 expected=$3 slug=$4
    local out="$work/reject-$slug" log="$work/reject-$slug.log"
    if build_inventory_at "$tree" "$out" 1 "$work/keys/update-private.pem" \
        "$work/keys/update-public.pem" >"$log" 2>&1; then
        fail "$label was accepted by the inventory builder"
    fi
    grep -Eiq -- "$expected" "$log" || {
        cat "$log" >&2
        fail "$label did not fail with '$expected'"
    }
    [ ! -e "$out" ] || fail "$label wrote an inventory output"
}
make_malicious_registry() {
    local mode=$1 target="$work/registry-$1"
    rm -rf "$target"
    cp -a "$work/registry" "$target"
    python3 - "$work/registry/registries/external-sample/packages/external-sample-1.4.0.tar.gz" \
        "$target/registries/external-sample/packages/external-sample-1.4.0.tar.gz" \
        "$work/stage/modules/external-sample/module.json" "$mode" <<'PY'
import io
import sys
import tarfile
from pathlib import Path

source, destination, manifest_path, mode = sys.argv[1:5]
files = {}
with tarfile.open(source, "r:gz") as archive:
    for member in archive.getmembers():
        if member.isfile():
            files[member.name] = archive.extractfile(member).read()
manifest = Path(manifest_path).read_bytes()
files["external-sample/module.json"] = manifest
with tarfile.open(destination, "w:gz") as archive:
    def add_file(name, data):
        info = tarfile.TarInfo(name)
        info.size = len(data)
        info.mode = 0o644
        archive.addfile(info, io.BytesIO(data))
    for name, data in sorted(files.items()):
        add_file(name, data)
    if mode == "traversal":
        add_file("external-sample/../evil.txt", b"escape\n")
    elif mode == "symlink":
        info = tarfile.TarInfo("external-sample/link")
        info.type = tarfile.SYMTYPE
        info.linkname = "module.json"
        info.mode = 0o777
        archive.addfile(info)
    elif mode == "duplicate":
        add_file("external-sample/module.json", manifest)
    else:
        raise SystemExit(f"unknown archive mutation {mode}")
PY
    rebuild_child_registry "$target"
}
for mode in traversal symlink duplicate; do
    make_malicious_registry "$mode"
    expect_inventory_tree_failure "malicious archive ($mode)" \
        "$work/registry-$mode" 'unsafe|link|regular file|repeat|duplicate' "$mode"
done

cp -a "$work/registry" "$work/registry-forged-package"
python3 - "$work/registry-forged-package/registries/external-sample/packages/external-sample-1.4.0.tar.gz" <<'PY'
import json
import tarfile
import tempfile
import sys
from pathlib import Path

archive_path = Path(sys.argv[1])
with tempfile.TemporaryDirectory() as temporary:
    root = Path(temporary)
    with tarfile.open(archive_path, "r:gz") as archive:
        archive.extractall(root, filter="data")
    manifest_path = root / "external-sample" / "module.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    signature = manifest.get("signature", "")
    manifest["signature"] = ("A" if not signature.startswith("A") else "B") + signature[1:]
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    with tarfile.open(archive_path, "w:gz") as archive:
        archive.add(root / "external-sample", arcname="external-sample")
PY
rebuild_child_registry "$work/registry-forged-package"
expect_inventory_tree_failure "forged package signature" \
    "$work/registry-forged-package" 'signature|must carry a valid signature-version-6' forged-package

cp -a "$work/registry" "$work/registry-tampered-child"
python3 - "$work/registry-tampered-child/registries/external-sample/registry.json" <<'PY'
import json
import sys
from pathlib import Path

path = Path(sys.argv[1])
document = json.loads(path.read_text(encoding="utf-8"))
signature = document.get("signature", "")
document["signature"] = ("A" if not signature.startswith("A") else "B") + signature[1:]
path.write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8")
PY
expect_inventory_tree_failure "tampered child registry signature" \
    "$work/registry-tampered-child" 'child registry signature|signature' tampered-child
if "$inventory_tool" verify --inventory "$inventory" \
    --registry-root "$work/registry-tampered-child" \
    --host-release "$work/host-release-inventory.json" --rid "$rid" \
    --module-trust-key "$work/keys/module-public.pem" \
    --registry-trust-key "$work/keys/registry-public.pem" \
    --update-public-key "$work/keys/update-public.pem" --tool "$tool" \
    >"$work/reject-tampered-child-verify.log" 2>&1; then
    fail "inventory verifier accepted a tampered child registry"
fi

cp -a "$work/registry" "$work/registry-reserved"
rm -rf "$work/registry-reserved/registries/external-sample"
mkdir -p "$work/registry-reserved/registries/library/modules" \
    "$work/registry-reserved/registries/library/packages"
jq -n '{id:"library", displayName:"Reserved collision", publisher:"Rook Studio",
    tier:"official", enabled:true, tags:["library"],
    homepage:"https://github.com/rookstudio/rook-registry"}' \
    >"$work/registry-reserved/registries/library/source.json"
jq -n --arg url "packages/library-1.4.0.tar.gz" \
    '{id:"library", version:"1.4.0", kind:"extension",
      displayName:"Reserved collision", summary:"Reserved host id fixture.",
      package:{url:$url}, optional:true, default:false, group:"providers",
      tags:["library"], license:"MPL-2.0", minHostApi:5}' \
    >"$work/registry-reserved/registries/library/modules/library.json"
cp "$work/registry/registries/external-sample/packages/external-sample-1.4.0.tar.gz" \
    "$work/registry-reserved/registries/library/packages/library-1.4.0.tar.gz"
rebuild_child_registry "$work/registry-reserved" library
expect_inventory_tree_failure "reserved host id collision" \
    "$work/registry-reserved" 'reserved' reserved

cp -a "$work/registry" "$work/registry-enabled-dev"
jq '.enabled = true' "$work/registry-enabled-dev/registries/dev/source.json" \
    >"$work/registry-enabled-dev/registries/dev/source.json.tmp"
mv "$work/registry-enabled-dev/registries/dev/source.json.tmp" \
    "$work/registry-enabled-dev/registries/dev/source.json"
expect_inventory_tree_failure "enabled developer registry" \
    "$work/registry-enabled-dev" 'developer.*disabled|disabled' enabled-dev

# Isolated default-temp-root edge: with TMPDIR unset and inputs outside the temp root, /tmp and
# /var/tmp must still be rejected, while a path inside the temp root remains allowed.
for temp_probe in /tmp /var/tmp; do
    if env -u TMPDIR python3 "$rook_root/scripts/path-safety.py" --label "tmp-edge" \
        --output "$temp_probe" --cwd "$rook_root" --protect "$rook_root" \
        --input "$registry_root" >"$work/tmp-edge.log" 2>&1; then
        fail "path safety accepted default temp root $temp_probe with TMPDIR unset"
    fi
    grep -Eiq 'protected path|must not' "$work/tmp-edge.log" || {
        cat "$work/tmp-edge.log" >&2
        fail "default temp root $temp_probe was rejected for an unrelated reason"
    }
done
tmp_allowed=$(env -u TMPDIR python3 "$rook_root/scripts/path-safety.py" --label "tmp-edge" \
    --output "$work/tmp-edge-allowed" --cwd "$rook_root" --protect "$rook_root" \
    --input "$registry_root") || fail "path safety rejected an output inside the temp root"
[ "$tmp_allowed" = "$(realpath -m "$work/tmp-edge-allowed")" ] ||
    fail "path safety did not print the canonical temp-descendant output path"

# Path safety: destructive outputs must be rejected before any removal; overlapping key or
# host-release inputs are refused and existing files are never turned into directories.
expect_inventory_path_rejected() {
    local label=$1 out_path=$2
    shift 2
    if "$inventory_tool" build --registry-root "$work/registry" \
        --host-release "${HOST_RELEASE:-$work/host-release-inventory.json}" \
        --out "$out_path" --channel stable --generation 1 \
        --issued-at "$inv_issued" --expires-at "$inv_expires" --rid "$rid" \
        --module-trust-key "${MODULE_TRUST_KEY:-$work/keys/module-public.pem}" \
        --registry-trust-key "$work/keys/registry-public.pem" \
        --update-key "$work/keys/update-private.pem" \
        --update-public-key "$work/keys/update-public.pem" --tool "$tool" "$@" \
        >"$work/path-$label.log" 2>&1; then
        fail "inventory builder accepted unsafe output path ($label): $out_path"
    fi
    grep -Eiq 'unsafe|must not|overlap|exists and is not a directory|ancestor|filesystem root' \
        "$work/path-$label.log" || {
        cat "$work/path-$label.log" >&2
        fail "unsafe output ($label) failed for an unrelated reason"
    }
}
path_root="$work/path-safety"
mkdir -p "$path_root"
printf 'keep\n' >"$path_root/sentinel"
printf 'not a directory\n' >"$path_root/not-a-directory"
ln -s "$path_root/symlink-target" "$path_root/output-link"
expect_inventory_path_rejected "symlink" "$path_root/output-link"
expect_inventory_path_rejected "root" /
expect_inventory_path_rejected "tmpdir" "${TMPDIR:-/tmp}"
if [ -n "${HOME:-}" ]; then
    expect_inventory_path_rejected "home" "$HOME"
fi
expect_inventory_path_rejected "registry-root" "$work/registry"
expect_inventory_path_rejected "registry-ancestor" "$work"
expect_inventory_path_rejected "existing-file" "$path_root/not-a-directory"
overlap_out="$path_root/overlap"
mkdir -p "$overlap_out"
cp "$work/keys/module-public.pem" "$overlap_out/module-public.pem"
MODULE_TRUST_KEY="$overlap_out/module-public.pem" \
    expect_inventory_path_rejected "key-inside-output" "$overlap_out"
host_overlap="$path_root/host-overlap"
mkdir -p "$host_overlap"
cp "$work/host-release-inventory.json" "$host_overlap/host-release.json"
HOST_RELEASE="$host_overlap/host-release.json" \
    expect_inventory_path_rejected "host-inside-output" "$host_overlap"
[ -f "$path_root/sentinel" ] || fail "unsafe inventory output test removed a sentinel"
[ -f "$work/keys/update-private.pem" ] || fail "unsafe inventory output removed a key"
[ ! -e "$overlap_out/module-public.pem" ] && fail "key overlap fixture was removed"

# build-official-addons.sh has the same path safety before packaging or rm.
expect_build_rejected() {
    local label=$1 out_path=$2
    shift 2
    if "$rook_root/scripts/build-official-addons.sh" \
        --out "$out_path" --rid "$rid" \
        --registry-root "$registry_root" \
        --modules-root "$rook_root/../rook-modules" \
        --games-root "$rook_root/../rook-games" \
        --module-key "${BUILD_MODULE_KEY:-$work/keys/module-private.pem}" \
        --module-public-key "$work/keys/module-public.pem" \
        --registry-key "$work/keys/registry-private.pem" \
        --registry-public-key "$work/keys/registry-public.pem" \
        --update-key "$work/keys/update-private.pem" \
        --update-public-key "$work/keys/update-public.pem" \
        --host-release "${BUILD_HOST_RELEASE:-$work/host-release-inventory.json}" \
        --inventory-tool "$tool" --rl "$rl" "$@" \
        >"$work/build-path-$label.log" 2>&1; then
        fail "build-official-addons accepted unsafe output path ($label): $out_path"
    fi
    grep -Eiq 'unsafe|must not|overlap|exists and is not a directory|ancestor|filesystem root' \
        "$work/build-path-$label.log" || {
        cat "$work/build-path-$label.log" >&2
        fail "unsafe build output ($label) failed for an unrelated reason"
    }
}
expect_build_rejected "root" /
expect_build_rejected "tmpdir" "${TMPDIR:-/tmp}"
if [ -n "${HOME:-}" ]; then
    expect_build_rejected "home" "$HOME"
fi
expect_build_rejected "rock-root" "$rook_root"
expect_build_rejected "workspace-ancestor" "$(dirname "$rook_root")"
expect_build_rejected "existing-file" "$path_root/not-a-directory"
expect_build_rejected "symlink" "$path_root/output-link"
build_overlap_out="$path_root/build-overlap"
mkdir -p "$build_overlap_out"
cp "$work/keys/module-private.pem" "$build_overlap_out/module-private.pem"
BUILD_MODULE_KEY="$build_overlap_out/module-private.pem" \
    expect_build_rejected "key-inside-output" "$build_overlap_out"
build_host_overlap="$path_root/build-host-overlap"
mkdir -p "$build_host_overlap"
cp "$work/host-release-inventory.json" "$build_host_overlap/host-release.json"
BUILD_HOST_RELEASE="$build_host_overlap/host-release.json" \
    expect_build_rejected "host-inside-output" "$build_host_overlap"
[ -f "$path_root/sentinel" ] || fail "unsafe build output test removed a sentinel"
[ ! -e "$build_overlap_out/module-private.pem" ] && fail "build key overlap fixture was removed"

# 6. Real CLI refresh, signed-registry install, official-store promotion and activation.
make_expired_inventory() {
    python3 - "$inventory" "$work/expired" "$work/keys/update-private.pem" \
        "$expired_issued" "$expired_expires" <<'PY'
import base64
import hashlib
import json
import subprocess
import sys
from datetime import datetime
from pathlib import Path

source, target, key, issued, expires = sys.argv[1:6]
target = Path(target)
target.mkdir(parents=True, exist_ok=True)
document = json.loads(Path(source).read_text(encoding="utf-8"))
order = list(document.keys())
document["issuedAt"] = issued
document["expiresAt"] = expires
unsigned = {name: document[name] for name in order if name != "digest"}
body = json.dumps(unsigned, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
document["digest"] = hashlib.sha256(body).hexdigest()
full = json.dumps(document, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
(target / "inventory.v1.json").write_bytes(full)
input_path = target / "signature-input"
input_path.write_bytes(b"rook.official-addons.v1\n" + body)
signature = target / "inventory.v1.json.sig"
subprocess.run(
    ["openssl", "dgst", "-sha256", "-sign", key, "-out", str(signature), str(input_path)],
    check=True,
    capture_output=True,
)
PY
}
make_expired_inventory
if "$inventory_tool" verify --inventory "$work/expired/inventory.v1.json" \
    --host-release "$work/host-release-inventory.json" --rid "$rid" \
    --update-public-key "$work/keys/update-public.pem" --tool "$tool" \
    >"$work/expired-verify.log" 2>&1; then
    fail "expired official-addons inventory passed verification"
fi
grep -qi 'expired' "$work/expired-verify.log" || {
    cat "$work/expired-verify.log" >&2
    fail "expired inventory failure did not name expiry"
}

run_cli() {
    local data_home=$1 feed_url=$2 update_public=$3 enrollment=$4
    shift 4
    env -u RL_MODULES -u RL_PROFILE -u RL_PORTABLE_ROOT \
        -u RL_MODULE_TRUST_KEYS -u RL_MODULE_REVOCATIONS_URL \
        -u RL_OFFICIAL_ADDONS_INVENTORY \
        "HOME=$work/home" \
        "DOTNET_CLI_HOME=$work/dotnet" \
        "XDG_STATE_HOME=$work/state" \
        "XDG_DATA_HOME=$data_home" \
        "XDG_CONFIG_HOME=$work/config" \
        "XDG_CACHE_HOME=$work/cache" \
        "XDG_RUNTIME_DIR=$work/runtime" \
        "DOTNET_NOLOGO=1" "DOTNET_CLI_TELEMETRY_OPTOUT=1" \
        "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1" \
        "RL_RELEASE_INVENTORY=$work/host-release-inventory.json" \
        "RL_RELEASE_ROOT=$work/host/modules" \
        "RL_MODULE_TRUST_MODE=pinned" \
        "RL_MODULE_TRUST_KEY=$work/keys/module-public.pem" \
        "RL_REVOCATION_TRUST_KEY=$work/keys/revocation-public.pem" \
        "RL_MODULE_REVOCATIONS=$work/revocations.json" \
        "RL_MODULE_ENROLLMENT=$enrollment" \
        "RL_ENROLLMENT_TRUST_KEY=$work/keys/enrollment-public.pem" \
        "RL_UPDATE_TRUST_KEY=$update_public" \
        "RL_OFFICIAL_ADDONS_CHANNEL=stable" \
        "RL_OFFICIAL_ADDONS_URL=$feed_url" \
        "RL_REGISTRY_TRUST_KEY=$work/keys/registry-public.pem" \
        "$rl" --no-color "$@"
}

data_ok="$work/data"
feed_url="file://$inventory"
run_cli "$data_ok" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    module official refresh >"$work/refresh.log" 2>&1 || {
    cat "$work/refresh.log" >&2
    fail "launcher could not refresh the signed official-addons feed"
}
grep -q 'official-addons' "$work/refresh.log" ||
    fail "official refresh output did not report the snapshot"
cache_dir="$data_ok/rook/trust/official-addons/stable"
[ -s "$cache_dir/inventory.v1.json" ] || fail "verified refresh did not cache the snapshot"
[ -s "$cache_dir/inventory.v1.json.sig" ] || fail "verified refresh did not cache the signature"
[ -s "$cache_dir/watermark.json" ] || fail "verified refresh did not record the watermark"

run_cli "$data_ok" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    module registry install external-sample --registry "$work/registry/index.json" \
    >"$work/install.log" 2>&1 || {
    cat "$work/install.log" >&2
    fail "signed registry install of the official add-on failed"
}
user_root="$data_ok/rook/user-modules"
[ ! -e "$user_root/external-sample" ] ||
    fail "official add-on was installed into a plain user module directory"
active="$user_root/.official/active/external-sample.json"
[ -s "$active" ] || fail "official add-on install wrote no active record in the official store"
store_tree=$(find "$user_root/.official/store" -mindepth 2 -maxdepth 2 -type d \
    -name external-sample -print -quit)
[ -n "$store_tree" ] || fail "official add-on bytes are missing from the content-addressed store"
[ -s "$store_tree/module.json" ] || fail "official add-on store tree has no module manifest"
jq -e '.id == "external-sample" and .version == "1.4.0"
    and .inventoryGeneration == 1' "$active" >/dev/null ||
    fail "active official-addon record does not describe the approved snapshot"

# Activation proof: the next active CLI composition loads the add-on plugin from the store.
run_cli "$data_ok" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    plugin list >"$work/plugin-list.log" 2>&1 || {
    cat "$work/plugin-list.log" >&2
    fail "active CLI composition failed after installing the official add-on"
}
grep -q 're.sample.external' "$work/plugin-list.log" ||
    fail "active CLI composition did not load the approved official add-on plugin"

# 7. A tampered cached/feed snapshot, an expired feed, a missing update anchor and a missing
#    enrollment authority must each refuse without populating the cache or the official store.
cp "$inventory" "$work/tampered-inventory.json"
printf ' ' >>"$work/tampered-inventory.json"
cp "$inventory.sig" "$work/tampered-inventory.json.sig"
data_tampered="$work/data-tampered"
if run_cli "$data_tampered" "file://$work/tampered-inventory.json" \
    "$work/keys/update-public.pem" "$work/enrollment.json" \
    module official refresh >"$work/tampered-refresh.log" 2>&1; then
    fail "launcher accepted a tampered official-addons snapshot"
fi
[ ! -e "$data_tampered/rook/trust/official-addons/stable/inventory.v1.json" ] ||
    fail "tampered snapshot was cached"
grep -Eiq 'invalid|signature|canonical' "$work/tampered-refresh.log" || {
    cat "$work/tampered-refresh.log" >&2
    fail "tampered snapshot refusal did not name the signature/canonical failure"
}

data_expired="$work/data-expired"
if run_cli "$data_expired" "file://$work/expired/inventory.v1.json" \
    "$work/keys/update-public.pem" "$work/enrollment.json" \
    module official refresh >"$work/expired-refresh.log" 2>&1; then
    fail "launcher accepted an expired official-addons snapshot"
fi
[ ! -e "$data_expired/rook/trust/official-addons/stable/inventory.v1.json" ] ||
    fail "expired snapshot was cached"
grep -qi 'expired' "$work/expired-refresh.log" || {
    cat "$work/expired-refresh.log" >&2
    fail "expired snapshot refusal did not name expiry"
}

data_wrong_anchor="$work/data-wrong-anchor"
if run_cli "$data_wrong_anchor" "$feed_url" "$work/keys/wrong-update-public.pem" \
    "$work/enrollment.json" module official refresh >"$work/wrong-anchor.log" 2>&1; then
    fail "launcher accepted an inventory signed under a different update anchor"
fi
[ ! -e "$data_wrong_anchor/rook/trust/official-addons/stable/inventory.v1.json" ] ||
    fail "inventory signed by the wrong update key was cached"

# Wrong enrollment authority: the inventory signature is valid but the official namespace is
# not enrolled. A fresh profile must never create an active official-store record or load the
# plugin; with prior official history the install/update is refused outright as unavailable.
cat >"$work/wrong-enrollment-config.json" <<JSON
{
  "issuedAt": "$enrollment_issued",
  "expiresAt": "$enrollment_expires",
  "domains": [
    {
      "domain": "rook",
      "authority": "official",
      "namespaces": ["other-module"],
      "publisherKeyFile": "$work/keys/module-public.pem",
      "revocationKeyFile": "$work/keys/revocation-public.pem"
    }
  ]
}
JSON
python3 "$registry_root/scripts/build-enrollment.py" \
    --config "$work/wrong-enrollment-config.json" \
    --key "$work/keys/enrollment-private.pem" \
    --out "$work/wrong-enrollment.json" >/dev/null ||
    fail "could not build the negative enrollment fixture"
data_wrong_enrollment="$work/data-wrong-enrollment"
run_cli "$data_wrong_enrollment" "$feed_url" "$work/keys/update-public.pem" \
    "$work/wrong-enrollment.json" module official refresh >"$work/wrong-enrollment-refresh.log" 2>&1 || {
    cat "$work/wrong-enrollment-refresh.log" >&2
    fail "official refresh with a valid snapshot failed under a wrong enrollment namespace"
}
if run_cli "$data_wrong_enrollment" "$feed_url" "$work/keys/update-public.pem" \
    "$work/wrong-enrollment.json" module registry install external-sample \
    --registry "$work/registry/index.json" >"$work/wrong-enrollment.log" 2>&1; then
    fail "official add-on install was accepted outside its enrolled namespace"
fi
grep -Eiq 'cached official add-on' "$work/wrong-enrollment.log" || {
    cat "$work/wrong-enrollment.log" >&2
    fail "wrong-enrollment refusal did not enforce the cached official inventory guard"
}
[ ! -e "$data_wrong_enrollment/rook/user-modules/external-sample" ] ||
    fail "add-on without enrolled authority fell through to a plain user module install"
[ ! -e "$data_wrong_enrollment/rook/user-modules/.official/active/external-sample.json" ] ||
    fail "add-on without enrolled authority left an active official-store record"
run_cli "$data_wrong_enrollment" "$feed_url" "$work/keys/update-public.pem" \
    "$work/wrong-enrollment.json" plugin list >"$work/wrong-enrollment-plugin.log" 2>&1 || {
    cat "$work/wrong-enrollment-plugin.log" >&2
    fail "plugin list failed for a profile without enrolled add-on authority"
}
if grep -q 're.sample.external' "$work/wrong-enrollment-plugin.log"; then
    fail "unapproved official add-on was activated without enrolled authority"
fi

# Prior official history with missing/wrong enrollment authority must refuse mutation instead
# of falling through to a plain guest module install.
data_missing_authority="$work/data-missing-authority"
cp -a "$data_ok" "$data_missing_authority"
if run_cli "$data_missing_authority" "$feed_url" "$work/keys/update-public.pem" \
    "$work/wrong-enrollment.json" module registry install external-sample --replace \
    --registry "$work/registry/index.json" >"$work/missing-authority.log" 2>&1; then
    fail "official add-on install with missing enrollment authority was accepted"
fi
grep -Eiq 'unavailable|refusing|not approved' "$work/missing-authority.log" || {
    cat "$work/missing-authority.log" >&2
    fail "missing-authority refusal did not explain the unavailable official inventory"
}
[ ! -e "$data_missing_authority/rook/user-modules/external-sample" ] ||
    fail "missing-authority refusal fell through to a plain user module install"
run_cli "$data_missing_authority" "$feed_url" "$work/keys/update-public.pem" \
    "$work/wrong-enrollment.json" plugin list >"$work/missing-authority-plugin.log" 2>&1 || {
    cat "$work/missing-authority-plugin.log" >&2
    fail "plugin list failed for a profile with missing add-on authority"
}
if grep -q 're.sample.external' "$work/missing-authority-plugin.log"; then
    fail "official add-on was activated despite missing enrollment authority"
fi

# A fresh profile with a verified cached official inventory but missing or no-official-domain
# enrollment must not fall back to a guest install for an id in that cached inventory.
seed_cached_profile() {
    local target=$1
    mkdir -p "$target/rook"
    cp -a "$data_ok/rook/trust" "$target/rook/trust"
}
assert_cached_official_fallback_refused() {
    local label=$1 target=$2 enrollment=$3
    local log="$work/$label-install.log"
    if run_cli "$target" "$feed_url" "$work/keys/update-public.pem" "$enrollment" \
        module registry install external-sample --registry "$work/registry/index.json" \
        >"$log" 2>&1; then
        fail "$label fell through to a plain guest install"
    fi
    [ ! -e "$target/rook/user-modules/external-sample" ] ||
        fail "$label created a plain user module directory"
    [ ! -e "$target/rook/user-modules/.official/active/external-sample.json" ] ||
        fail "$label created an active official-store record"
    grep -Eiq 'cached official add-on' "$log" || {
        cat "$log" >&2
        fail "$label did not refuse because verified official authority was unavailable"
    }
}

missing_enrollment="$work/missing-enrollment.json"
rm -f "$missing_enrollment"
data_missing_enrollment="$work/data-missing-enrollment"
seed_cached_profile "$data_missing_enrollment"
assert_cached_official_fallback_refused     "missing-enrollment" "$data_missing_enrollment" "$missing_enrollment"

cat >"$work/no-official-enrollment-config.json" <<JSON
{
  "issuedAt": "$enrollment_issued",
  "expiresAt": "$enrollment_expires",
  "domains": [
    {
      "domain": "rook",
      "authority": "community",
      "namespaces": ["external-sample"],
      "publisherKeyFile": "$work/keys/module-public.pem",
      "revocationKeyFile": "$work/keys/revocation-public.pem"
    }
  ]
}
JSON
python3 "$registry_root/scripts/build-enrollment.py" \
    --config "$work/no-official-enrollment-config.json" \
    --key "$work/keys/enrollment-private.pem" \
    --out "$work/no-official-enrollment.json" >/dev/null ||
    fail "could not build the no-official-domain enrollment fixture"
data_no_official_domain="$work/data-no-official-domain"
seed_cached_profile "$data_no_official_domain"
assert_cached_official_fallback_refused \
    "no-official-domain" "$data_no_official_domain" "$work/no-official-enrollment.json"

# Tampered package bytes under the signed registry: digest mismatch refuses before the store.
cp -a "$work/registry" "$work/tampered-registry"
printf 'tampered\n' >>"$work/tampered-registry/registries/external-sample/packages/external-sample-1.4.0.tar.gz"
data_tampered_pkg="$work/data-tampered-package"
run_cli "$data_tampered_pkg" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    module official refresh >"$work/tampered-package-refresh.log" 2>&1 || {
    cat "$work/tampered-package-refresh.log" >&2
    fail "official refresh failed before the tampered package install check"
}
if run_cli "$data_tampered_pkg" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    module registry install external-sample --registry "$work/tampered-registry/index.json" \
    >"$work/tampered-package.log" 2>&1; then
    fail "launcher installed a tampered official add-on package"
fi
[ ! -e "$data_tampered_pkg/rook/user-modules/external-sample" ] ||
    fail "tampered package install fell through to a plain user module"
[ ! -e "$data_tampered_pkg/rook/user-modules/.official/active/external-sample.json" ] ||
    fail "tampered package install left an active store record"
grep -Eiq 'sha256|digest|tamper|failed' "$work/tampered-package.log" || {
    cat "$work/tampered-package.log" >&2
    fail "tampered package refusal did not name the digest failure"
}

# 8. Daemon path: a daemon generation prepared with the cached signed feed admits the add-on
#    store and reports the loaded plugin through its CLI-facing list.
data_daemon="$work/data-daemon"
run_cli "$data_daemon" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    module official refresh >/dev/null 2>&1 || fail "daemon fixture refresh failed"
run_cli "$data_daemon" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    module registry install external-sample --registry "$work/registry/index.json" \
    >/dev/null 2>&1 || fail "daemon fixture install failed"
daemon_started=1
run_cli "$data_daemon" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    daemon start >"$work/daemon-start.log" 2>&1 || {
    cat "$work/daemon-start.log" >&2
    fail "daemon failed to start with the official add-on installed"
}
deadline=$((SECONDS + 30))
while (( SECONDS < deadline )); do
    if run_cli "$data_daemon" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
        --json daemon status 2>/dev/null | jq -e '.data.listening == true' >/dev/null; then
        break
    fi
    sleep 0.1
done
[ "$SECONDS" -lt "$deadline" ] || fail "daemon did not become ready"
run_cli "$data_daemon" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    plugin list >"$work/daemon-plugin-list.log" 2>&1 || {
    cat "$work/daemon-plugin-list.log" >&2
    fail "daemon-side plugin listing failed"
}
grep -q 're.sample.external' "$work/daemon-plugin-list.log" ||
    fail "daemon did not load the approved official add-on from the store"
run_cli "$data_daemon" "$feed_url" "$work/keys/update-public.pem" "$work/enrollment.json" \
    daemon stop >/dev/null 2>&1 || true
daemon_started=

printf 'official add-ons check passed: %s %s (%s)\n' external-sample 1.4.0 "$rid"
