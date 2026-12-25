# FR-0225: A single game command replaced the complete module inventory
- **Status:** fixed · **Severity:** p1 · **Area:** module/registry · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook/tests/Re.Modules.Tests/LauncherModuleLoaderTests.cs
- **Source:** `rook/src/Re.Modules/ModuleCatalogProjection.cs`
- **Symptom:** Listing modules after inspecting one game showed only that game's dependency closure.
- **Cause:** A command-scoped composition published its partial catalog as the host inventory.
- **Resolution:** Only full composition publishes the shared inventory, catalog and static help.
- **Prevention:** Exercise the lazy declared command path and assert that it cannot produce a publishable catalog.
