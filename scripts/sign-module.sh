#!/usr/bin/env bash
# Sign one module.json with an ECDSA P-256 key. The private key never enters the
# launcher; this script is a publisher-side helper.
#
# Default is signature version 5: the signature covers every file below the
# package directory except module.json, the manifest declarations the loader acts on
# (entry point, kind, distribution, execution, settings, capabilities, games, command
# roots and requires graph), and the declared operating-system platforms. Version 4
# binds the graph and command roots but not platforms; version 3 binds the declarations
# but not the graph; version 2 covers files only; version 1 covers the entry assembly
# digest only. --v6 emits domain-separated canonical JSON over the static descriptor,
# package format 2, declarations, dependency graph and sorted file digests. Pass
# --v4, --v3, --v2 or --v1 to emit an older payload.
set -euo pipefail

usage() {
  printf 'Usage: %s <package-directory> <ec-private-key.pem> [--v1|--v2|--v3|--v4|--v6]\n' "$0" >&2
}

signature_version=5
positional=()
for argument in "$@"; do
  case "$argument" in
    --v1) signature_version=1 ;;
    --v2) signature_version=2 ;;
    --v3) signature_version=3 ;;
    --v4) signature_version=4 ;;
    --v6) signature_version=6 ;;
    --help|-h) usage; exit 0 ;;
    *) positional+=("$argument") ;;
  esac
done
package="${positional[0]:-}"
key="${positional[1]:-}"
[ -d "$package" ] && [ -f "$package/module.json" ] && [ -f "$key" ] || {
  usage
  exit 1
}
# An official module key is release-environment material. Refuse it from a developer shell
# unless the operator explicitly acknowledges a manual release; generated drill keys are allowed.
official_module=4d441e2f5f99e67aac00bc0c2cc6d7c5573899c7ac80a1c6434cac9a93ee5dca
module_sha=$(openssl pkey -in "$key" -pubout 2>/dev/null | sha256sum | awk '{print $1}')
if [ "$module_sha" = "$official_module" ] && [ "${GITHUB_ACTIONS:-}" != true ] \
    && [ "${RL_RELEASE_SIGNING:-}" != 1 ]; then
  printf 'sign-module: refusing the official module key outside CI; set RL_RELEASE_SIGNING=1 for an explicit manual release\n' >&2
  exit 1
fi

id=$(jq -r '.id' "$package/module.json")
version=$(jq -r '.version // "0.0.0"' "$package/module.json")
minimum=$(jq -r '.minHostApi // 1' "$package/module.json")
assembly=$(jq -r '.assembly' "$package/module.json")
[ -f "$package/$assembly" ] || {
  printf 'Assembly %s is missing from %s\n' "$assembly" "$package" >&2
  exit 1
}
sha=$(sha256sum "$package/$assembly" | cut -d' ' -f1)
permissions=$(jq -r '(.permissions // []) | sort | join(",")' "$package/module.json")

payload=$(mktemp)
trap 'rm -f "$payload" "${payload}.sig" "${payload}.files" "${payload}.files.json"' EXIT

if [ "$signature_version" -eq 1 ]; then
  # Version 1 canonical text: identity, entry digest and sorted permissions only.
  printf '%s\n%s\n%s\n%s\n%s\n' "$id" "$version" "$sha" "$minimum" "$permissions" >"$payload"
