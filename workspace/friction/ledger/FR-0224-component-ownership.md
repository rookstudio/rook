# FR-0224: Account queries lost the owner of a component provider
- **Status:** fixed · **Severity:** p1 · **Area:** module/registry · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook/tests/Re.Cli.Tests/ModulePlacementHostTests.cs
- **Source:** `rook/src/Re.LauncherHost/OperationPlacement.cs`
- **Symptom:** A provider contributed by a guest package's host component could block the account list for every game.
- **Cause:** Placement tracked entry assemblies and plugins, but an admitted component need not contribute a plugin.
- **Resolution:** Bind admitted host component assemblies and their private load contexts to the owning package.
- **Prevention:** Exercise provider placement with a component outside the entry assembly and without a plugin.
