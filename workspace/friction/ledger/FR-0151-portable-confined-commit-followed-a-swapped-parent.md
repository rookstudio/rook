# FR-0151: Portable confined commit followed a swapped parent

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/content
- **Found:** 2026-12-14
- **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.GameKit.Tests/ConfinedFileSetTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/ConfinedFileSetHardwareTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/AtomicFileTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.GameKit/ConfinedFileSet.cs`, `rook/src/Re.GameKit/WindowsConfinedFile.cs`, `rook/src/Re.GameKit/AtomicFile.cs`

## Symptom

On Windows and macOS, `ConfinedFileSet` published a staged temporary file with a path-based
reparse-point check followed by `File.Move`, and deletions and staged-temp cleanup used the same
check-then-act path. A parent swapped for a symbolic link or junction between the check and the
move could redirect a recipe/profile/share write outside the configured root.

## Cause

The anchored descriptor implementation existed only for Linux and was selected with
`OperatingSystem.IsLinux()`. The portable fallback was documented as acceptable on Windows/macOS,
so the race remained on those platforms and the adversarial tests were gated to Linux.

## Resolution

Linux and macOS use the same no-follow parent descriptor walk with platform-specific open flags.
Windows opens the root once and walks every parent segment with `NtCreateFile` plus
`FILE_OPEN_REPARSE_POINT`, rejecting reparse attributes, then creates, renames, links and deletes
relative to that parent handle through `SetFileInformationByHandle` and `NtCreateFile`. The
temporary file, publication, deletion and cleanup never address the parent by path after it is
opened.

## Prevention

`ConfinedFileSetTests` and `ConfinedFileSetHardwareTests` cover a configured root behind a link,
a dangling parent link, a parent swapped before commit and after stream staging, deletion through
a swapped parent, staged-temp cleanup through a swapped parent, and a concurrent parent swap on
Linux, macOS and Windows (junction fallback when symlink creation is unavailable). `rook/gate.sh`
runs the suite, including the Windows suite.
