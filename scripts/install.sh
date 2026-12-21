#!/usr/bin/env bash
# Install a published rl Linux archive for the current user.
#
# Usage:
#   scripts/install.sh [--sha256 HEX | --no-verify] [--completion bash|zsh|fish|powershell] [ARCHIVE]
#   scripts/install.sh --uninstall
#
# ARCHIVE defaults to artifacts/rl-linux-x64.tar.gz next to this repository and must contain
# ./rl with its native libraries beside it, ./modules/ and ./sdk-feed/. When SHA256SUMS and its
# SHA256SUMS.sig (or rotation-release SHA256SUMS.sig.next) sit beside the archive, a signature is
# verified against the official release key or RL_UPDATE_TRUST_KEY/RL_UPDATE_PREVIOUS_TRUST_KEY
# before the digest is checked; a lone <ARCHIVE>.sha256 is verified as before. --sha256 HEX pins
# the digest explicitly, and --no-verify skips verification only when asked. The CLI tree is
# installed under ${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli, apart from the desktop
# bundle at .../rook/app, and exposed as ~/.local/bin/rl.
set -euo pipefail

completion=""
archive=""
uninstall=false
no_verify=false
expected_sha256=""
while [ "$#" -gt 0 ]; do
    case "$1" in
        --uninstall)
            uninstall=true
            shift
            ;;
        --completion)
            [ "$#" -ge 2 ] || { printf 'install: --completion needs a shell\n' >&2; exit 2; }
            completion="$2"
            shift 2
            ;;
        --completion=*)
            completion="${1#--completion=}"
            shift
            ;;
        --sha256)
            [ "$#" -ge 2 ] || { printf 'install: --sha256 needs a hex digest\n' >&2; exit 2; }
            expected_sha256="$2"
            shift 2
            ;;
        --sha256=*)
            expected_sha256="${1#--sha256=}"
            shift
            ;;
        --no-verify)
            no_verify=true
            shift
            ;;
        -h|--help)
            sed -n '2,15p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        -*)
            printf 'install: unknown option %s\n' "$1" >&2
            exit 2
            ;;
        *)
            [ -z "$archive" ] || { printf 'install: only one archive may be given\n' >&2; exit 2; }
            archive="$1"
            shift
            ;;
    esac
done

case "$completion" in
    ""|bash|zsh|fish|powershell) ;;
    *) printf 'install: unsupported completion shell %s\n' "$completion" >&2; exit 2 ;;
esac
if [ "$no_verify" = true ] && [ -n "$expected_sha256" ]; then
    printf 'install: --no-verify conflicts with --sha256\n' >&2
    exit 2
fi

data_root="${XDG_DATA_HOME:-$HOME/.local/share}"
cache_root="${XDG_CACHE_HOME:-$HOME/.cache}/rook"
rook_root="$data_root/rook"
cli="$rook_root/cli"
bin_dir="$HOME/.local/bin"

fail() { printf 'install: %s\n' "$1" >&2; exit 1; }

if [ "$uninstall" = true ]; then
    rm -f "$bin_dir/rl" "$bin_dir/rl-complete" "$cache_root/completion.json"
    rm -rf "$cli" "$cli.previous" "$rook_root/.transactions" "$rook_root/.updater"
    # `rl update rollback` leaves the replaced tree as cli.failed-<id> for diagnosis.
    for leftover in "$rook_root"/cli.failed-*; do
        if [ -e "$leftover" ]; then
            rm -rf "$leftover"
        fi
    done
    printf 'removed the rl CLI from %s; the desktop bundle, product data and game modules were preserved.\n' "$cli"
    exit 0
fi

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/.." && pwd)
archive="${archive:-$repo/artifacts/rl-linux-x64.tar.gz}"

[ -f "$archive" ] || fail "archive not found: $archive"
command -v tar >/dev/null || fail 'tar is required'

staging="$rook_root/.rl-install.$$"
trap 'rm -rf "$staging"' EXIT

