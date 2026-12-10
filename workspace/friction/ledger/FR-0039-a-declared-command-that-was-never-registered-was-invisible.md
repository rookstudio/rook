# FR-0039: A declared command that was never registered was invisible to every check

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Cli.Tests/GameUpdateRoutesTests.cs
- **Source:** `rook/src/Re.Cli.App/GameUpdateProductPlugin.cs`

## Symptom

The wave-5 surface promised `rl game versions list` and `rl game update policy --strict on|off`.
Both command classes existed, both were handled by `GameUpdateOperations`, the payload types were
projected and documented, and the delivery report listed them as shipped. The built CLI disagreed:
`rl game --help` showed only `verify` and `repair`, and `rl game versions list --game eco:hytale`
answered `'versions' is not a game command`. A game-side agent found it only because it tried the
documented acceptance line against the published binary.

## Cause

`GameUpdateProductPlugin.Configure` registered `list`, `check`, `apply`, `verify` and `repair`. The
two commands added in the same edit were never passed to `AddCommand`, so no declaration, no route,
no help line, no completion entry and no example check existed for them. Nothing failed:

- handler tests exercised the command classes directly, not through a host;
- the example test walks **declarations**, and an unregistered class never becomes one;
- conformance inspects a module's commands, and this plugin lives in the CLI host;
- the gate ran the pipeline, but no test asserted the install-update route set.

The failure mode is "declared in source, absent from the surface": the compiler is satisfied by an
unused class, and every test walks the registry rather than the source.

## Next

Register both commands and pin the plugin's route set. The guard must fail when a command class is
added to that file without an `AddCommand` line, so the check compares the declarations the host
actually built against the seven ids the surface promises.

## Resolution

`GameUpdateProductPlugin.Configure` now registers `GameVersionsListCommand` and
`GameUpdatePolicyCommand`. `GameUpdateRoutesTests` builds the plugin through a real `PluginHost` and
asserts its declarations are exactly `game.update.list`, `game.update.check`, `game.versions.list`,
`game.update.policy`, `game.update.apply`, `game.verify` and `game.repair`. The example harness now
loads the plugin too, so the examples those two commands print are parsed by the same check as
every other route.

## Prevention

A CLI surface is the registered declarations, never the source file. Any plugin whose command list
can grow now carries a route-set test that fails on an unregistered command, and the example check
covers the new commands' own examples. The next agent that adds a command to this plugin sees the
route test fail before the delivery report claims the command exists.
