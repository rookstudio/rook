#!/usr/bin/env bash
# Build, sign and stage the complete official add-on registry for one RID:
#   * package all official registry add-on modules from sibling rook-modules / rook-games
#     checkouts and this launcher checkout (bundled modules and the developer-only/dev registry
#     are excluded);
#   * stage signed archives and schema-3 child registries, build and sign the root index;
#   * extract the published module directories through the exact allowlist and build/sign the
#     update-key-authorized official-addons inventory (.sig, and .sig.next during a rotation).
#
# The output is a candidate registry tree with registries/, index.json and
# official-addons/<channel>/<rid>/. Signing keys are explicit PEM paths supplied by the caller;
# no private key is copied into the output or printed. Missing/invalid keys, unsigned packages,
# wrong RIDs, stale or missing artifacts and reserved bundled-id collisions fail closed.
#
# Prerequisite: a current launcher binary providing `module registry check`/`verify` via
# RL_BINARY or artifacts/rl-publish/rl, and a built tools/Re.ReleaseInventory or --inventory-tool.
set -euo pipefail

invocation_cwd=$(pwd -P)
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"

rid=${RID:-linux-x64}
channel=${RL_OFFICIAL_ADDONS_CHANNEL:-stable}
generation=${RL_OFFICIAL_ADDONS_GENERATION:-1}
issued_at=""
expires_days=${RL_OFFICIAL_ADDONS_EXPIRES_DAYS:-90}
out="$root/artifacts/official-addons"
registry_root=${RookRegistryRoot:-$root/../rook-registry}
modules_root=${RookModulesRoot:-$root/../rook-modules}
games_root=${RookGamesRoot:-$root/../rook-games}
module_key=${RL_MODULE_SIGNING_KEY:-}
module_public_key=""
registry_key=${RL_REGISTRY_SIGNING_KEY:-}
registry_public_key=""
update_key=${RL_UPDATE_SIGNING_KEY:-}
update_public_key=""
update_previous_key=${RL_UPDATE_PREVIOUS_SIGNING_KEY:-}
update_previous_public_key=""
update_previous_anchor_sha256=${UPDATE_PREVIOUS_ANCHOR_SHA256:-${RL_UPDATE_PREVIOUS_ANCHOR_SHA256:-}}
host_release=""
host_release_dir=""
package_base_url=""
inventory_tool=${RL_RELEASE_INVENTORY_TOOL:-}
rl=${RL_BINARY:-$root/artifacts/rl-publish/rl}

MODULE_ANCHOR_SHA256=4d441e2f5f99e67aac00bc0c2cc6d7c5573899c7ac80a1c6434cac9a93ee5dca
REGISTRY_ANCHOR_SHA256=a22393037c961f0c3066d21d07c73ad275f1a38e30c1a3b7bdc5b245454e7f6f

fail() {
    printf 'build-official-addons: %s\n' "$*" >&2
    exit 1
}

usage() {
    sed -n '2,20p' "$0" | sed 's/^# \{0,1\}//' >&2
    exit 2
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --rid) [ "$#" -ge 2 ] || usage; rid=$2; shift 2 ;;
        --channel) [ "$#" -ge 2 ] || usage; channel=$2; shift 2 ;;
        --generation) [ "$#" -ge 2 ] || usage; generation=$2; shift 2 ;;
        --issued-at) [ "$#" -ge 2 ] || usage; issued_at=$2; shift 2 ;;
        --expires-days) [ "$#" -ge 2 ] || usage; expires_days=$2; shift 2 ;;
        --out) [ "$#" -ge 2 ] || usage; out=$2; shift 2 ;;
        --registry-root) [ "$#" -ge 2 ] || usage; registry_root=$2; shift 2 ;;
        --modules-root) [ "$#" -ge 2 ] || usage; modules_root=$2; shift 2 ;;
        --games-root) [ "$#" -ge 2 ] || usage; games_root=$2; shift 2 ;;
        --module-key) [ "$#" -ge 2 ] || usage; module_key=$2; shift 2 ;;
        --module-public-key) [ "$#" -ge 2 ] || usage; module_public_key=$2; shift 2 ;;
        --registry-key) [ "$#" -ge 2 ] || usage; registry_key=$2; shift 2 ;;
        --registry-public-key) [ "$#" -ge 2 ] || usage; registry_public_key=$2; shift 2 ;;
        --update-key) [ "$#" -ge 2 ] || usage; update_key=$2; shift 2 ;;
        --update-public-key) [ "$#" -ge 2 ] || usage; update_public_key=$2; shift 2 ;;
        --update-previous-key) [ "$#" -ge 2 ] || usage; update_previous_key=$2; shift 2 ;;
        --update-previous-public-key) [ "$#" -ge 2 ] || usage; update_previous_public_key=$2; shift 2 ;;
        --update-previous-anchor-sha256) [ "$#" -ge 2 ] || usage; update_previous_anchor_sha256=$2; shift 2 ;;
        --host-release) [ "$#" -ge 2 ] || usage; host_release=$2; shift 2 ;;
        --host-release-dir) [ "$#" -ge 2 ] || usage; host_release_dir=$2; shift 2 ;;
        --package-base-url) [ "$#" -ge 2 ] || usage; package_base_url=$2; shift 2 ;;
        --inventory-tool) [ "$#" -ge 2 ] || usage; inventory_tool=$2; shift 2 ;;
        --rl) [ "$#" -ge 2 ] || usage; rl=$2; shift 2 ;;
        -h|--help) usage ;;
        *) fail "unknown argument $1" ;;
    esac