# The official release public key (ECDSA P-256). It verifies SHA256SUMS.sig beside an archive;
# the private half never exists in this repository. A deployment that publishes its own release
# replaces the anchor with RL_UPDATE_TRUST_KEY=<public.pem>.
official_release_public_key=$(
    cat <<'PEM'
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEfVhUor8BxXCkw1yY42NvjIrh82Th
TekC59YCtvcLtd9HngMKPoeHu33zhtoeUiZdWHXog+hug/jNMaaTvuKcBg==
-----END PUBLIC KEY-----
PEM
)

# A checksum file holds the digest in its first field, as `sha256sum` writes it.
verify_archive() {
    wanted=$1
    command -v sha256sum >/dev/null || fail 'sha256sum (coreutils) is required to verify a checksum'
    wanted=$(printf '%s' "$wanted" | tr 'A-F' 'a-f')
    case "$wanted" in
        *[!0-9a-f]*|'') fail "invalid sha256 digest: $wanted" ;;
    esac
    [ "${#wanted}" -eq 64 ] || fail "invalid sha256 digest: $wanted"
    actual=$(sha256sum "$archive" | awk '{print $1}')
    [ "$actual" = "$wanted" ] || fail \
      "checksum mismatch for $archive: expected $wanted, got $actual"
    printf 'verified sha256: %s\n' "$actual"
}

