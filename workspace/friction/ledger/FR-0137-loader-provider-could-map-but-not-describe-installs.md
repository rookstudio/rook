# FR-0137: A loader provider could map bytes but not describe an install
- **Status:** fixed · **Severity:** p1 · **Area:** module/recipes · **Found:** 2026-12-14 · **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/LoaderInstallPlanTests.cs
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/ProfileOrderTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/CustomLoaderProviderTests.cs
- **Source:** `rook-modules/libs/Re.GameFamilies.Loaders/LoaderFamilies.cs`; `rook-modules/modules/Re.Module.Recipes/RecipePackageService.cs`; `rook-modules/libs/Re.GameFamilies.Loaders/ProfileModels.cs`
- **Symptom:** A provider could register a loader family and a `Map` delegate, but it could not say which archive dialect won, offer a headless choice, record a mod type, or render a load-order file.
- **Cause:** The first provider slice modeled a family as one mapper plus profile roots. Install plans were implicit in the mapper return value, and the profile document was designed before install rules and load order had consumers.
- **Resolution:** `LoaderFamily` now carries an ordered `InstallRules` chain, with the legacy `Map` kept as a fallback. `LoaderInstallPlan` names a rule and mod type, returns exact files or explicit choice groups, and is path-checked before any write.
- **Prevention:** `LoaderInstallPlanTests` pins priority selection, choice-required proposals, fallback mapping and unsafe/duplicate plan refusal. `ProfileOrderTests` pins schema-1 normalization, complete-order validation, reconciliation after disable and activation-file rewriting.