done

for tool in jq openssl python3 tar sha256sum dotnet cmp realpath; do
    command -v "$tool" >/dev/null || fail "$tool is required"
done
[ -n "$rid" ] || fail "RID cannot be empty"
[[ "$rid" =~ ^[a-z0-9][a-z0-9._-]{0,63}$ ]] || fail "RID '$rid' is not a canonical path-safe RID token"
[[ "$channel" =~ ^[a-z0-9][a-z0-9-]{0,31}$ ]] || fail "channel '$channel' is not a canonical channel token"
[[ "$generation" =~ ^[1-9][0-9]*$ ]] || fail "generation '$generation' must be a positive integer"
[[ "$expires_days" =~ ^[1-9][0-9]*$ ]] || fail "expires-days '$expires_days' must be a positive integer"
[ -n "$out" ] || fail "--out cannot be empty"
[ ! -L "$out" ] || fail "refusing unsafe output path '$out': output must not be a symlink"

canon() { realpath -m -- "$1"; }
canon_var() {
    local name=$1 value
    value=${!name:-}
    [ -n "$value" ] || return 0
    printf -v "$name" '%s' "$(canon "$value")"
}
root=$(canon "$root")
registry_root=$(canon "$registry_root")
modules_root=$(canon "$modules_root")
games_root=$(canon "$games_root")
out=$(canon "$out")
for name in module_key module_public_key registry_key registry_public_key update_key \
    update_public_key update_previous_key update_previous_public_key host_release \
    host_release_dir inventory_tool rl; do
    canon_var "$name"
done
if [ -z "$inventory_tool" ]; then
    for candidate in \
        "$root/tools/Re.ReleaseInventory/bin/Release/net10.0/Re.ReleaseInventory.dll" \
        "$root/tools/Re.ReleaseInventory/bin/Debug/net10.0/Re.ReleaseInventory.dll"; do
        if [ -f "$candidate" ]; then
            inventory_tool=$(canon "$candidate")
            break
        fi
    done
fi
safety_inputs=(--input "$registry_root" --input "$modules_root" --input "$games_root")
for value in "$module_key" "$module_public_key" "$registry_key" "$registry_public_key" \
    "$update_key" "$update_public_key" "$update_previous_key" "$update_previous_public_key" \
    "$host_release" "$host_release_dir" "$inventory_tool" "$rl"; do
    [ -z "$value" ] || safety_inputs+=(--input "$value")
done
out=$(python3 "$root/scripts/path-safety.py" \
    --label "build-official-addons" --output "$out" --cwd "$invocation_cwd" \
    --protect "$root" --protect "$registry_root" --protect "$modules_root" \
    --protect "$games_root" "${safety_inputs[@]}") || fail \
    "refusing unsafe output path '$out'"
for dir in "$registry_root" "$modules_root" "$games_root"; do
    [ -d "$dir" ] || fail "sibling checkout is missing: $dir"
