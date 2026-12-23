#!/usr/bin/env bash
# Only the live host can establish whether every staged package was admitted.
set -euo pipefail
catalog="${1:?expected a profile}/data/rook/catalog/v1"
jq -er --arg root "${RL_MODULES:?expected the dev module root}" \
    --slurpfile expected "$RL_MODULES/../packages.json" --slurpfile pointer "$catalog/current.json" '
    if .origin != "active-module-inventory" or .root != $root or
       .validationContext.catalogGeneration != $pointer[0].generation then
        error("dev: module inventory does not match the active catalog and dev root")
    else . end |
    (.modules | map({id,version}) | sort_by(.id)) as $loaded |
    if .audit.healthy != true or $loaded != $expected[0] then
        error("dev: module admission failed. Missing: \($expected[0] - $loaded); unexpected: \($loaded - $expected[0]); errors: \(.audit.errors | join("; "))")
    else "dev: \($loaded | length) modules loaded: \($loaded | map(.id) | join(", "))" end
' "$catalog/read-models/module-inventory.json"
