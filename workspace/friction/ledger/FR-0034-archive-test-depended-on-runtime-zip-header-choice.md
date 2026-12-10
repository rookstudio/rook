# FR-0034: An archive test depended on a runtime ZIP header choice

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling/testing
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook/tests/Re.GameKit.Tests/ArchivesTests.cs
- **Source:** `rook/tests/Re.GameKit.Tests/ArchivesTests.cs`

## Symptom

The nightly train failed on
`RejectsEntryThatExpandsPastTotalDespiteLowDeclaredLength` while the same test passed on the
developer runtime. The test expected `ArchiveLimitException`, but `Archives.ReadAll` returned the
declared 16 bytes and no exception. A red train blocks every release.

## Cause

The test patched only the ZIP central-directory uncompressed size to 16 while the local header still
said 4096. .NET 10.0.13 let `ZipArchiveEntry.Open` expose the local-header length, so the bounded
reader saw the extra byte and threw. .NET 10.0.16 honors the central-directory length and ends the
entry stream at 16, so the extra-byte check never ran. The safety invariant was still true; the test
asserted a runtime implementation detail instead of the invariant.

## Next

Test the bounded reader directly with a stream longer than its declared length. Do not make a
security test depend on which ZIP header a runtime patch chooses.

## Resolution

`Archives.BoundedEntryStream` and `ArchiveBudget` are internal so the test project can construct
the real reader. The test now feeds 4096 bytes with a declared length of 16 and asserts
`ArchiveLimitException` with the "expanded beyond its declared length" message. The ZIP fixture and
its central-directory patcher were removed.

## Prevention

The `Re.GameKit.Tests` suite passes under the CI SDK/runtime (10.0.405/10.0.16), not only the
developer runtime. The archive test no longer depends on `ZipArchiveEntry.Open` behavior.