done
[ -f "$registry_root/scripts/build-registry-set.py" ] || fail "registry builder is missing under $registry_root"
[ -f "$registry_root/scripts/build-registry.py" ] || fail "registry builder is missing under $registry_root"
[ -f "$modules_root/scripts/package-module.sh" ] || fail "module packager is missing under $modules_root"
[ -f "$games_root/scripts/package-all.sh" ] || fail "game packager is missing under $games_root"
[ -x "$root/scripts/package-module.sh" ] || fail "launcher module packager is missing"
[ -x "$root/scripts/official-addons-inventory.sh" ] || fail "official-addons inventory tool is missing"

if [ -z "$rl" ] || [ ! -x "$rl" ]; then
    fail "launcher binary not found at '$rl' (set RL_BINARY or build artifacts/rl-publish/rl)"
fi
"$rl" module registry check --help >/dev/null 2>&1 || fail \
    "'$rl' does not provide module registry check; use a current launcher build"
[ -n "$inventory_tool" ] && [ -f "$inventory_tool" ] || fail \
    "Re.ReleaseInventory tool not found; build tools/Re.ReleaseInventory or pass --inventory-tool"

work=$(mktemp -d "${TMPDIR:-/tmp}/rook-official-addons.XXXXXX")
trap 'rm -rf "$work"' EXIT

check_private_p256() {
    local label=$1 path=$2
    [ -n "$path" ] || fail "$label private key is required (pass the key or its RL_* environment variable)"
    [ -f "$path" ] || fail "$label private key '$path' is missing"
    grep -q 'PRIVATE KEY' "$path" || fail "$label key '$path' is not a private key PEM"
    openssl pkey -in "$path" -text -noout 2>/dev/null |
        grep -Eq 'prime256v1|P-256' || fail "$label key '$path' is not an ECDSA P-256 key"
}
private_public_fingerprint() {
    openssl pkey -in "$1" -pubout 2>/dev/null | sha256sum | awk '{print $1}'
}
public_key_fingerprint() {
    openssl pkey -pubin -in "$1" -pubout 2>/dev/null | sha256sum | awk '{print $1}'
}

