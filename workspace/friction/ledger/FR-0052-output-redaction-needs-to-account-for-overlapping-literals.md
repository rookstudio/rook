# FR-0052: output redaction needs to account for overlapping literals
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/process · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Kernel.Tests/OutputRedactorTests.cs
- **Guard:** test: rook/tests/Re.Kernel.Tests/ProcessSupervisorTests.cs
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/ProcessSessionsTests.cs
- **Source:** `src/Re.Kernel/ProcessSupervisor.cs`, `src/Re.Platform.Local/ProcessSessions.cs`
- **Symptom:** Captured output is censored on both process paths, but equivalent text can be handled differently when censor literals overlap or a captured stream splits a literal across reads.
- **Cause:** The supervised path trims its tail before redacting it. The managed path retains a candidate suffix across reads and censors the rest separately. Both paths replace literals sequentially, which changes the input seen by later matches.
- **Resolution:** Both capture paths use the same streaming redactor. It keeps bounded lookahead, masks the union of overlapping matches against original characters, and never scans replacement text. Output retention limits apply after masking.
- **Prevention:** The redactor tests check every split of representative inputs, single-character feeds, and a long overlap chain. The process tests cover supervised output limits and the managed log on disk.
