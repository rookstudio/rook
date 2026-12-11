# FR-0040: Content declarations outran a second registration list

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Cli.Tests/ContentDeploymentCommandTests.cs
- **Source:** `rook/src/Re.Cli.App/ContentProductPlugin.cs`

## Symptom

`content.show`, `content.enable`, `content.disable`, `content.order` and `content.sort` were
declared with `[Command]`, dispatched by `ContentOperationsAdapter`, documented and typed, but
`ContentProductPlugin.Configure` registered only list, search, plan and install. `rl content show`
answered that the operation was unavailable in the build even though the class existed and its
handler was tested directly. A new deployment slice was about to add five more commands to the
same manual list.

## Cause

The plugin kept a hand-written `AddCommand` list next to the command declarations. `FR-0039`
added a route-set test for the game-update plugin, but the content plugin had no equivalent test,
and its handler tests invoked `ContentOperationsAdapter` directly rather than building the plugin.
An unregistered command therefore has no declaration, route, help line or completion entry, while
every handler test stays green.

## Next

Stop maintaining two lists. Register every attributed command whose constructor takes
`IContentOperations`, and pin the source declarations against the commands the plugin actually
builds.

## Resolution

`ContentProductPlugin.Configure` calls `AddCommandsFromAssembly(assembly, typeof(IContentOperations))`.
The deployment test builds the plugin through a recording `IPluginBuilder` and asserts every
`re.platform/content.*` declaration with an `IContentOperations` constructor is registered,
including the five formerly invisible commands. The deployment commands themselves are covered by
the same guard.

## Prevention

A command is shipped only when its attribute is registered. Any plugin that can grow a command list
now derives the list from the attributes and carries a declaration-to-registration test. Adding a
command class without making it reachable fails before the delivery report can claim it exists.
