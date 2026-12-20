#!/usr/bin/env bash
# Build, sign and verify the update-key-signed official-addons inventory from a staged registry
# tree. The exact module allowlist is derived from enabled non-developer child registries and
# their staged package archives; no directory is discovered implicitly. Child registry signatures
# and signature-version-6 package manifests are verified under explicit public keys. All signing
# uses the update-role key and every failure (missing key/anchor/signature/archive, forged package
# or registry signature, reserved-id collision, stale child registry, RID mismatch) is fatal before
# an output is considered valid.
#
# Usage:
#   scripts/official-addons-inventory.sh build \
#     --registry-root DIR --host-release FILE --out DIR \
#     --channel CHANNEL --generation N --rid RID \
#     --module-trust-key PEM --registry-trust-key PEM \
#     --update-key PEM --update-public-key PEM \
#     [--issued-at ISO --expires-at ISO] \
#     [--update-previous-key PEM (--update-previous-public-key PEM | --update-previous-anchor-sha256 HEX)] \
#     [--tool Re.ReleaseInventory.dll]
#   scripts/official-addons-inventory.sh verify \
#     --inventory FILE --host-release FILE --rid RID --update-public-key PEM \
#     --module-trust-key PEM --registry-trust-key PEM \
#     [--update-previous-public-key PEM] [--registry-root DIR | --module DIR ...] \
#     [--tool Re.ReleaseInventory.dll]
set -euo pipefail

invocation_cwd=$(pwd -P)
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
mode=${1:-}
[ "$#" -gt 0 ] && shift

fail() {
    printf 'official-addons-inventory: %s\n' "$*" >&2
    exit 1
}

usage() {
    sed -n '2,24p' "$0" | sed 's/^# \{0,1\}//' >&2
    exit 2
}

for tool in openssl python3 jq tar sha256sum realpath; do
    command -v "$tool" >/dev/null || fail "$tool is required"
done

registry_root=""
host_release=""
out=""
channel="stable"
generation="1"
issued_at=""
expires_at=""
rid="linux-x64"
module_trust_key=""
registry_trust_key=""
update_key="${RL_UPDATE_SIGNING_KEY:-}"
update_public_key=""
update_previous_key="${RL_UPDATE_PREVIOUS_SIGNING_KEY:-}"
update_previous_public_key=""
update_previous_anchor_sha256="${UPDATE_PREVIOUS_ANCHOR_SHA256:-${RL_UPDATE_PREVIOUS_ANCHOR_SHA256:-}}"
inventory_tool="${RL_RELEASE_INVENTORY_TOOL:-}"
inventory=""
modules=()

while [ "$#" -gt 0 ]; do
    case "$1" in
        --registry-root) [ "$#" -ge 2 ] || usage; registry_root=$2; shift 2 ;;
        --host-release) [ "$#" -ge 2 ] || usage; host_release=$2; shift 2 ;;
        --out) [ "$#" -ge 2 ] || usage; out=$2; shift 2 ;;
        --channel) [ "$#" -ge 2 ] || usage; channel=$2; shift 2 ;;
        --generation) [ "$#" -ge 2 ] || usage; generation=$2; shift 2 ;;
        --issued-at) [ "$#" -ge 2 ] || usage; issued_at=$2; shift 2 ;;
        --expires-at) [ "$#" -ge 2 ] || usage; expires_at=$2; shift 2 ;;
        --rid) [ "$#" -ge 2 ] || usage; rid=$2; shift 2 ;;
        --module-trust-key) [ "$#" -ge 2 ] || usage; module_trust_key=$2; shift 2 ;;
        --registry-trust-key) [ "$#" -ge 2 ] || usage; registry_trust_key=$2; shift 2 ;;
        --update-key) [ "$#" -ge 2 ] || usage; update_key=$2; shift 2 ;;
        --update-public-key) [ "$#" -ge 2 ] || usage; update_public_key=$2; shift 2 ;;
        --update-previous-key) [ "$#" -ge 2 ] || usage; update_previous_key=$2; shift 2 ;;
        --update-previous-public-key) [ "$#" -ge 2 ] || usage; update_previous_public_key=$2; shift 2 ;;
        --update-previous-anchor-sha256) [ "$#" -ge 2 ] || usage; update_previous_anchor_sha256=$2; shift 2 ;;
        --inventory) [ "$#" -ge 2 ] || usage; inventory=$2; shift 2 ;;
        --module) [ "$#" -ge 2 ] || usage; modules+=("$2"); shift 2 ;;
        --tool|--inventory-tool) [ "$#" -ge 2 ] || usage; inventory_tool=$2; shift 2 ;;
        -h|--help) usage ;;
        *) printf 'official-addons-inventory: unknown argument %s\n' "$1" >&2; usage ;;
    esac
