#!/usr/bin/env bash
# Proves the scaffold is usable, not just syntactically generated: create a fresh module through
# the published CLI, run its generated conformance/test-host suite, publish it, install-verify it
# with the same loader startup uses, and check that the declarations it claimed are present.
set -euo pipefail

cd "$(dirname "$0")/.."

rl=${RL_BINARY:-artifacts/rl-publish/rl}
[ -x "$rl" ] || {
    printf 'missing published rl at %s; run the full gate first\n' "$rl" >&2
    exit 1
}

root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
mkdir -p "$root/home" "$root/dotnet" "$root/state" "$root/data" "$root/config" "$root/output"
module=TemplateProbe

env \
    HOME="$root/home" \
    DOTNET_CLI_HOME="$root/dotnet" \
    XDG_STATE_HOME="$root/state" \
    XDG_DATA_HOME="$root/data" \
    XDG_CONFIG_HOME="$root/config" \
    "$rl" --no-color module new "$module" \
        --output "$root/output" \
        --contracts-project "$PWD/src/Re.Module.Contracts" \
        --testing-project "$PWD/src/Re.Module.Testing" >/dev/null

project="$root/output/$module/$module.csproj"
tests="$root/output/$module/tests/$module.Tests/$module.Tests.csproj"
publish="$root/output/$module/publish"
[ -f "$project" ] && [ -f "$tests" ] || {
    printf 'module new did not create the expected project or tests\n' >&2
    exit 1
}

dotnet test "$tests" --configuration Release --nologo -v:minimal \
    >"$root/tests.log" 2>&1 || {
    cat "$root/tests.log" >&2
    exit 1
}
grep -q 'Passed:' "$root/tests.log" || {
    printf 'generated tests produced no pass summary\n' >&2
    exit 1
}

rid=${RID:-linux-x64}
dotnet publish "$project" --configuration Release --runtime "$rid" \
    --self-contained false --output "$publish" --nologo -v:minimal \
    >"$root/publish.log" 2>&1 || {
    cat "$root/publish.log" >&2
    exit 1
}
[ -f "$publish/module.json" ] || {
    printf 'published module is missing module.json\n' >&2
    exit 1
}
[ -f "$publish/$module.dll" ] || {
    printf 'published module is missing its assembly\n' >&2
    exit 1
}

env \
    HOME="$root/home" \
    DOTNET_CLI_HOME="$root/dotnet" \
    XDG_STATE_HOME="$root/state" \
    XDG_DATA_HOME="$root/data" \
    XDG_CONFIG_HOME="$root/config" \
    "$rl" --no-color module verify "$publish" >"$root/verify.log" 2>&1 || {
    cat "$root/verify.log" >&2
    exit 1
}
grep -q 'Validation:' "$root/verify.log" || {
    printf 'module verify did not report validation evidence\n' >&2
    exit 1
}

# Verification is a trust-only check. Install and invoke the generated module so the published
# host must actually provide the shared SDK assembly and load a module built against it.
env \
    HOME="$root/home" \
    DOTNET_CLI_HOME="$root/dotnet" \
    XDG_STATE_HOME="$root/state" \
    XDG_DATA_HOME="$root/data" \
    XDG_CONFIG_HOME="$root/config" \
    "$rl" --no-color module install "$publish" >"$root/install.log" 2>&1 || {
    cat "$root/install.log" >&2
    exit 1
}
env \
    HOME="$root/home" \
    DOTNET_CLI_HOME="$root/dotnet" \
    XDG_STATE_HOME="$root/state" \
    XDG_DATA_HOME="$root/data" \
    XDG_CONFIG_HOME="$root/config" \
    "$rl" --no-color templateprobe hello world >"$root/hello.log" 2>&1 || {
    cat "$root/hello.log" >&2
    exit 1
}
grep -q 'Hello, world' "$root/hello.log" || {
    printf 'installed template module did not execute its command\n' >&2
    exit 1
}

printf 'module template check passed: %s\n' "$root/output/$module"
