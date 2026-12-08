# Re.Sample.Game

The complete, in-tree example of a Rook game module. It uses project references into this
checkout (`../../src/Re.Module.Sdk`, `../../src/Re.Product` and the sibling `rook-core` projects),
so it is not a standalone copy target: a copy outside this workspace will not resolve those
references. External authors should start from `rl module new` and add package references; this
sample is the game-shaped reference for building inside the Rook tree.

A game module owns exactly three things:

1. **Manifest kind** — `module.json` declares `"kind": "game"`, so the launcher lists it as a game
   ecosystem rather than an app plugin.
2. **Game status** — an `IGameStatus` with a stable `eco:<game>` id tells the overview whether
   the game is installed, which instances it owns, how it is managed and what to do next.
3. **A payload-declaring command plus art** — every product command carries its typed payload name
   (here `SampleStatus`) and its own ASCII art, so a surface renders the game without a central
   game list.

The example is self-contained: the game status reports a local install and one neutral instance,
and `sample status` prints a compact fetch page with flat fields, a typed `SampleStatus`, an emblem
and logo art.

## Build and test

From this directory:

```bash
dotnet build Re.Sample.Game.csproj
dotnet test ../../tests/Re.Sample.Game.Tests/Re.Sample.Game.Tests.csproj
```

The test project runs `ModuleConformance.Inspect` with `ModuleKind.Game` and the real
`ModuleTestHost`, covering load, command listing, game status and an end-to-end `sample status`
run.

## Publish and install

```bash
dotnet publish Re.Sample.Game.csproj -c Release -r linux-x64 --self-contained false -o publish
rl module verify ./publish
rl module install ./publish
```

Restart `rl` (and the GUI) after installing; modules are never hot-loaded. The manifest is
unsigned by default. To distribute it under pinned trust, add a digest and ECDSA signature as
described in `docs/module-sdk.md`.

## Next steps

- Replace `SampleGameStatus` and `GameOperations` with the game's real install detection and
  operations; keep the module id, the command route and the payload type stable.
- Keep `[assembly: LauncherModuleContract(ModuleContract.Version)]` so the host can verify the
  ABI the module was built against.
- Add acceptance tests for install, launch and failure paths; conformance proves shape, not
  behavior.