done

[ -z "$out" ] || [ ! -L "$out" ] || fail \
    "refusing unsafe output path '$out': output must not be a symlink"
canon() { realpath -m -- "$1"; }
canon_var() {
    local name=$1 value
    value=${!name:-}
    [ -n "$value" ] || return 0
    printf -v "$name" '%s' "$(canon "$value")"
}
root=$(canon "$root")
for name in registry_root host_release out inventory module_trust_key registry_trust_key \
    update_key update_public_key update_previous_key update_previous_public_key inventory_tool; do
    canon_var "$name"
done
if [ "${#modules[@]}" -gt 0 ]; then
    canonical_modules=()
    for directory in "${modules[@]}"; do
        canonical_modules+=("$(canon "$directory")")
    done
    modules=("${canonical_modules[@]}")
fi

resolve_inventory_tool() {
    if [ -z "$inventory_tool" ]; then
        for candidate in \
            "$root/tools/Re.ReleaseInventory/bin/Release/net10.0/Re.ReleaseInventory.dll" \
            "$root/tools/Re.ReleaseInventory/bin/Debug/net10.0/Re.ReleaseInventory.dll"; do
            if [ -f "$candidate" ]; then
                inventory_tool=$candidate
                break
            fi
        done
    fi
    [ -n "$inventory_tool" ] && [ -f "$inventory_tool" ] || fail \
        "Re.ReleaseInventory tool not found (pass --tool or build tools/Re.ReleaseInventory)"
}

run_inventory_tool() {
    case "$inventory_tool" in
        *.dll) dotnet "$inventory_tool" official-addons "$@" ;;
        *) "$inventory_tool" official-addons "$@" ;;
    esac
}

validate_channel() {
    [[ "$channel" =~ ^[a-z0-9][a-z0-9-]{0,31}$ ]] || fail \
        "channel '$channel' is not a canonical channel token"
}

validate_rid() {
    [ -n "$rid" ] || fail "--rid is required"
    [[ "$rid" =~ ^[a-z0-9][a-z0-9._-]{0,63}$ ]] || fail \
        "RID '$rid' is not a canonical path-safe RID token"
}

public_key_fingerprint() {
    openssl pkey -pubin -in "$1" -pubout 2>/dev/null |
        sha256sum | awk '{print $1}'
}

private_key_public_fingerprint() {
    openssl pkey -in "$1" -pubout 2>/dev/null |
        sha256sum | awk '{print $1}'
}

check_private_key() {
    local label=$1 path=$2
    [ -n "$path" ] || fail "$label private key is required"
    [ -f "$path" ] || fail "$label private key '$path' is missing"
    grep -q 'PRIVATE KEY' "$path" || fail "$label key '$path' is not a private key PEM"
    openssl pkey -in "$path" -text -noout 2>/dev/null |
        grep -Eq 'prime256v1|P-256' || fail "$label key '$path' is not an ECDSA P-256 key"
}

check_public_key() {
    local label=$1 path=$2
    [ -n "$path" ] || fail "$label public key is required"
    [ -f "$path" ] || fail "$label public key '$path' is missing"
    openssl pkey -pubin -in "$path" -text -noout 2>/dev/null |
        grep -Eq 'prime256v1|P-256' || fail "$label key '$path' is not an ECDSA P-256 public key"
}

