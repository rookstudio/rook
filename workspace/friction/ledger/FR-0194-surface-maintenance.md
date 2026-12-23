# FR-0194: Installation consent cannot authorize package removal
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/modules · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/tests/Re.Application.Tests/Api/SurfaceInstallApiTests.cs
- **Source:** `rook-modules/tests/Re.Module.Proton.Tests/ProtonModuleTests.cs`
- **Symptom:** The package surface could install a pinned release but could not distinguish removing it from installing another release, or tell users which games depended on it.
- **Cause:** A download offer describes neither ownership of an installed directory nor the identity of its consumers. Reusing an install approval would obscure a destructive operation.
- **Resolution:** Keep updates side by side. Link consumers to installed items and review removal as a separate delete operation. The owning module rechecks the installation and its users before deleting anything.
- **Prevention:** Exercise separate maintenance plans and reject removal of unowned, stale or referenced installations.
