# FR-0132: Capture list hid identifiers and scan warnings
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/cli · **Found:** 2026-12-13 · **Fixed:** 2026-12-13
- **Guard:** test: rook/tests/Re.Cli.Tests/CaptureCommandTests.cs
- **Source:** `rook/src/Re.Cli.App/CaptureProductPlugin.cs`
- **Symptom:** A partial scan looked complete when it returned a file. The user could see its name but had no identifier to pass to the open command.
- **Cause:** The table omitted the capture identifier and replaced the result fields containing warnings. Tests inspected the payload without exercising the human-readable list for a partial scan.
- **Resolution:** Render the identifier alongside each file and keep scan notices below the table. Include a command that prints the first result's path.
- **Prevention:** `LimitedListingShowsTheUsableIdAndThePartialScanNotice` checks the displayed identifier, command and notice together for a listing limited to one file.
