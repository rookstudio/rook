# FR-0067: A copy deployment dropped the source file mode
- **Status:** fixed · **Severity:** p2 · **Area:** game/content · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDeploymentEngineTests.cs
- **Commit:** rook@718e988
- **Source:** `src/Re.GameKit/ContentDeployment/ContentDeploymentLinks.cs`
- **Symptom:** Archive extraction preserved an executable bit, but deploying the extracted tree with the copy method recreated every file with the process default. A launcher, loader or script installed through content deployment was not executable.
- **Cause:** The copy path created the destination and copied bytes; it never read or applied the source's Unix mode. The cross-volume move fallback used the same copy.
- **Resolution:** After the write-through flush, the copy applies the source's Unix mode. A filesystem that does not support modes keeps its default rather than failing the deployment. The move fallback inherits the same behaviour.
- **Prevention:** `CopyDeploymentPreservesTheSourceMode` deploys a mode-0755 source with the copy method and asserts the deployed mode.