elif [ "$signature_version" -eq 6 ]; then
  # Version 6 canonical JSON: a UTF-8 domain prefix followed by one deterministic descriptor
  # document binding the declarations, dependency graph, games, command roots, package format
  # and every covered file. Field and array order must match ModuleSignaturePayload.
  files_tsv="${payload}.files"
  : >"$files_tsv"
  (
    cd "$package"
    find . -type f ! -name module.json -printf '%P\n'
  ) | LC_ALL=C sort | while IFS= read -r relative; do
    [ -n "$relative" ] || continue
    digest=$(sha256sum "$package/$relative" | cut -d' ' -f1)
    printf '%s\t%s\n' "$relative" "$digest" >>"$files_tsv"
  done
  [ -s "$files_tsv" ] || {
    printf 'No files to sign in %s\n' "$package" >&2
    exit 1
  }
  grep -qxF "$assembly"$'\t'"$sha" "$files_tsv" || {
    printf 'Entry assembly %s is not in the generated file list\n' "$assembly" >&2
    exit 1
  }
  jq -R -s '
    split("\n")
    | map(select(length > 0) | split("\t") | {path: .[0], sha256: .[1]})
  ' "$files_tsv" >"${payload}.files.json"
  descriptor=$(jq -c -a \
    --arg sha "$sha" \
    --argjson version "$signature_version" \
    --argjson files "$(cat "${payload}.files.json")" \
    '
      def norm: if . == null then ""
        else (tostring | gsub("^\\s+|\\s+$"; "") | ascii_downcase) end;
      . as $m
      | ($m.schemaVersion // 1) as $schema
      | {
          id: $m.id,
          version: ($m.version // "1.0.0"),
          entrySha256: $sha,
          minHostApi: ($m.minHostApi // 1),
          signatureVersion: $version,
          packageFormat: 2,
          permissions: (($m.permissions // []) | sort),
          declarations: {
            schemaVersion: $schema,
            kind: ($m.kind | norm),
            distribution: ($m.distribution | norm),
            assembly: $m.assembly,
            entry: $m.entry,
            execution: (($m.execution // "in-process") | norm),
            contractVersion: (if ($m | has("contractVersion")) and $m.contractVersion != null
              then $m.contractVersion else null end),
            after: (($m.after // []) | sort),
            afterOptional: ((if $schema >= 2 then ($m.afterOptional // []) else [] end) | sort),
            settings: (($m.settings // []) | sort),
            capabilities: (($m.capabilities // []) | sort),
            platforms: (($m.platforms // []) | sort),
            requires: (
              ([($m.requires // [])[]
                | select(. != null)
                | {
                    id: .id,
                    range: ((.range // "*") | tostring
                      | gsub("^\\s+|\\s+$"; "")
                      | if . == "" then "*" else . end),
                    optional: (.optional // false)
                  }]
               + [($m.after // [])[]
                  | select((tostring | gsub("^\\s+|\\s+$"; "")) != "")
                  | {id: ., range: "*", optional: false}]
               + (if $schema >= 2 then
                    [($m.afterOptional // [])[]
                     | select((tostring | gsub("^\\s+|\\s+$"; "")) != "")
                     | {id: ., range: "*", optional: true}]
                  else [] end))
              | sort_by(.id, .range, .optional)
            ),
            games: (
              (($m.contributes.games // [])
               | map(
                   . as $g
                   | {
                       id: $g.id,
                       name: $g.name,
                       storeIds: (if ($g | has("storeIds")) and $g.storeIds != null
                         then ($g.storeIds | to_entries | sort_by(.key) | from_entries)
                         else null end),
                       executable: (if ($g | has("executable")) and $g.executable != null
                         then $g.executable else null end),
                       roots: (if ($g | has("roots")) and $g.roots != null
                         then ($g.roots | sort) else null end),
                       tools: (if ($g | has("tools")) and $g.tools != null
                         then ($g.tools | sort) else null end)
                     }))
               | sort_by(.id, .name)
            ),
            commandRoots: (($m.contributes.commandRoots // []) | unique)
          },
          files: $files
        }
    ' "$package/module.json")
  { printf 'rook.module.descriptor.v6\n'; printf '%s' "$descriptor"; } >"$payload"
else
  # Version 2, 3 and 4 cover every file except module.json itself. Paths are relative
  # to the package directory, use forward slashes and are sorted by ordinal path.
  files_tsv="${payload}.files"
  : >"$files_tsv"
  (
    cd "$package"
    find . -type f ! -name module.json -printf '%P\n'
  ) | LC_ALL=C sort | while IFS= read -r relative; do
    [ -n "$relative" ] || continue
    digest=$(sha256sum "$package/$relative" | cut -d' ' -f1)
    printf '%s\t%s\n' "$relative" "$digest" >>"$files_tsv"
  done
  [ -s "$files_tsv" ] || {
    printf 'No files to sign in %s\n' "$package" >&2
    exit 1
  }
  grep -qxF "$assembly"$'\t'"$sha" "$files_tsv" || {
    printf 'Entry assembly %s is not in the generated file list\n' "$assembly" >&2
    exit 1
  }

  # id, version, entry sha256, minHostApi, sorted permissions, signatureVersion,
  # then for version 3 the declaration lines, then one `path<TAB>sha256` line per
  # file in ordinal path order.
  printf '%s\n%s\n%s\n%s\n%s\n%s\n' \
    "$id" "$version" "$sha" "$minimum" "$permissions" "$signature_version" >"$payload"
  if [ "$signature_version" -ge 3 ]; then
    schema=$(jq -r '.schemaVersion // 1' "$package/module.json")
    # Match ModuleTrust.Normalize: surrounding whitespace is not part of the signed value,
    # and the module reader treats a whitespace-only kind/distribution as absent.
    kind=$(jq -r '(.kind // "") | gsub("^\\s+|\\s+$"; "") | ascii_downcase' "$package/module.json")
    distribution=$(jq -r '(.distribution // "") | gsub("^\\s+|\\s+$"; "") | ascii_downcase' "$package/module.json")
    entry=$(jq -r '.entry' "$package/module.json")
    execution=$(jq -r '(.execution // "in-process") | gsub("^\\s+|\\s+$"; "") | ascii_downcase' "$package/module.json")
    contract=$(jq -r '.contractVersion // ""' "$package/module.json")
    after=$(jq -r '(.after // []) | join(",")' "$package/module.json")
    after_optional=$(jq -r '(.afterOptional // []) | join(",")' "$package/module.json")
    settings=$(jq -r '(.settings // []) | sort | join(",")' "$package/module.json")
    capabilities=$(jq -r '(.capabilities // []) | sort | join(",")' "$package/module.json")
    printf '%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s\n' \
      "$schema" "$kind" "$distribution" "$assembly" "$entry" "$execution" \
      "$contract" "$after" "$after_optional" "$settings" "$capabilities" >>"$payload"
    # One `game<TAB>id<TAB>name<TAB>store=id,...<TAB>executable<TAB>roots<TAB>tools` line per
    # contributed game, sorted by id. This matches ModuleSignaturePayload.Canonical exactly.
    jq -r '
      (.contributes.games // [])
      | sort_by(.id)[]
      | [
          "game",
          .id,
          .name,
          ((.storeIds // {}) | to_entries | sort_by(.key)
            | map("\(.key)=\(.value)") | join(",")),
          (.executable // ""),
          ((.roots // []) | join(",")),
          ((.tools // []) | join(","))
        ]
      | join("\t")
    ' "$package/module.json" >>"$payload"
    # One `commandRoot<TAB>root` line per contributed CLI root, distinct and sorted ordinal.
    command_roots=$(jq -r '
      (.contributes.commandRoots // [])
      | unique
      | .[]
      | "commandRoot\t" + .
    ' "$package/module.json")
    if [ -n "$command_roots" ]; then
      printf '%s\n' "$command_roots" >>"$payload"
    fi
    if [ "$signature_version" -ge 4 ]; then
      requires=$(jq -r '
        (
          [(.requires // [])[]
            | {
                id: .id,
                range: ((.range // "*") | gsub("^\\s+|\\s+$"; "")
                  | if . == "" then "*" else . end),
                optional: (.optional // false)
              }]
          + [(.after // [])[] | {id: ., range: "*", optional: false}]
          + (if (.schemaVersion // 1) >= 2
             then [(.afterOptional // [])[] | {id: ., range: "*", optional: true}]
             else [] end)
        )
        | sort_by(.id)[]
        | ["requires", .id, .range, (if .optional then "1" else "0" end)]
        | join("\t")
      ' "$package/module.json")
      if [ -n "$requires" ]; then
        printf '%s\n' "$requires" >>"$payload"
      fi
    fi
    if [ "$signature_version" -ge 5 ]; then
      platforms=$(jq -r '(.platforms // []) | sort | join(",")' "$package/module.json")
      printf 'platforms\t%s\n' "$platforms" >>"$payload"
    fi
  fi
  while IFS=$'\t' read -r relative digest; do
    printf '%s\t%s\n' "$relative" "$digest" >>"$payload"
  done <"$files_tsv"
fi

openssl dgst -sha256 -sign "$key" -out "${payload}.sig" "$payload"
signature=$(base64 -w0 "${payload}.sig")

if [ "$signature_version" -eq 1 ]; then
  jq --arg sha "$sha" --arg signature "$signature" \
    'del(.files, .signatureVersion)
     | .sha256 = $sha
     | .signature = $signature
     | .signatureAlgorithm = "ecdsa-p256-sha256"' \
    "$package/module.json" >"$package/module.json.new"
else
  files_json="${payload}.files.json"
  jq -R -s '
    split("\n")
    | map(select(length > 0) | split("\t") | {path: .[0], sha256: .[1]})
  ' "${payload}.files" >"$files_json"
  jq --arg sha "$sha" --arg signature "$signature" \
    --argjson files "$(cat "$files_json")" --argjson version "$signature_version" \
    '.sha256 = $sha
     | .signature = $signature
     | .signatureAlgorithm = "ecdsa-p256-sha256"
     | .signatureVersion = $version
     | if $version == 6 then .packageFormat = 2 else . end
     | .files = $files' \
    "$package/module.json" >"$package/module.json.new"
fi
mv "$package/module.json.new" "$package/module.json"
printf 'Signed %s %s (%s, signature version %s)\n' \
  "$id" "$version" "$sha" "$signature_version"