# Reject a key path inside the output tree before anything is written there.
for key_path in "${module_key:-}" "${registry_key:-}" "${update_key:-}" "${update_previous_key:-}"; do
    [ -n "$key_path" ] || continue
    key_abs=$(realpath -m "$key_path")
    case "$key_abs" in
        "$out"/*) fail "a signing key must not live inside the output directory" ;;
    esac
done

check_private_p256 module "$module_key"
module_fingerprint=$(private_public_fingerprint "$module_key") || fail "could not read the module key"
if [ -n "$module_public_key" ]; then
    [ -f "$module_public_key" ] || fail "module public key '$module_public_key' is missing"
    expected_module=$(public_key_fingerprint "$module_public_key") || fail "could not read module public key"
    [ "$module_fingerprint" = "$expected_module" ] || fail \
        "module private key public fingerprint $module_fingerprint does not match $module_public_key ($expected_module)"
else
    [ "$module_fingerprint" = "$MODULE_ANCHOR_SHA256" ] || fail \
        "module private key public fingerprint $module_fingerprint does not match the official module anchor $MODULE_ANCHOR_SHA256"
fi
module_public_effective="$work/module-public.pem"
if [ -n "$module_public_key" ]; then
    openssl pkey -pubin -in "$module_public_key" -pubout -out "$module_public_effective" 2>/dev/null ||
        fail "could not normalize module public key"
else
    openssl pkey -in "$module_key" -pubout -out "$module_public_effective" 2>/dev/null ||
        fail "could not derive module public key"
fi

check_private_p256 registry "$registry_key"
registry_fingerprint=$(private_public_fingerprint "$registry_key") || fail "could not read the registry key"
if [ -n "$registry_public_key" ]; then
    [ -f "$registry_public_key" ] || fail "registry public key '$registry_public_key' is missing"
    expected_registry=$(public_key_fingerprint "$registry_public_key") || fail "could not read registry public key"
else
    registry_public_key="$registry_root/keys/official-registry-public.pem"
    [ -f "$registry_public_key" ] || fail "registry public key '$registry_public_key' is missing"
    expected_registry=$(public_key_fingerprint "$registry_public_key") || fail "could not read registry public key"
    [ "$expected_registry" = "$REGISTRY_ANCHOR_SHA256" ] || fail \
        "registry public key $registry_public_key has fingerprint $expected_registry, expected the official registry anchor $REGISTRY_ANCHOR_SHA256"
fi
[ "$registry_fingerprint" = "$expected_registry" ] || fail \
    "registry private key public fingerprint $registry_fingerprint does not match $registry_public_key ($expected_registry)"
registry_public_effective="$work/registry-public.pem"
openssl pkey -pubin -in "$registry_public_key" -pubout -out "$registry_public_effective" 2>/dev/null ||
    fail "could not normalize registry public key"

check_private_p256 update "$update_key"
update_public_effective="$update_public_key"
if [ -z "$update_public_effective" ]; then
    update_public_effective="$work/update-public.pem"
    "$root/scripts/update-anchor-public-key.sh" >"$update_public_effective" ||
        fail "could not read the compiled update-role anchor"
fi
[ -f "$update_public_effective" ] || fail "update public key '$update_public_effective' is missing"
update_anchor_fingerprint=$(public_key_fingerprint "$update_public_effective") ||
    fail "could not read update public anchor"
update_fingerprint=$(private_public_fingerprint "$update_key") || fail "could not read update private key"
[ "$update_fingerprint" = "$update_anchor_fingerprint" ] || fail \
    "update private key public fingerprint $update_fingerprint does not match the update anchor $update_anchor_fingerprint"
if [ -n "$update_previous_key" ]; then
    check_private_p256 "previous update" "$update_previous_key"
fi

# Resolve/prepare the protected host release inventory (bundled ids are reserved).
if [ -n "$host_release" ] && [ -n "$host_release_dir" ]; then
    fail "pass either --host-release or --host-release-dir, not both"
fi
if [ -n "$host_release_dir" ]; then
    [ -d "$host_release_dir" ] || fail "host release directory '$host_release_dir' is missing"
    host_release="$host_release_dir/release-inventory.json"
fi
if [ -n "$host_release" ]; then
    [ -f "$host_release" ] || fail "host release inventory '$host_release' is missing"
    if [ -n "$host_release_dir" ]; then
        run_tool() { case "$inventory_tool" in *.dll) dotnet "$inventory_tool" "$@" ;; *) "$inventory_tool" "$@" ;; esac; }
        run_tool verify "$host_release" "$host_release_dir/modules" >/dev/null ||
            fail "host release inventory does not match $host_release_dir/modules"
    fi
else
    host_release="$work/host-release-inventory.json"
    ROOK_MODULES_ROOT="$modules_root" "$root/scripts/build-host-release-inventory.sh" \
        --rid "$rid" --out "$host_release" --tool "$inventory_tool" >/dev/null ||
        fail "could not build the host release inventory for $rid"
fi
jq -e --arg rid "$rid" '.rid == $rid' "$host_release" >/dev/null ||
    fail "host release inventory RID does not match requested RID '$rid'"

if [ -z "$issued_at" ]; then
    issued_at=$(date -u +%Y-%m-%dT%H:%M:%SZ)
fi
expires_at=$(python3 - "$issued_at" "$expires_days" <<'PY'
import sys
from datetime import datetime, timedelta, timezone

value = datetime.fromisoformat(sys.argv[1].replace("Z", "+00:00")).astimezone(timezone.utc)
expires = value + timedelta(days=int(sys.argv[2]))
print(expires.strftime("%Y-%m-%dT%H:%M:%S") + f".{expires.microsecond:06d}0Z")
PY
) || fail "issued-at '$issued_at' is not a valid timestamp"

target_platform() {
    case "$1" in
        linux|linux-*) printf 'linux' ;;
        win|win-*|win10-*|win7-*) printf 'windows' ;;
        osx|osx-*|macos|macos-*) printf 'macos' ;;
        freebsd|freebsd-*) printf 'freebsd' ;;
        android|android-*) printf 'android' ;;
        ios|ios-*) printf 'ios' ;;
        *) printf '%s' "${1%%-*}" ;;
    esac
}
platform=$(target_platform "$rid")

# A registry source is active for the normal release unless disabled or developer-only.
source_active() {
    local source=$1 dir=$2
    [ -f "$source" ] || return 1
    [ "$(basename "$dir")" != dev ] || return 1
    [ "$(jq -r '.id // empty' "$source")" != dev ] || return 1
    [ "$(jq -r '.enabled != false' "$source")" = true ] || return 1
    [ "$(jq -r '.developerOnly == true' "$source")" != true ] || return 1
    [ "$(jq -r '.channel // empty' "$source")" != developer ] || return 1
    [ "$(jq -r '.external // false' "$source")" != true ] || return 1
}

module_platform_supported() {
    local manifest=$1 platforms p
    platforms=$(jq -r '(.platforms // []) | join(" ")' "$manifest")
    [ -n "$platforms" ] || return 0
    for p in $platforms; do
        [ "$p" = "$platform" ] && return 0
    done
    return 1
}

# 1. Package launcher-owned registry modules (for example accounts).
launcher_ids=()
for manifest in "$root"/modules/*/module.json; do
    [ -f "$manifest" ] || continue
    id=$(jq -r '.id // empty' "$manifest")
    distribution=$(jq -r '.distribution // "bundled"' "$manifest")
    [ "$distribution" = registry ] || continue
    [ "$id" != dev ] || continue
    module_platform_supported "$manifest" || continue
    entry=$(find "$registry_root/registries" -mindepth 3 -maxdepth 3 \
        -path "*/modules/$id.json" -type f -print -quit)
    [ -n "$entry" ] || fail "launcher registry module '$id' has no registry entry under $registry_root"
    registry_dir=$(dirname "$(dirname "$entry")")
    source_active "$registry_dir/source.json" "$registry_dir" ||
        fail "launcher registry module '$id' belongs to a disabled or developer-only registry"
    launcher_ids+=("$id")
