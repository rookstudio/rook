#!/usr/bin/env bash
# End-to-end proof that the launcher consumes a signed child registry: create a module with
# `rl module new`, pack and sign it with an ephemeral key, build and sign a one-entry child
# registry with the sibling rook-registry builder, install it with `rl module registry install`
# under pinned trust, run the generated command, and check the receipt. A corrupted package must
# fail the digest check without installing a module. Everything runs under temporary HOME/XDG
# roots and a temporary user module root; no network and no repository keys are used.
set -euo pipefail

cd "$(dirname "$0")/.."
rook=$(pwd)
rl=${RL_BINARY:-$rook/artifacts/rl-publish/rl}
registry_root=${RookRegistryRoot:-$rook/../rook-registry}
builder=$registry_root/scripts/build-registry.py
revoker=$registry_root/scripts/build-revocations.sh

skip() {
  printf 'SKIP registry install check: %s\n' "$1"
  exit 2
}

fail() {
  printf 'registry install check: %s\n' "$1" >&2
  exit 1
}

[ -x "$rl" ] || skip "no executable rl at $rl (set RL_BINARY or build the CLI)"
for tool in openssl python3 jq dotnet; do
  command -v "$tool" >/dev/null || skip "$tool is not installed"
done
[ -f "$builder" ] || skip "registry builder not found at $builder (set RookRegistryRoot)"
[ -f "$revoker" ] || skip "revocation builder not found at $revoker"
[ -d "$rook/artifacts/sdk-feed" ] || skip "SDK feed not found at $rook/artifacts/sdk-feed"

work=$(mktemp -d "${TMPDIR:-/tmp}/rook-registry-install.XXXXXX")
trap 'rm -rf "$work"' EXIT
umask 077
mkdir -p "$work/home" "$work/dotnet" "$work/state" "$work/data" "$work/config" \
  "$work/cache" "$work/nuget" "$work/nuget-http" "$work/output" "$work/packages" \
  "$work/keys" "$work/contracts" "$work/registry/modules" "$work/registry/packages" \
  "$work/modules" "$work/tampered-modules"

base_env=(
  "HOME=$work/home"
  "DOTNET_CLI_HOME=$work/dotnet"
  "XDG_STATE_HOME=$work/state"
  "XDG_DATA_HOME=$work/data"
  "XDG_CONFIG_HOME=$work/config"
  "XDG_CACHE_HOME=$work/cache"
  "NUGET_PACKAGES=$work/nuget"
  "NUGET_HTTP_CACHE_PATH=$work/nuget-http"
  "DOTNET_NOLOGO=1"
  "DOTNET_CLI_TELEMETRY_OPTOUT=1"
  "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
)

run_plain() {
  env -u RL_MODULES -u RL_PROFILE -u RL_PORTABLE_ROOT \
    -u RL_MODULE_TRUST_MODE -u RL_MODULE_TRUST_KEY \
    -u RL_MODULE_TRUST_KEYS -u RL_REGISTRY_TRUST_KEY \
    -u RL_MODULE_ENROLLMENT -u RL_ENROLLMENT_TRUST_KEY "${base_env[@]}" \
    "$rl" --no-color "$@"
}

run_install() {
  env -u RL_PROFILE -u RL_PORTABLE_ROOT -u RL_REGISTRY \
    -u RL_MODULE_TRUST_KEYS -u RL_MODULE_REVOCATIONS_URL \
    "${base_env[@]}" \
    "RL_MODULES=$1" \
    "RL_REGISTRY_TRUST_KEY=$work/keys/registry-public.pem" \
    "RL_MODULE_TRUST_MODE=pinned" \
    "RL_MODULE_TRUST_KEY=$work/keys/module-public.pem" \
    "RL_REVOCATION_TRUST_KEY=$work/keys/module-public.pem" \
    "RL_MODULE_REVOCATIONS=$work/revocations.json" \
    "RL_MODULE_ENROLLMENT=$work/enrollment.json" \
    "RL_ENROLLMENT_TRUST_KEY=$work/keys/module-public.pem" \
    "$rl" --no-color "${@:2}"
}

# Ephemeral keys only. The private keys stay in the temporary work directory.
openssl ecparam -name prime256v1 -genkey -noout -out "$work/keys/module-private.pem"
openssl pkey -in "$work/keys/module-private.pem" -pubout -out "$work/keys/module-public.pem"
openssl ecparam -name prime256v1 -genkey -noout -out "$work/keys/registry-private.pem"
openssl pkey -in "$work/keys/registry-private.pem" -pubout \
  -out "$work/keys/registry-public.pem"

# Force package mode even inside a source checkout so the scaffold references the SDK package.
run_plain module new RegistryInstallProbe --template extension \
  --sdk-feed "$rook/artifacts/sdk-feed" --output "$work/output" >"$work/new.log"

