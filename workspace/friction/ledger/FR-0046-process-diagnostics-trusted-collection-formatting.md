# FR-0046: process diagnostics trusted collection formatting
- **Status:** fixed · **Severity:** p1 · **Area:** contracts/process · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook-core/tests/Re.Kernel.Contracts.ApprovalTests/PublicApiTests.cs
- **Source:** `rook-core/src/Re.Kernel.Contracts/Process.cs`
- **Symptom:** Formatting a managed launch request could disclose resolved arguments, environment values, or censor literals when a supplied collection rendered its contents.
- **Cause:** The generated record formatter delegates to the runtime collection's `ToString`. Ordinary lists and dictionaries hide their contents, so examples using only those types missed the risk.
- **Resolution:** `ManagedProcessSpec` supplies its own record formatter that does not render any request values. The change does not alter the request members or their serialization.
- **Prevention:** `ManagedProcessSpecDoesNotFormatSecretBearingCollections` supplies collections whose formatters would otherwise disclose distinct markers and asserts that none appear in the diagnostic string.