done
if [ "${#launcher_ids[@]}" -gt 0 ]; then
    mapfile -t launcher_ids < <(printf '%s\n' "${launcher_ids[@]}" | LC_ALL=C sort)
    env RL_MODULE_SIGNING_KEY="$module_key" RL_REQUIRE_SIGNED_MODULES=1 \
        RookRegistryRoot="$registry_root" ROOK_BUILD_LOCK_HELD="${ROOK_BUILD_LOCK_HELD:-}" \
        bash "$root/scripts/package-module.sh" --rid "$rid" "${launcher_ids[@]}" ||
        fail "could not package launcher registry modules"
fi

# 2. Package official optional modules from rook-modules.
studio_ids=()
for manifest in "$modules_root"/modules/*/module.json; do
    [ -f "$manifest" ] || continue
    id=$(jq -r '.id // empty' "$manifest")
    distribution=$(jq -r '.distribution // "bundled"' "$manifest")
    [ "$distribution" = registry ] || continue
    [ "$id" != dev ] || continue
    module_platform_supported "$manifest" || continue
    entry=$(find "$registry_root/registries" -mindepth 3 -maxdepth 3 \
        -path "*/modules/$id.json" -type f -print -quit)
    [ -n "$entry" ] || fail "rook-modules module '$id' has no registry entry under $registry_root"
    registry_dir=$(dirname "$(dirname "$entry")")
    source_active "$registry_dir/source.json" "$registry_dir" ||
        fail "rook-modules module '$id' belongs to a disabled or developer-only registry"
    studio_ids+=("$id")
done
if [ "${#studio_ids[@]}" -gt 0 ]; then
    mapfile -t studio_ids < <(printf '%s\n' "${studio_ids[@]}" | LC_ALL=C sort)
    (
        cd "$modules_root"
        RL_MODULE_SIGNING_KEY="$module_key" RL_REQUIRE_SIGNED_MODULES=1 RookRoot="$root" \
            bash scripts/package-module.sh --rid "$rid" "${studio_ids[@]}"
    ) || fail "could not package rook-modules registry modules"
fi

# 3. Package every official game module for active central registries from rook-games.
# Unregistered games or families (for example an unregistered HoYo family title) are not part
# of the official registry and must not contribute archives or stale artifact directories to this build.
selected_games=()
for registry_dir in "$registry_root"/registries/*/; do
    [ -f "$registry_dir/source.json" ] || continue
    source_active "$registry_dir/source.json" "${registry_dir%/}" || continue
    registry_id=$(basename "$registry_dir")
    for source_file in "$games_root"/games/*/registries/"$registry_id"/source.json; do
        [ -f "$source_file" ] || continue
        game_name=$(basename "$(dirname "$(dirname "$(dirname "$source_file")")")")
        selected_games+=("$game_name")
    done
