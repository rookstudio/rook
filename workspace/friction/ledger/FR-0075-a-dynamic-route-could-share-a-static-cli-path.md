# FR-0075: A dynamic route could share a static CLI path

- **Status:** accepted
- **Severity:** p2
- **Area:** module/commands
- **Found:** 2026-12-12
- **Guard:** test: rook/tests/Re.Cli.Tests/DynamicCommandTests.cs
- **Source:** `src/Re.Cli/ReCliApplication.cs`

## Symptom

A dynamic command id in another namespace can compose to the same CLI path as a static command:
`dyn/module.list` and `re.modules/module.list` both mount at `module list`. The id namespace is
unique, the mount is not.

## Cause

The command id namespace (`CommandRoot`) and the CLI mount path are different axes. Respect
resolves a path collision by priority and qualifies the loser, rather than letting the first
registration silently execute both.

## Decision

The loader grant is an id-namespace ownership boundary: a module can only declare commands under a
root it declared in `Groups`, and no second module can own that root. It is not a CLI-path
reservation. Rejecting every cross-namespace path collision would break the supported dynamic
surface (the existing fixture intentionally exposes a dynamic command at the same mount as a static
one) and would duplicate a catalog decision Respect already owns.

The accepted cost is that a help-visible path can be ambiguous between a host command and a module
command, with one reachable qualified by Respect. The guard is the existing dynamic-surface suite;
a future path-reservation design would need a host-owned root list and a catalog-level duplicate
policy, not a per-source check.