verify_update_keys() {
    check_private_key update "$update_key"
    if [ -z "$update_public_key" ]; then
        update_public_key=$(mktemp "${TMPDIR:-/tmp}/official-update-anchor.XXXXXX")
        update_public_tmp=$update_public_key
        "$root/scripts/update-anchor-public-key.sh" >"$update_public_key" ||
            fail "could not read the compiled update-role anchor"
    fi
    check_public_key update "$update_public_key"
    local expected actual
    expected=$(public_key_fingerprint "$update_public_key") ||
        fail "update public anchor '$update_public_key' could not be read"
    actual=$(private_key_public_fingerprint "$update_key") ||
        fail "update private key '$update_key' could not be read"
    [ "$expected" = "$actual" ] || fail \
        "update private key public fingerprint $actual does not match the update anchor $expected"

    previous_public=""
    if [ -n "$update_previous_key" ]; then
        check_private_key "previous update" "$update_previous_key"
        if [ -n "$update_previous_public_key" ]; then
            check_public_key "previous update" "$update_previous_public_key"
            local previous_expected previous_actual
            previous_expected=$(public_key_fingerprint "$update_previous_public_key") ||
                fail "previous update public anchor '$update_previous_public_key' could not be read"
            previous_actual=$(private_key_public_fingerprint "$update_previous_key") ||
                fail "previous update private key '$update_previous_key' could not be read"
            [ "$previous_expected" = "$previous_actual" ] || fail \
                "previous update private key public fingerprint $previous_actual does not match its public anchor $previous_expected"
            previous_public=$update_previous_public_key
        elif [ -n "$update_previous_anchor_sha256" ]; then
            [[ "$update_previous_anchor_sha256" =~ ^[0-9a-f]{64}$ ]] || fail \
                "previous update anchor SHA-256 '$update_previous_anchor_sha256' is not 64 lowercase hex"
            local previous_actual
            previous_actual=$(private_key_public_fingerprint "$update_previous_key") ||
                fail "previous update private key '$update_previous_key' could not be read"
            [ "$previous_actual" = "$update_previous_anchor_sha256" ] || fail \
                "previous update private key public fingerprint $previous_actual does not match UPDATE_PREVIOUS_ANCHOR_SHA256 $update_previous_anchor_sha256"
            previous_public=$(mktemp "${TMPDIR:-/tmp}/official-previous-anchor.XXXXXX")
            previous_public_tmp=$previous_public
            openssl pkey -in "$update_previous_key" -pubout -out "$previous_public" 2>/dev/null ||
                fail "could not derive the previous update public anchor"
        else
            fail "a previous update key requires --update-previous-public-key or --update-previous-anchor-sha256"
        fi
    elif [ -n "$update_previous_public_key" ]; then
        check_public_key "previous update" "$update_previous_public_key"
        previous_public=$update_previous_public_key
    fi
    if [ -n "$previous_public" ]; then
        local current_fp previous_fp
        current_fp=$(public_key_fingerprint "$update_public_key") ||
            fail "could not read the current update anchor"
        previous_fp=$(public_key_fingerprint "$previous_public") ||
            fail "could not read the previous update anchor"
        [ "$current_fp" != "$previous_fp" ] || fail \
            "current and previous update anchors must be distinct"
    fi
}

check_distinct_update_anchors() {
    local current=$1 previous=$2 current_fp previous_fp
    [ -n "$previous" ] || return 0
    current_fp=$(public_key_fingerprint "$current") ||
        fail "current update anchor '$current' could not be read"
    previous_fp=$(public_key_fingerprint "$previous") ||
        fail "previous update anchor '$previous' could not be read"
    [ "$current_fp" != "$previous_fp" ] || fail \
        "current and previous update anchors must be distinct"
}

cleanup() {
    [ -z "${work:-}" ] || rm -rf "$work"
    [ -z "${update_public_tmp:-}" ] || rm -f "$update_public_tmp"
    [ -z "${previous_public_tmp:-}" ] || rm -f "$previous_public_tmp"
}
trap cleanup EXIT