done
if [ "${#selected_games[@]}" -gt 0 ]; then
    mapfile -t selected_games < <(printf '%s\n' "${selected_games[@]}" | LC_ALL=C sort -u)
    (
        cd "$games_root"
        RL_MODULE_SIGNING_KEY="$module_key" RookRoot="$root" \
            bash scripts/package-all.sh --rid "$rid" "${selected_games[@]}"
    ) || fail "could not package rook-games modules"
fi

# 4. Stage the exact active registry set and its archives.
out=$(realpath -m "$out")
rm -rf "$out"
mkdir -p "$out/registries"
cp "$registry_root/scripts/build-registry.py" "$out/build-registry.py.tmp" 2>/dev/null || true
rm -f "$out/build-registry.py.tmp"
mkdir -p "$out/scripts"
cp "$registry_root/scripts/build-registry.py" "$out/scripts/build-registry.py"

stage_map="$work/expected.tsv"
if ! python3 - "$registry_root" "$host_release" "$out" "$stage_map" "$rid" <<'PY'
import json
import re
import shutil
import sys
from pathlib import Path

registry_root = Path(sys.argv[1])
host_release = Path(sys.argv[2])
out = Path(sys.argv[3])
out_map = Path(sys.argv[4])
rid = sys.argv[5]
SAFE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")

host = json.loads(host_release.read_text(encoding="utf-8"))
if host.get("rid") != rid:
    raise SystemExit(f"host release inventory RID {host.get('rid')!r} does not match {rid!r}")
reserved = {entry["id"] for entry in host.get("entries", [])}

rows = []
seen = {}
for source_path in sorted((registry_root / "registries").glob("*/source.json")):
    registry_dir = source_path.parent
    registry_id = registry_dir.name
    source = json.loads(source_path.read_text(encoding="utf-8"))
    if source.get("id") != registry_id:
        raise SystemExit(f"{source_path}: id does not match directory")
    if (
        registry_id == "dev"
        or source.get("id") == "dev"
        or source.get("enabled", True) is False
        or source.get("developerOnly") is True
        or source.get("channel") == "developer"
    ):
        continue
    if source.get("external") is True:
        raise SystemExit(f"{source_path}: external registry is not staged locally")
    modules = sorted((registry_dir / "modules").glob("*.json"))
    if not modules:
        raise SystemExit(f"{source_path}: no module entries")
    target_registry = out / "registries" / registry_id
    (target_registry / "modules").mkdir(parents=True, exist_ok=True)
    (target_registry / "packages").mkdir(parents=True, exist_ok=True)
    shutil.copy2(source_path, target_registry / "source.json")
    for module_path in modules:
        entry = json.loads(module_path.read_text(encoding="utf-8"))
        module_id = entry.get("id")
        version = entry.get("version")
        package = entry.get("package") or {}
        url = package.get("url")
        if not isinstance(module_id, str) or not SAFE.fullmatch(module_id):
            raise SystemExit(f"{module_path}: invalid id")
        if not isinstance(version, str) or not version:
            raise SystemExit(f"{module_path}: missing version")
        if module_id == "dev":
            raise SystemExit(f"{module_path}: developer module is not an official add-on")
        if module_id in reserved:
            raise SystemExit(f"{module_path}: {module_id} collides with a reserved host release id")
        if module_id in seen:
            raise SystemExit(f"{module_path}: duplicate module id {module_id} (also {seen[module_id]})")
        if not isinstance(url, str) or url != f"packages/{module_id}-{version}.tar.gz":
            raise SystemExit(f"{module_path}: package.url must be packages/{module_id}-{version}.tar.gz")
        seen[module_id] = registry_id
        shutil.copy2(module_path, target_registry / "modules" / module_path.name)
        rows.append((module_id, version, registry_id))

if not rows:
    raise SystemExit("no official add-on registry entries found")
rows.sort(key=lambda row: row[0])
out_map.write_text("\n".join("\t".join(row) for row in rows) + "\n", encoding="utf-8")
PY
then
    fail "could not stage the active official registry set"
