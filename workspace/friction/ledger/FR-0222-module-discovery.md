# FR-0222: First registry row won over the newest usable module
- **Status:** fixed · **Severity:** p1 · **Area:** module/registry · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleRegistryCheckerTests.cs
- **Source:** `rook/src/Re.LauncherHost/ModuleCatalogSource.cs`
- **Symptom:** A catalog with multiple releases of one module could offer an old or incompatible version to the desktop and hide updates.
- **Cause:** Both paged desktop readers kept the first row per id after sorting by display name, independent of the resolver's version ordering.
- **Resolution:** Select the latest platform and host-compatible release per id before sorting and paging. Preserve all candidates for dependency resolution.
- **Prevention:** Exercise numeric version ordering, prereleases, renamed offers, newer host requirements and incompatible platforms in one catalog.