case "$mode" in
    build)
        [ -n "$registry_root" ] || fail "--registry-root is required"
        [ -d "$registry_root" ] || fail "registry root '$registry_root' does not exist"
        [ -n "$host_release" ] || fail "--host-release is required"
        [ -f "$host_release" ] || fail "host release inventory '$host_release' is missing"
        [ -n "$out" ] || fail "--out is required"
        validate_channel
        validate_rid
        [[ "$generation" =~ ^[1-9][0-9]*$ ]] || fail "generation '$generation' must be a positive integer"
        resolve_inventory_tool
        safety_inputs=(
            --input "$registry_root"
        )
        for value in "$module_trust_key" "$registry_trust_key" "$update_key" \
            "$update_public_key" "$update_previous_key" "$update_previous_public_key" \
            "$host_release" "$inventory_tool"; do
            [ -z "$value" ] || safety_inputs+=(--input "$value")
        done
        out=$(python3 "$root/scripts/path-safety.py" \
            --label "official-addons-inventory" --output "$out" --cwd "$invocation_cwd" \
            --protect "$root" --protect "$registry_root" \
            "${safety_inputs[@]}") || fail \
            "refusing unsafe output path '$out'"
        [ -n "$module_trust_key" ] || fail "--module-trust-key is required"
        [ -n "$registry_trust_key" ] || fail "--registry-trust-key is required"
        check_public_key "module trust" "$module_trust_key"
        check_public_key "registry trust" "$registry_trust_key"
        verify_update_keys

        if [ -z "$issued_at" ] || [ -z "$expires_at" ]; then
            defaults=$(python3 - <<'PY'
from datetime import datetime, timedelta, timezone
now = datetime.now(timezone.utc)
fmt = lambda value: value.strftime("%Y-%m-%dT%H:%M:%S") + f".{value.microsecond:06d}0Z"
print(fmt(now))
print(fmt(now + timedelta(days=90)))
PY
)
            [ -n "$issued_at" ] || issued_at=$(printf '%s\n' "$defaults" | sed -n '1p')
            [ -n "$expires_at" ] || expires_at=$(printf '%s\n' "$defaults" | sed -n '2p')
        fi

        work=$(mktemp -d "${TMPDIR:-/tmp}/official-addons-inventory.XXXXXX")
        allowlist="$work/allowlist"
        python3 "$root/scripts/official-addons-allowlist.py" \
            --registry-trust-key "$registry_trust_key" \
            "$registry_root" "$host_release" "$work/modules" "$allowlist" ||
            fail "the staged registry tree does not describe an exact official add-on allowlist"
        module_dirs=()
        while IFS= read -r directory; do
            [ -n "$directory" ] || continue
            [ -d "$directory" ] || fail "allowlisted module directory '$directory' is missing"
            module_dirs+=("$directory")
        done <"$allowlist"
        [ "${#module_dirs[@]}" -gt 0 ] || fail "the official add-on allowlist is empty"

        target="$work/published/official-addons/$channel/$rid"
        mkdir -p "$target"
        inventory="$target/inventory.v1.json"

        run_inventory_tool build \
            "$channel" "$generation" "$issued_at" "$expires_at" "$rid" "$inventory" \
            --module-trust-key "$module_trust_key" \
            --host-release "$host_release" "${module_dirs[@]}" >/dev/null ||
            fail "official-addons build failed"

        if [ -n "$update_previous_key" ]; then
            run_inventory_tool sign "$inventory" "$update_key" "$update_previous_key" \
                --host-release "$host_release" --host-rid "$rid" >/dev/null ||
                fail "official-addons rotation signing failed"
        else
            run_inventory_tool sign "$inventory" "$update_key" \
                --host-release "$host_release" --host-rid "$rid" >/dev/null ||
                fail "official-addons signing failed"
        fi
        [ -s "$inventory.sig" ] || fail "official-addons signature '$inventory.sig' was not written"

        anchors=(--anchor "$update_public_key")
        if [ -n "$previous_public" ]; then
            anchors+=(--anchor "$previous_public")
        fi
        verify_args=("$inventory" "${anchors[@]}" --host-release "$host_release" --host-rid "$rid" \
            --module-trust-key "$module_trust_key")
        for directory in "${module_dirs[@]}"; do
            verify_args+=(--module "$directory")
        done
        run_inventory_tool verify "${verify_args[@]}" >/dev/null ||
            fail "official-addons signature or entry verification failed"

        if grep -R -I -l -- 'PRIVATE KEY' "$target" >/dev/null 2>&1; then
            rm -rf "$target"
            fail "private key material appeared in the published inventory directory"
        fi
        unexpected=$(find "$target" -mindepth 1 -maxdepth 1 \
            ! -name inventory.v1.json \
            ! -name inventory.v1.json.sig \
            ! -name inventory.v1.json.sig.next -print)
        [ -z "$unexpected" ] || {
            rm -rf "$target"
            fail "unexpected files in the published inventory directory: $unexpected"
        }
        final_target="$out/official-addons/$channel/$rid"
        rm -rf "$final_target"
        mkdir -p "$(dirname "$final_target")"
        cp -a "$target" "$final_target" || fail "could not publish the inventory directory"
        published_inventory="$final_target/inventory.v1.json"
        printf 'official-addons-inventory: built %s generation %s for %s at %s\n' \
            "$channel" "$generation" "$rid" "$published_inventory"
        ;;
    verify)
        [ -n "$inventory" ] || fail "--inventory is required"
        [ -f "$inventory" ] || fail "inventory '$inventory' is missing"
        [ -n "$host_release" ] || fail "--host-release is required"
        [ -f "$host_release" ] || fail "host release inventory '$host_release' is missing"
        validate_rid
        [ -n "$update_public_key" ] || fail "--update-public-key is required"
        resolve_inventory_tool
        check_public_key update "$update_public_key"
        previous_public=""
        if [ -n "$update_previous_public_key" ]; then
            check_public_key "previous update" "$update_previous_public_key"
            previous_public=$update_previous_public_key
        fi
        check_distinct_update_anchors "$update_public_key" "$previous_public"
        verify_args=("$inventory" --anchor "$update_public_key")
        if [ -n "$previous_public" ]; then
            verify_args+=(--anchor "$previous_public")
        fi
        verify_args+=(--host-release "$host_release" --host-rid "$rid")
        if [ -n "$registry_root" ]; then
            [ -d "$registry_root" ] || fail "registry root '$registry_root' does not exist"
            [ -n "$registry_trust_key" ] || fail "--registry-trust-key is required with --registry-root"
            [ -n "$module_trust_key" ] || fail "--module-trust-key is required with --registry-root"
            check_public_key "registry trust" "$registry_trust_key"
            check_public_key "module trust" "$module_trust_key"
            work=$(mktemp -d "${TMPDIR:-/tmp}/official-addons-verify.XXXXXX")
            allowlist="$work/allowlist"
            python3 "$root/scripts/official-addons-allowlist.py" \
                --registry-trust-key "$registry_trust_key" \
                "$registry_root" "$host_release" "$work/modules" "$allowlist" ||
                fail "the staged registry tree does not describe an exact official add-on allowlist"
            verify_args+=(--module-trust-key "$module_trust_key")
            while IFS= read -r directory; do
                [ -n "$directory" ] || continue
                verify_args+=(--module "$directory")
            done <"$allowlist"
        else
            if [ "${#modules[@]}" -gt 0 ]; then
                [ -n "$module_trust_key" ] || fail "--module-trust-key is required with --module"
                check_public_key "module trust" "$module_trust_key"
                verify_args+=(--module-trust-key "$module_trust_key")
            fi
            for directory in "${modules[@]}"; do
                [ -d "$directory" ] || fail "module directory '$directory' does not exist"
                verify_args+=(--module "$directory")
            done
        fi
        if grep -R -I -l -- 'PRIVATE KEY' "$(dirname "$inventory")" >/dev/null 2>&1; then
            fail "private key material appears beside the inventory"
        fi
        run_inventory_tool verify "${verify_args[@]}" >/dev/null ||
            fail "official-addons verification failed"
        printf 'official-addons-inventory: verified %s for %s\n' "$inventory" "$rid"
        ;;
    *)
        usage
        ;;
esac
