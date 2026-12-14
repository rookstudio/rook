# FR-0147: Artwork download had no size or media bound

- **Status:** fixed
- **Severity:** p2
- **Area:** module/library
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibraryArtworkCacheTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Library.Metadata/LibraryArtworkCache.cs`

## Symptom

An explicit metadata artwork download streamed an arbitrarily large response and accepted any
content type or bytes, deriving the file extension from the URL path.

## Cause

`LibraryArtworkCache.DownloadAsync` checked only HTTP status and streamed the body directly into
the confined cache; it had no response-byte cap, media-type check or format sniffing.

## Resolution

Downloads declare a maximum of 8 MiB, refuse an oversized declared or streamed body, require an
image media type (or octet-stream), sniff the supported raster/SVG signature and use the validated
extension. The bounded stream stops before commit and removes staged temporary files on failure.

## Prevention

`LibraryArtworkCacheTests` covers sniffed PNG extension, non-image rejection, declared and
streamed oversize refusal, SVG validation and temporary cleanup; `rook-modules/gate.sh` runs it.
