# FR-0118: Recipe content exposes only the active profile
- **Status:** fixed · **Severity:** p2 · **Area:** module/content · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeContentTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeCapabilitiesTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/ContentCommandTests.cs
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipeContent.cs`; `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`
- **Symptom:** The platform content surface sees one `install` profile per recipe card. `IContentGame.ListProfilesAsync` always reports the active profile, and `IContentApply`/`IContentEdit` act on that same active profile.
- **Cause:** A card contributed exactly one platform instance (`install`) before the content adapter existed, and 316 cards already share that id. Exposing each named profile would require a profile-scoped instance id…
- **Resolution:** Recipe content now exposes every named profile as its own `ContentProfile` with the stable canonical instance id `<pack>/<profile>`, and `ContentProfile.IsActive` marks the active profile.
- **Prevention:** `RecipeContentTests` covers listing every profile with canonical ids and `IsActive`, unreadable profile handling, no-profile fallback, requested-profile resolution, inactive-profile apply/enable/reorder/sort/update isolation…