module_dir="$work/output/RegistryInstallProbe"
project="$module_dir/RegistryInstallProbe.csproj"
manifest="$module_dir/module.json"
[ -f "$project" ] && [ -f "$manifest" ] || fail "module new did not create the project or manifest"

contracts_version=$(sed -n \
  's/.*PackageReference Include="Re.Module.Contracts" Version="\([^"]*\)".*/\1/p' \
  "$project" | head -1)
[ -n "$contracts_version" ] || fail "generated project has no Re.Module.Contracts package reference"
contracts_nupkg="$rook/artifacts/sdk-feed/Re.Module.Contracts.$contracts_version.nupkg"
[ -f "$contracts_nupkg" ] || skip "contracts package not found at $contracts_nupkg"

# Build offline against the already-published contract assemblies instead of restoring the
# package's NuGet dependency graph. The module is still generated and packed by rl.
python3 - "$contracts_nupkg" "$work/contracts" <<'PY'
import sys
import zipfile
from pathlib import Path

nupkg = Path(sys.argv[1])
out = Path(sys.argv[2])
with zipfile.ZipFile(nupkg) as archive:
    members = [
        name for name in archive.namelist()
        if name.startswith("lib/net10.0/") and name.endswith(".dll")
    ]
    if not members:
        raise SystemExit(f"{nupkg} carries no lib/net10.0 assemblies")
    out.mkdir(parents=True, exist_ok=True)
    for name in members:
        (out / Path(name).name).write_bytes(archive.read(name))
PY

python3 - "$project" "$work/contracts" <<'PY'
import re
import sys
from pathlib import Path
from xml.sax.saxutils import escape

project = Path(sys.argv[1])
contracts = Path(sys.argv[2])
assemblies = sorted(contracts.glob("*.dll"))
if not any(assembly.name == "Re.Module.Contracts.dll" for assembly in assemblies):
    raise SystemExit("extracted contracts carry no Re.Module.Contracts.dll")
text = project.read_text()
text, count = re.subn(
    r'\s*<PackageReference Include="Re\.Module\.Contracts"[\s\S]*?/>',
    "",
    text,
    count=1,
)
if count != 1:
    raise SystemExit("generated project did not carry exactly one contracts package reference")
references = "\n".join(
    f'    <Reference Include="{assembly.stem}">'
    f"<HintPath>{escape(str(assembly))}</HintPath><Private>false</Private></Reference>"
    for assembly in assemblies
)
project.write_text(text.replace("</Project>", f"  <ItemGroup>\n{references}\n  </ItemGroup>\n</Project>"))
PY

run_plain module pack "$module_dir" --output "$work/packages" \
  --key "$work/keys/module-private.pem" >"$work/pack.log" 2>&1 || {
  cat "$work/pack.log" >&2
  fail "module pack failed"
}

id=$(jq -r '.id' "$manifest")
version=$(jq -r '.version' "$manifest")
kind=$(jq -r '.kind // "extension"' "$manifest")
min_host_api=$(jq -r '.minHostApi // 1' "$manifest")
assembly=$(jq -r '.assembly' "$manifest")
[ -n "$id" ] && [ -n "$version" ] && [ -n "$assembly" ] || fail "manifest is missing id, version or assembly"

archive=$(find "$work/packages" -maxdepth 1 -name '*.tar.gz' -print -quit)
[ -n "$archive" ] || fail "module pack produced no archive"
archive_name=$(basename "$archive")
cp "$archive" "$work/registry/packages/$archive_name"

jq -n --arg id "$id" --arg version "$version" --arg kind "$kind" \
  --arg archive "packages/$archive_name" --argjson api "$min_host_api" \
  '{id:$id,version:$version,kind:$kind,displayName:"Registry Install Probe",
    summary:"A generated module used to prove registry install end to end.",
    package:{url:$archive},minHostApi:$api}' \
  >"$work/registry/modules/$id.json"

python3 "$builder" --dir "$work/registry" --name "Registry install check" \
  --key "$work/keys/registry-private.pem" >"$work/registry.log"
cat >"$work/enrollment-config.json" <<JSON
{
  "domains": [
    {
      "domain": "rook",
      "authority": "official",
      "namespaces": ["$id"],
      "publisherKeyFile": "$work/keys/module-public.pem",
      "revocationKeyFile": "$work/keys/module-public.pem"
    }
  ]
}
JSON
"$revoker" --key "$work/keys/module-private.pem" \
  --public-key "$work/keys/module-public.pem" \
  --out "$work/revocations.json" >"$work/revocations.log"
python3 "$registry_root/scripts/build-enrollment.py" \
  --config "$work/enrollment-config.json" \
  --key "$work/keys/module-private.pem" \
  --out "$work/enrollment.json" >"$work/enrollment.log" || {
  cat "$work/enrollment.log" >&2
  fail "could not build the signed domain enrollment for the registry test"
}
[ "$(jq -r '.domains[0].domain' "$work/enrollment.json")" = "rook" ] || \
  fail "built enrollment does not declare the canonical rook domain"
