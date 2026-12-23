# FR-0061: An empty deployment journal blocked recovery
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/recovery · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDeploymentJournalSecurityTests.cs
- **Commit:** rook@718e988
- **Source:** `src/Re.GameKit/ContentDeployment/ContentDeploymentJournal.cs`
- **Symptom:** A process killed between creating the journal file and flushing its header left a zero-length journal. No effect had run, yet every later mutation and the launch gate failed with `JournalInvalid` until a person deleted the file.
- **Cause:** The reader treated any missing header as corruption. A torn or absent first line is evidence that the header never completed, not evidence of an effect that needs rollback.
- **Resolution:** An empty journal, or a single torn first line, is read as an interrupted run with zero entries and no close marker. Recovery deletes it and reports `rolled-back`; a complete but malformed header still fails closed.
- **Prevention:** `AnEmptyJournalIsAnInterruptedRunWithNoEffects` and `AnEmptyJournalDoesNotBlockTheNextApply` cover the read and the follow-up apply. The torn-last-line test remains the opposite boundary.
