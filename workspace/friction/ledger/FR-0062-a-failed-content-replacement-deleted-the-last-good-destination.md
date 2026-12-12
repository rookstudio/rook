# FR-0062: A failed content replacement deleted the last good destination

- **Status:** fixed
- **Severity:** p2
- **Area:** game/content
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentFetcherResumeTests.cs
- **Source:** `src/Re.GameKit/ContentFetcher.cs`

## Symptom

`DownloadToAsync` deleted an existing destination as soon as its digest differed from the
requested one, before the replacement had been downloaded or verified. A server error, timeout or
cancel then left the caller with no file at all.

## Cause

The removal was written as "replace" but implemented as delete-then-fetch. The verified `.part`
already existed as the staging surface; the destination did not need to be removed first.

## Resolution

The old destination stays in place while the verified part is fetched. Only a successful digest
check renames the part over the destination, so a failed transfer changes nothing.

## Prevention

`AUnverifiedReplacementKeepsTheExistingDestination` seeds a last-good file, makes the server
return 404 and requires the original bytes to remain.
