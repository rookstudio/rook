# FR-0183: A module screen could not review a build without a private shell path
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/tests/Re.Application.Tests/Api/SurfaceInstallApiTests.cs
- **Guard:** test: rook/tests/Re.Daemon.Tests/Protocol/SurfaceProtocolTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Proton.Tests/ProtonModuleTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Sdk/DesktopSurface.cs`; `rook/src/Re.Module.Contracts/Product/SurfaceContracts.cs`
- **Symptom:** Compatibility tools could be listed, but selecting and installing one pinned build needed a launcher-specific screen and an operation outside the surface contract.
- **Cause:** An ordinary surface could express only text and game links. Catalog edits are not installation authority, and a module package is not permission to execute native GUI code.
- **Resolution:** A trusted build binds a companion view to the existing surface id. The provider supplies versioned offers and rechecks the selected revision. The host owns review, operation tracking and the fallback view.
- **Prevention:** SurfaceInstallApiTests checks consent, owner resolution, stale revisions and cancellation. SurfaceProtocolTests checks the typed wire contract. ProtonModuleTests exercises the module's own catalog and installer without relying on a Desktop assembly.
