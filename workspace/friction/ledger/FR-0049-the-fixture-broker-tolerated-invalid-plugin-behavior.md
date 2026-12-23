# FR-0049: the fixture broker tolerated invalid plugin behavior
- **Status:** fixed · **Severity:** p1 · **Area:** sdk/conformance · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Host.Tests/TestHostConformanceTests.cs
- **Source:** `rook-core/src/Re.Testing/TestHost.cs`
- **Symptom:** The fixture activated plugins without required imports, ignored dynamic contribution type and trust, used unstable ordering for equal contributions, and could abort teardown on one failure.
- **Cause:** The fixture exposed the same contracts but implemented its own resolution and lifecycle paths without shared behavioral checks.
- **Resolution:** The fixture filters plugins with missing imports before sharing exports, verifies contribution type and trust, preserves declaration order for ties, and cancels plugin lifetime and withdraws contributions even if teardown throws.
- **Prevention:** The same tests exercise these scenarios against the production broker and the fixture host.
