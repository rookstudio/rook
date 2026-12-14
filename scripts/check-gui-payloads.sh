#!/usr/bin/env bash
# Holds the typed payload contract the desktop decodes: every command declaration that names a
# PayloadType must resolve to a real record, and the generated Dart model and schema must match
# that reflection. The union covers the launcher assemblies and every official module discovered
# from the sibling rook-modules and rook-games checkouts, so a module's typed payloads cannot stay
# outside the desktop contract. --write regenerates both files; the gate uses --check.
set -euo pipefail

cd "$(dirname "$0")/.."
root=$(pwd)

write=false
case "${1:-}" in
    --write) write=true ;;
    --check|'') ;;
    *)
        echo "usage: $0 [--write|--check]" >&2
        exit 2
        ;;
esac

dart=apps/desktop/lib/src/domain/payloads.g.dart
schema=protocol/payload-schemas.json
workspace_root=$(cd .. && pwd)
modules_root="$workspace_root/rook-modules"
games_root="$workspace_root/rook-games"
[ -d "$modules_root/modules" ] || {
    echo "check-gui-payloads: missing sibling checkout $modules_root" >&2
    exit 1
}
[ -d "$games_root/games" ] || {
    echo "check-gui-payloads: missing sibling checkout $games_root" >&2
    exit 1
}

mkdir -p "$root/artifacts"
work=$(mktemp -d "$root/artifacts/payload-modules.XXXXXX")
cleanup() { rm -rf "$work"; }
trap cleanup EXIT

projects=()
outputs=()
add_module() {
    local manifest=$1
    local directory
    directory=$(dirname "$manifest")
    local project
    project=$(find "$directory" -maxdepth 1 -name '*.csproj' -print -quit)
    [ -n "$project" ] || {
        echo "check-gui-payloads: no project beside $manifest" >&2
        exit 1
    }
    local assembly
    assembly=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["assembly"])' "$manifest")
    local output="$directory/bin/Debug/net10.0"
    [ -n "$assembly" ] || {
        echo "check-gui-payloads: $manifest has no assembly" >&2
        exit 1
    }
    projects+=("$project")
    outputs+=("$output")
}

while IFS= read -r manifest; do
    add_module "$manifest"
done < <(find "$modules_root/modules" -mindepth 2 -maxdepth 2 -name module.json | LC_ALL=C sort)
while IFS= read -r manifest; do
    add_module "$manifest"
done < <(find "$games_root/games" -mindepth 4 -maxdepth 4 -path '*/modules/*/module.json' | LC_ALL=C sort)

[ ${#projects[@]} -gt 0 ] || {
    echo "check-gui-payloads: no official module manifests found" >&2
    exit 1
}

{
    echo '<Project Sdk="Microsoft.NET.Sdk">'
    echo '  <PropertyGroup>'
    echo '    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>'
    echo '  </PropertyGroup>'
    echo '  <ItemGroup>'
    for project in "${projects[@]}"; do
        escaped=${project//&/&amp;}
        escaped=${escaped//</&lt;}
        escaped=${escaped//>/&gt;}
        printf '    <ProjectReference Include="%s" ReferenceOutputAssembly="false" />\n' "$escaped"
    done
    echo '  </ItemGroup>'
    echo '</Project>'
} > "$work/PayloadModules.csproj"

dotnet build "$work/PayloadModules.csproj" --nologo -v:minimal

args=(--dart "$dart" --schema "$schema")
for output in "${outputs[@]}"; do
    [ -f "$output/module.json" ] || {
        echo "check-gui-payloads: module output is missing $output/module.json" >&2
        exit 1
    }
    args+=(--module-dir "$output")
done
if [ "$write" = true ]; then
    dotnet run --project tools/Re.PayloadGen -- "${args[@]}"
else
    dotnet run --project tools/Re.PayloadGen -- "${args[@]}" --check
fi
