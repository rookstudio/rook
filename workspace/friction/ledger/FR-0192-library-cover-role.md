# FR-0192: Wide cards cropped posters or lost available art
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Sdk/GameArtwork.cs`
- **Symptom:** Wide Library cards cut off poster titles. A missing poster showed a generic landscape even if the game provided a scene.
- **Cause:** Both layouts used one cover template that always requested the same image, independent of the actual card proportions.
- **Resolution:** Choose scene or poster at arrange time, try the other asset on failure and use a stable monogram when neither decodes.
- **Prevention:** Exercise both aspect ratios with a valid poster and broken scene, then a valid scene and unavailable poster. Require both cards to display decoded images in each layout.
