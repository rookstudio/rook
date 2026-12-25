# FR-0223: Inactive packages disappeared from module management
- **Status:** fixed · **Severity:** p1 · **Area:** module/registry · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook/tests/Re.Cli.Tests/TypedModuleInstallHostTests.cs
- **Source:** `rook/src/Re.Modules/ModulePackageState.cs`
- **Symptom:** A package could remain on disk without a place to enable or remove it. A newer catalog release could describe different dependencies than the installed one.
- **Cause:** Runtime activation stood in for installation and the registry was the only dependency view in the desktop.
- **Resolution:** Join audited local packages with their receipts and active generation. Check reverse dependencies at planning and commit, including disabled dependents on removal.
- **Prevention:** Exercise signed updates, rollback, explicit downgrades and disable/enable/remove across a third-party package and an official dependency.