[ "$(jq -r '.domain' "$work/revocations.json")" = "rook" ] || \
  fail "build-revocations output does not declare the canonical rook domain"
[ "$(jq -r --arg id "$id" '.domains[0].namespaces | index($id) != null' "$work/enrollment.json")" = true ] || \
  fail "built enrollment does not include the generated module namespace"


expected_sha=$(jq -r --arg id "$id" \
  '.modules[] | select(.id == $id) | .package.sha256' \
  "$work/registry/registry.json")
printf '%s' "$expected_sha" | grep -Eq '^[0-9A-Fa-f]{64}$' || fail "registry carries no sha256 for $id"

# The signed child registry and its signed package pass the publication check before install.
run_plain module registry check "$work/registry" \
  --trust-key "$work/keys/module-public.pem" >"$work/check.log" 2>&1 || {
  cat "$work/check.log" >&2
  fail "signed child registry failed module registry check"
}

run_install "$work/modules" module registry install "$id" \
  --registry "$work/registry/registry.json" >"$work/install.log" 2>&1 || {
  cat "$work/install.log" >&2
  fail "registry install failed"
}

[ -f "$work/modules/$id/module.json" ] || fail "registry install left no module manifest"
[ -f "$work/modules/$id/$assembly" ] || fail "registry install left no module assembly"
receipt="$work/modules/.receipts/$id.json"
[ -f "$receipt" ] || fail "registry install wrote no receipt"
jq -e --arg id "$id" --arg version "$version" --arg sha "$expected_sha" \
  '.id == $id and .version == $version
   and ((.sha256 | ascii_downcase) == ($sha | ascii_downcase))
   and ((.archiveSha256 | ascii_downcase) == ($sha | ascii_downcase))' \
  "$receipt" >/dev/null || fail "receipt does not pin the installed package digest"

inventory="$work/release-inventory.json"
inventory_tool="$rook/tools/Re.ReleaseInventory/bin/Release/net10.0/Re.ReleaseInventory.dll"
[ -f "$inventory_tool" ] || inventory_tool="$rook/tools/Re.ReleaseInventory/bin/Debug/net10.0/Re.ReleaseInventory.dll"
[ -f "$inventory_tool" ] || fail "release inventory generator is missing"
dotnet "$inventory_tool" build "$work/modules" "registry-install-$id" "linux-x64" "$inventory" >/dev/null ||   fail "could not generate the installed module release inventory"
env -u RL_PROFILE -u RL_PORTABLE_ROOT -u RL_REGISTRY   -u RL_MODULE_TRUST_KEYS -u RL_MODULE_REVOCATIONS_URL \
  "${base_env[@]}"   "RL_MODULES=$work/modules"   "RL_RELEASE_INVENTORY=$inventory"   "RL_RELEASE_ROOT=$work/modules"   "RL_REGISTRY_TRUST_KEY=$work/keys/registry-public.pem"   "RL_MODULE_TRUST_MODE=pinned"   "RL_MODULE_TRUST_KEY=$work/keys/module-public.pem"   "RL_REVOCATION_TRUST_KEY=$work/keys/module-public.pem"   "RL_MODULE_REVOCATIONS=$work/revocations.json"   "RL_MODULE_ENROLLMENT=$work/enrollment.json"   "RL_ENROLLMENT_TRUST_KEY=$work/keys/module-public.pem"   "$rl" --no-color "$id" hello world >"$work/hello.log" 2>&1 || {
  cat "$work/hello.log" >&2
  fail "the installed module command failed"
}
grep -q 'Hello, world' "$work/hello.log" || {
  cat "$work/hello.log" >&2
  fail "the installed module command produced no expected output"
}

# A copy whose archive no longer matches the signed digest must be refused before staging.
cp -R "$work/registry" "$work/tampered-registry"
printf 'tampered\n' >>"$work/tampered-registry/packages/$archive_name"
set +e
run_install "$work/tampered-modules" module registry install "$id" \
  --registry "$work/tampered-registry/registry.json" \
  >"$work/tampered.log" 2>&1
tampered_status=$?
set -e
[ "$tampered_status" -ne 0 ] || fail "a tampered package digest was accepted"
tr '\n' ' ' <"$work/tampered.log" \
  | grep -qi "package for '$id' failed its sha256 check" || {
  cat "$work/tampered.log" >&2
  fail "tampered install did not name the package sha256 digest mismatch"
}
[ ! -e "$work/tampered-modules/$id" ] || fail "tampered install left an active module"
[ ! -e "$work/tampered-modules/.receipts/$id.json" ] || fail "tampered install wrote a receipt"

printf 'registry install check passed: %s %s\n' "$id" "$version"
