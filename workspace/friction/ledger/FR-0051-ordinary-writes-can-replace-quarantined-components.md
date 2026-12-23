# FR-0051: ordinary writes can replace quarantined components
- **Status:** fixed · **Severity:** p1 · **Area:** contracts/store · **Found:** 2026-12-11 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Host.Tests/ComponentStoreTests.cs
- **Commit:** rook@cdd4f6f
- **Source:** `src/Re.Host/ComponentStore.cs`
- **Symptom:** Reads distinguish quarantined component rows from absent rows. Ordinary writes can still replace an unreadable row and clear its quarantine, including when the reader never saw the old revision.
- **Cause:** The same unconditional write operation acts as both a routine update and explicit recovery. The current tests require unconditional replacement after quarantine.
- **Resolution:** Ordinary `SetAsync` and `DeleteAsync` now refuse a row carrying a durable quarantine record. `ComponentStore.RecoverAsync` verifies the exact quarantine record the caller saw, copies the original `StoredComponent` into a `re.host.component-recovery` row…
- **Prevention:** `ComponentStoreTests` covers ordinary write/delete refusal after quarantine, explicit recovery with the preserved original, wrong-type read/write refusal without quarantine, downgrade refusal, stale quarantine clearance, duplicate registration, and failed-commit rollback.
