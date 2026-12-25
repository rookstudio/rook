#!/usr/bin/env bash
# Installed as current/launch, reached through one of three links in ~/.local/bin.
set -euo pipefail
build=$(dirname "$(realpath "$0")")
root=${build%/*}
unset RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY RL_RELEASE_INVENTORY RL_RELEASE_ROOT RL_MODULES ROOK_DEV_WAIT_FOR_HOST
feed=$build/feed
if [[ -d $feed ]]; then
    # An immutable index keeps browsing offline; packages are fetched only on install.
    export RL_REGISTRY=${RL_REGISTRY:-$feed/registry.json}
    export RL_REGISTRY_TRUST_KEY=$feed/registry-public.pem RL_MODULE_TRUST_KEY=$feed/module-public.pem
    export RL_REVOCATION_TRUST_KEY=$feed/revocation-public.pem RL_MODULE_REVOCATIONS=$feed/revocations.json
    export RL_MODULE_ENROLLMENT=$feed/enrollment.json RL_ENROLLMENT_TRUST_KEY=$feed/enrollment-public.pem
    export RL_UPDATE_TRUST_KEY=$feed/update-public.pem RL_OFFICIAL_ADDONS_CHANNEL=nightly
    export RL_OFFICIAL_ADDONS_INVENTORY=$feed/inventory.v1.json
fi
# Promote the bundled signed inventory through the normal verifier, not by copying cache files.
# Only bootstrap this installation's own profile. Explicit CLI profiles manage their own cache.
if [[ -d $feed && ${0##*/} != rl-complete && -z ${RL_PORTABLE_ROOT:-} &&
      ${RL_PROFILE:-$root/profile} == "$root/profile" && " $* " != *" --profile"* && " $* " != *" --root"* ]] &&
   ! cmp -s "$feed/inventory.v1.json" "$root/profile/data/rook/trust/official-addons/nightly/inventory.v1.json"; then
    flock -s -o "$root/use.lock" "$build/cli/rl" --profile "$root/profile" module official refresh >/dev/null ||
        echo 'Nightly catalog verification failed. Open Manage modules for details.' >&2
fi
# Don't redirect XDG: browsers, Steam and games must see the actual user's settings.
case ${0##*/} in
    rook-nightly) command=("$build/app/Rook.Desktop.App" --profile "$root/profile") ;;
    rl|rl-complete)
        if [[ -z ${RL_PORTABLE_ROOT:-} ]]; then export RL_PROFILE=${RL_PROFILE:-$root/profile}; fi
        command=("$build/cli/${0##*/}") ;;
    *) exit 2 ;;
esac
# The parent holds the lease. Neither a detached daemon nor a game should inherit it.
exec flock -s -o "$root/use.lock" "${command[@]}" "$@"