fi

# Collect every produced archive by module id and require an exact one-to-one match with the
# expected active registry entries. Bundled/dev modules and unreferenced archives fail closed.
if ! python3 - "$work" "$root" "$modules_root" "$games_root" "$out" "$stage_map" \
    "${selected_games[@]}" <<'PY'
import json
import shutil
import sys
import tarfile
from pathlib import Path

work = Path(sys.argv[1])
root = Path(sys.argv[2])
modules_root = Path(sys.argv[3])
games_root = Path(sys.argv[4])
out = Path(sys.argv[5])
stage_map = Path(sys.argv[6])
selected_games = set(sys.argv[7:])

archives = []
for directory in (
    root / "artifacts" / "modules",
    modules_root / "artifacts" / "modules",
):
    if directory.is_dir():
        archives.extend(sorted(directory.glob("*.tar.gz")))
for game in sorted((games_root / "games").glob("*")):
    if game.name not in selected_games:
        continue
    directory = game / "artifacts" / "modules"
    if directory.is_dir():
        archives.extend(sorted(directory.glob("*.tar.gz")))

by_id = {}
for archive in archives:
    with tarfile.open(archive, "r:gz") as handle:
        members = handle.getmembers()
        if not members:
            raise SystemExit(f"{archive}: empty archive")
        top = members[0].name.rstrip("/").split("/")[0]
        if not top:
            raise SystemExit(f"{archive}: archive has no top-level module directory")
        for member in members:
            parts = member.name.split("/")
            if member.name.startswith("/") or any(part in ("", ".", "..") for part in parts):
                raise SystemExit(f"{archive}: unsafe member {member.name!r}")
            if parts[0] != top:
                raise SystemExit(f"{archive}: member {member.name!r} is outside {top}/")
        manifest_member = next((member for member in members if member.name == f"{top}/module.json"), None)
        if manifest_member is None:
            raise SystemExit(f"{archive}: missing {top}/module.json")
        source = handle.extractfile(manifest_member)
        manifest = json.loads(source.read().decode("utf-8"))
    module_id = manifest.get("id")
    version = manifest.get("version")
    if module_id != top:
        raise SystemExit(f"{archive}: manifest id {module_id!r} does not match directory {top!r}")
    expected_name = f"{module_id}-{version}.tar.gz"
    if archive.name != expected_name:
        raise SystemExit(f"{archive}: expected archive name {expected_name}")
    if module_id in by_id:
        raise SystemExit(f"{archive}: duplicate produced archive for module {module_id}")
    by_id[module_id] = (archive, version)

rows = [line.split("\t") for line in stage_map.read_text(encoding="utf-8").splitlines() if line]
expected = {row[0]: (row[1], row[2]) for row in rows}
missing = sorted(set(expected) - set(by_id))
extra = sorted(set(by_id) - set(expected))
if missing:
    raise SystemExit(f"missing built archive(s) for official add-ons: {', '.join(missing)}")
if extra:
    raise SystemExit(f"unexpected archive(s) outside the official allowlist: {', '.join(extra)}")
for module_id, (version, registry_id) in sorted(expected.items()):
    archive, built_version = by_id[module_id]
    if built_version != version:
        raise SystemExit(
            f"{module_id}: built version {built_version} does not match registry entry version {version}"
        )
    destination = out / "registries" / registry_id / "packages" / archive.name
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(archive, destination)
print(f"build-official-addons: staged {len(rows)} official add-on package(s)", file=sys.stderr)
PY
then
    fail "produced packages do not match the official registry allowlist"
fi

# 5. Build and sign every schema-3 child registry and the root index.
build_set_args=(
    --root "$out"
    --name "Rook official registries"
    --issued-at "$issued_at"
    --expires-days "$expires_days"
    --key "$registry_key"
)
if [ -n "$package_base_url" ]; then
    build_set_args+=(--package-base-url "$package_base_url")
fi
python3 "$registry_root/scripts/build-registry-set.py" "${build_set_args[@]}" ||
    fail "could not build/sign the schema-3 child registries and root index"
rm -rf "$out/scripts"