# The digest the sums file records for one archive, or nothing when it has no entry.
digest_from_sums() {
    awk -v name="$2" '
        { file = $2; sub(/^\*/, "", file); sub(/^\.\//, "", file) }
        file == name { print $1; exit }
    ' "$1"
}

# A SHA256SUMS.sig (or a rotation release's SHA256SUMS.sig.next) proves the sums file came from the
# holder of a configured release key; it says nothing about the archive until the digest it names
# matches the bytes on disk. During a rotation window the primary signature is old-signed and the
# next signature is signed by the anchor this installer embeds; both are accepted, never required.
verify_sums_signature() {
    sums=$1
    command -v openssl >/dev/null || fail 'openssl is required to verify SHA256SUMS.sig'
    key="$staging/release-public.pem"
    previous_key="$staging/release-previous-public.pem"
    mkdir -p "$staging"
    keys=()
    trust_key="${RL_UPDATE_TRUST_KEY:-}"
    if [ -n "$trust_key" ]; then
        [ -f "$trust_key" ] || \
          fail "RL_UPDATE_TRUST_KEY is not a file: $trust_key"
        cp "$trust_key" "$key"
        keys+=("$key")
    else
        printf '%s\n' "$official_release_public_key" >"$key"
        keys+=("$key")
    fi
    previous_trust_key="${RL_UPDATE_PREVIOUS_TRUST_KEY:-}"
    if [ -n "$previous_trust_key" ]; then
        [ -f "$previous_trust_key" ] || \
          fail "RL_UPDATE_PREVIOUS_TRUST_KEY is not a file: $previous_trust_key"
        cp "$previous_trust_key" "$previous_key"
        keys+=("$previous_key")
    fi
    signed=false
    for signature in "$sums.sig" "$sums.sig.next"; do
        [ -f "$signature" ] || continue
        signed=true
        for candidate in "${keys[@]}"; do
            if openssl dgst -sha256 -verify "$candidate" -signature "$signature" "$sums" \
                >/dev/null 2>&1; then
                printf 'verified release signature: %s\n' "$signature"
                return 0
            fi
        done
    done
    if [ "$signed" = false ]; then
        fail "no SHA256SUMS signature beside $sums"
    fi
    fail "signature verification failed for $sums; the checksums are not from a configured release key"
}

sums="$(dirname "$archive")/SHA256SUMS"
if [ "$no_verify" = true ]; then
    printf 'install: checksum verification skipped by --no-verify\n' >&2
elif [ -n "$expected_sha256" ]; then
    verify_archive "$expected_sha256"
elif [ -f "$sums" ]; then
    if [ -f "$sums.sig" ] || [ -f "$sums.sig.next" ]; then
        verify_sums_signature "$sums"
    else
        printf 'install: %s is not signed; its digests are not authenticated by the release key\n' \
          "$sums" >&2
    fi
    sums_digest=$(digest_from_sums "$sums" "$(basename "$archive")")
    [ -n "$sums_digest" ] || fail "SHA256SUMS has no entry for $(basename "$archive")"
    verify_archive "$sums_digest"
elif [ -f "$archive.sha256" ]; then
    read -r sibling_sha256 _ <"$archive.sha256" || true
    [ -n "${sibling_sha256:-}" ] || fail "checksum file is empty: $archive.sha256"
    verify_archive "$sibling_sha256"
else
    printf 'install: no checksum beside %s; the archive is unverified (pass --sha256 or --no-verify to be explicit)\n' \
      "$archive" >&2
fi

mkdir -p "$staging" "$bin_dir"
members="$staging.members.$$"
members_verbose="$staging.members-verbose.$$"
members_found="$staging.members-found.$$"
trap 'rm -rf "$staging" "$members" "$members_verbose" "$members_found"' EXIT
if ! tar -tzf "$archive" >"$members"; then
    fail 'archive listing failed'
fi
[ -s "$members" ] || fail 'archive is empty'
if grep -Eq '(^/|(^|/)\.\.(/|$))' "$members"; then
    fail 'archive contains an unsafe path'
fi
if ! tar -tvzf "$archive" >"$members_verbose"; then
    fail 'archive member listing failed'
fi
if grep -Ev '^[d-]' "$members_verbose" >"$members_found"; then
    fail 'archive contains a link, device, or other non-regular entry'
fi
[ ! -s "$members_found" ] || fail 'archive contains a link, device, or other non-regular entry'
tar -xzf "$archive" -C "$staging"
find "$staging" -mindepth 1 ! \( -type f -o -type d \) -print >"$members_found"
[ ! -s "$members_found" ] || fail 'archive extracted a link, device, or other non-regular entry'
[ -x "$staging/rl" ] || fail 'archive has no executable rl'
for library in libSkiaSharp.so libe_sqlite3.so; do
    [ -f "$staging/$library" ] || fail "archive has no $library beside rl"
done
[ -d "$staging/modules" ] || fail 'archive has no modules directory'

# Replace the tree by rename so a running rl keeps its old files open until it exits.
old="$rook_root/.rl-old.$$"
if [ -d "$cli" ]; then mv "$cli" "$old"; fi
if ! mv "$staging" "$cli"; then
    [ -d "$old" ] && mv "$old" "$cli"
    fail 'could not move the new tree into place'
fi
rm -rf "$old"
ln -sfn "$cli/rl" "$bin_dir/rl"

completion_args=()
if [ -x "$cli/rl-complete" ]; then
    # The frontend is a tiny AOT executable. A symlink keeps it on the same atomic tree swap as
    # rl, so an update replaces both at once.
    ln -sfn "$cli/rl-complete" "$bin_dir/rl-complete"
    completion_args=(--frontend rl-complete)
    mkdir -p "$cache_root"
    # One slow composition now writes the snapshot. Every later Tab is answered by rl-complete;
    # a changed module or profile makes the snapshot a miss and the next live completion rewrites it.
    "$bin_dir/rl" completion complete -- 'rl ' >/dev/null 2>&1 || true
fi

if [ -n "$completion" ]; then
    case "$completion" in
        bash)
            dir="$data_root/bash-completion/completions"
            mkdir -p "$dir"
            "$bin_dir/rl" completion bash "${completion_args[@]}" > "$dir/rl"
            ;;
        zsh)
            dir="$data_root/zsh/site-functions"
            mkdir -p "$dir"
            "$bin_dir/rl" completion zsh "${completion_args[@]}" > "$dir/_rl"
            ;;
        fish)
            dir="${XDG_CONFIG_HOME:-$HOME/.config}/fish/completions"
            mkdir -p "$dir"
            "$bin_dir/rl" completion fish "${completion_args[@]}" > "$dir/rl.fish"
            ;;
        powershell)
            # PowerShell does not scan a completion directory; --install writes the file and
            # prints the dot-source line for the user's profile.
            "$bin_dir/rl" completion powershell "${completion_args[@]}" --install
            ;;
    esac
fi

printf 'installed rl at %s\n' "$cli/rl"
printf 'run: %s --version\n' "$bin_dir/rl"
case ":$PATH:" in
    *":$bin_dir:"*) ;;
    *) printf 'note: %s is not on PATH\n' "$bin_dir" ;;
esac
