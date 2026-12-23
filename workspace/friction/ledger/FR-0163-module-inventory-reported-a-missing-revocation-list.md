# FR-0163: Module inventory reported a missing revocation list
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/trust · **Found:** 2026-12-15 · **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.Cli.Tests/ModuleManagementTests.cs
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleRevocationDualAnchorTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Modules/Management/ModuleManagementOperations.cs`, `rook/src/Re.Cli.App/Program.cs`, `rook/src/Re.Modules/ModuleTrustAudit.cs`
- **Symptom:** `rl module list` printed two `Module revocation is required but no verified revocation list is available` warnings even though startup had loaded a fresh revocation cache and `rl module audit` reported `Revocation: fresh`.
- **Cause:** Startup composed `ModuleManagementPlugin` without passing the verified `startupRevocations` snapshot. `module list` and `module show` inspected the roots with a null revocation list…
- **Resolution:** `ModuleManagementPlugin` and `ModuleManagementOperations` accept the startup revocation snapshot; `Program` passes it into composition, and `module list`/`module show` reuse it for read-only inventory without fetching the feed.
- **Prevention:** `ModuleManagementTests` covers list with a startup snapshot, list with a configured local path, and show refusing a module revoked by the snapshot. `ModuleRevocationDualAnchorTests` covers `RequireRevocation` with a configured local list for both audit and package verification.
