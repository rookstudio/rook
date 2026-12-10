#!/usr/bin/env bash
# Read-only preflight for a deliberate release reset. It never deletes a release, tag, branch or
# asset. Run it before choosing the reset version line.
#
# Usage: rook/workspace/release-reset-audit.sh [product-version] [sdk-package-version]
#
# The optional versions default to the checked-in launcher version and the Re.Module.Sdk package
# version. The audit fails when a chosen SDK version is already published on NuGet (NuGet cannot
# delete or republish a version), or when a published GitHub release is immutable.
set -euo pipefail

root=$(cd "$(dirname "$0")/../.." && pwd)
rook_root="$root/rook"
modules_root="$root/rook-modules"
registry_root="$root/rook-registry"

die() {
  printf 'release-reset-audit: %s\n' "$*" >&2
  exit 1
}

for tool in gh git curl python3; do
  command -v "$tool" >/dev/null || die "$tool is required"
done
[ -d "$rook_root" ] || die "rook checkout is missing"
[ -d "$modules_root" ] || die "rook-modules checkout is missing"
[ -d "$registry_root" ] || die "rook-registry checkout is missing"

product_version=${1:-$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' \
  "$rook_root/Directory.Build.props" | head -1)}
sdk_version=${2:-$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' \
  "$rook_root/src/Re.Module.Sdk/Re.Module.Sdk.csproj" | head -1)}
[ -n "$product_version" ] || die "could not read the launcher version"
[ -n "$sdk_version" ] || die "could not read the SDK package version"

blockers=0
warnings=0
blocker() { blockers=$((blockers + 1)); printf 'BLOCKER  %s\n' "$*" >&2; }
warning() { warnings=$((warnings + 1)); printf 'WARNING  %s\n' "$*" >&2; }
note() { printf '%-9s %s\n' "$1" "$2"; }

printf 'Release reset audit\n'
printf '  product: %s (rook)\n' "$product_version"
printf '  SDK:     %s (Re.Module.Sdk)\n\n' "$sdk_version"

printf 'GitHub releases and tags\n'
for repo in rook rook-modules rook-registry; do
  releases=$(gh api "repos/rookstudio/$repo/releases?per_page=100" --paginate \
    --jq '.[] | [.tag_name, (.immutable|tostring), (.draft|tostring)] | @tsv' 2>/dev/null) ||
    die "could not read releases for rookstudio/$repo"
  release_count=$(printf '%s\n' "$releases" | sed '/^$/d' | wc -l | tr -d ' ')
  immutable_count=$(printf '%s\n' "$releases" | awk -F '\t' '$2 == "true"' | wc -l | tr -d ' ')
  tag_count=$(git -C "$root/$repo" ls-remote --refs --tags origin 2>/dev/null | wc -l | tr -d ' ')
  note "$repo" "$release_count releases, $tag_count remote tags"
  [ "$immutable_count" -eq 0 ] ||
    blocker "$repo has $immutable_count immutable release(s); delete or migrate them before a reset"
  [ "$release_count" -eq 0 ] ||
    printf '  tags: %s\n' "$(printf '%s\n' "$releases" | cut -f1 | sed '/^$/d' | paste -sd, -)"
  [ "$tag_count" -eq 0 ] ||
    warning "$repo has remote tags; the reset removes them after the new artifacts are ready"
done

printf '\nNuGet package versions\n'
nuget_versions() {
  curl --fail --silent --show-error --location --proto '=https' --tlsv1.2 \
    "https://api.nuget.org/v3-flatcontainer/$1/index.json" |
    python3 -c 'import json,sys; print(" ".join(json.load(sys.stdin).get("versions", [])))'
}
for package in re.module.sdk re.module.contracts; do
  versions=$(nuget_versions "$package") || die "could not read NuGet versions for $package"
  note "$package" "${versions:-<none>}"
done
for package in re.module.sdk re.module.contracts; do
  versions=$(nuget_versions "$package")
  if printf '%s\n' "$versions" | tr ' ' '\n' | grep -qxF -- "$sdk_version"; then
    blocker "$package $sdk_version is already on NuGet; choose a never-published SDK version or a new package id"
  fi
done

printf '\nRegistry branch and pin\n'
if git -C "$registry_root" ls-remote --exit-code --heads origin registry >/dev/null 2>&1; then
  note registry "branch exists; a clean reset must delete it so the monotonic guard has no old baseline"
  warning "the version guard will refuse a downgrade until the branch is deleted"
else
  note registry "branch absent; the next release will create it without a version baseline"
fi

printf '\nVersion carriers\n'
note launcher "$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$rook_root/Directory.Build.props" | head -1)"
note desktop "$(sed -n 's/^version:[[:space:]]*\([^+]*\).*/\1/p' "$rook_root/apps/desktop/pubspec.yaml" | head -1)"
note daemon "$(sed -n 's:^version = "\([^"]*\)".*:\1:p' "$rook_root/daemon/Cargo.toml" | head -1)"
note sdk "$sdk_version"
modules=$(python3 - "$modules_root" <<'PY'
import json
import pathlib
import sys

root = pathlib.Path(sys.argv[1])
for path in sorted((root / "modules").glob("*/module.json")):
    try:
        print(f"{json.loads(path.read_text())['id']}={json.loads(path.read_text())['version']}")
    except (OSError, KeyError, ValueError):
        print(f"{path.parent.name}=<invalid>")
PY
)
printf '%-9s %s\n' modules "$(printf '%s\n' "$modules" | paste -sd, -)"

printf '\nSecrets (names only)\n'
for repo in rook rook-modules rook-registry; do
  note "$repo" "$(gh secret list --repo "rookstudio/$repo" --json name --jq '.[].name' 2>/dev/null | paste -sd, -)"
done

printf '\nNuGet publication lock\n'
approval=$(gh variable list --repo rookstudio/rook --json name,value   --jq '.[] | select(.name == "NUGET_PUBLISH_APPROVED") | .value' 2>/dev/null || true)
if [ -z "$approval" ]; then
  note NUGET_PUBLISH_APPROVED "unset (stable NuGet locked; prereleases below 1.0.1 allowed)"
elif [ "$approval" = "true" ]; then
  warning "NUGET_PUBLISH_APPROVED is true; stable NuGet is unlocked, delete it after the release"
else
  warning "NUGET_PUBLISH_APPROVED is set to '$approval'; only the exact value true unlocks stable publishing"
fi
platform_released=$(gh variable list --repo rookstudio/rook --json name,value --jq '.[] | select(.name == "PLATFORM_RELEASED") | .value' 2>/dev/null || true)
if [ -z "$platform_released" ]; then
  note PLATFORM_RELEASED "unset (stable NuGet locked; prereleases below 1.0.1 allowed)"
elif [ "$platform_released" = "true" ]; then
  warning "PLATFORM_RELEASED is true; stable NuGet versions are allowed, delete it after the platform release"
else
  warning "PLATFORM_RELEASED is set to '$platform_released'; only true unlocks stable versions"
fi
reviewers=$(gh api repos/rookstudio/rook/environments/production   --jq '[.protection_rules[] | select(.type == "required_reviewers")] | length' 2>/dev/null || printf '0')
if [ "${reviewers:-0}" -eq 0 ]; then
  note production "no required reviewer (prereleases unattended; stable gated by variables)"
else
  note production "required reviewer configured"
fi

printf '\n'
if [ "$blockers" -ne 0 ]; then
  printf 'RESET PREFLIGHT BLOCKED: %s blocker(s), %s warning(s)\n' "$blockers" "$warnings" >&2
  exit 1
fi
printf 'RESET PREFLIGHT OK: %s warning(s)\n' "$warnings"
