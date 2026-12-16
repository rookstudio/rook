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