# 6. Native publication gate over every staged child registry, and registry verification.
while IFS= read -r registry_id; do
    [ -n "$registry_id" ] || continue
    registry_dir="$out/registries/$registry_id"
    [ -d "$registry_dir/packages" ] || continue
    "$rl" --no-color module registry check "$registry_dir" \
        --trust-key "$module_public_effective" >/dev/null ||
        fail "native package gate rejected staged registry '$registry_id'"
done < <(cut -f3 "$stage_map" | LC_ALL=C sort -u)
RL_REGISTRY_TRUST_KEY="$registry_public_effective" \
    "$rl" --no-color module registry verify --registry "$out/index.json" >/dev/null ||
    fail "signed root index failed registry verification"

# 7. Extract the exact published allowlist and build/sign the official-addons inventory.
# The inventory wrapper refuses an output that overlaps its registry source tree; stage it in
# the scratch work tree, then move the verified per-RID directory into the published candidate.
inventory_root="$work/inventory"
inventory_args=(
    build
    --registry-root "$out"
    --host-release "$host_release"
    --out "$inventory_root"
    --channel "$channel"
    --generation "$generation"
    --issued-at "$issued_at"
    --expires-at "$expires_at"
    --rid "$rid"
    --module-trust-key "$module_public_effective"
    --registry-trust-key "$registry_public_effective"
    --update-key "$update_key"
    --update-public-key "$update_public_effective"
    --tool "$inventory_tool"
)
if [ -n "$update_previous_key" ]; then
    inventory_args+=(--update-previous-key "$update_previous_key")
    if [ -n "$update_previous_public_key" ]; then
        inventory_args+=(--update-previous-public-key "$update_previous_public_key")
    else
        [ -n "$update_previous_anchor_sha256" ] || fail \
            "a rotation release needs --update-previous-public-key or --update-previous-anchor-sha256"
        inventory_args+=(--update-previous-anchor-sha256 "$update_previous_anchor_sha256")
    fi
fi
"$root/scripts/official-addons-inventory.sh" "${inventory_args[@]}" ||
    fail "could not build/sign the official-addons inventory"
staged_inventory="$inventory_root/official-addons/$channel/$rid/inventory.v1.json"
[ -s "$staged_inventory" ] || fail "official-addons inventory was not written"
mkdir -p "$out/official-addons/$channel"
cp -a "$inventory_root/official-addons/$channel/$rid" "$out/official-addons/$channel/$rid"

# 8. Final fail-closed checks: no key material, no developer registry, inventory verifies.
for value in "$issued_at"; do [ -n "$value" ] || fail "issuedAt is empty"; done
inventory_path="$out/official-addons/$channel/$rid/inventory.v1.json"
if grep -R -I -l -- 'PRIVATE KEY' "$out" >/dev/null 2>&1; then
    fail "private key material leaked into $out"
fi
[ ! -e "$out/registries/dev" ] || fail "developer registry dev must not be staged"
[ -s "$inventory_path" ] || fail "official-addons inventory $inventory_path was not written"
[ -s "$inventory_path.sig" ] || fail "official-addons primary signature is missing"
verify_inventory_args=(
    verify
    --inventory "$inventory_path"
    --registry-root "$out"
    --host-release "$host_release"
    --rid "$rid"
    --module-trust-key "$module_public_effective"
    --registry-trust-key "$registry_public_effective"
    --update-public-key "$update_public_effective"
    --tool "$inventory_tool"
)
if [ -n "$update_previous_key" ]; then
    previous_anchor_for_verify="$update_previous_public_key"
    if [ -z "$previous_anchor_for_verify" ]; then
        previous_anchor_for_verify="$work/previous-update-public.pem"
        openssl pkey -in "$update_previous_key" -pubout -out "$previous_anchor_for_verify" 2>/dev/null ||
            fail "could not derive the previous update public anchor"
    fi
    verify_inventory_args+=(--update-previous-public-key "$previous_anchor_for_verify")
fi
"$root/scripts/official-addons-inventory.sh" "${verify_inventory_args[@]}" >/dev/null ||
    fail "staged official-addons inventory failed final verification"

entries=$(jq -r '.entries | length' "$inventory_path") ||
    fail "could not read staged inventory"
printf 'official add-ons staged in %s: %s entries, RID %s, channel %s, generation %s\n' \
    "$out" "$entries" "$rid" "$channel" "$generation"
