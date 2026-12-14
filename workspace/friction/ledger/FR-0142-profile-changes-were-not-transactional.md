# FR-0142: Profile changes were not transactional

- **Status:** fixed
- **Severity:** p1
- **Area:** module/content
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/ProfileTests.cs
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/ProfileMergeTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeShareTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/libs/Re.GameFamilies.Loaders/DirectProfileWriter.cs`, `rook-modules/modules/Re.Module.Recipes/RecipeShareGame.cs`

## Symptom

A profile apply could leave earlier files or the active-profile marker changed when a later write
failed. Share import validated attachments after mutating the profile, and replacing or importing a
profile deleted the old profile before the new tree was ready.

## Cause

Profile mutations were sequences of independent filesystem calls with no rollback snapshot.
Archive and share inputs were partly validated after side effects, and the active marker was
written before the profile copy was reconciled.

## Resolution

`DirectProfileWriter` snapshots every target before commit and restores earlier targets when a
commit fails. Share attachments and archive budgets are validated before mutation, profile
import/replace stages and swaps while preserving the old tree, and activation reconciles links
before writing the active marker with rollback on failure. Link checks now treat a missing target
as not-a-link instead of throwing during merge planning.

## Prevention

`ProfileTests`, `ProfileMergeTests`, `RecipeShareTests`, `RecipeProfileArchiveTests` and
`RecipePackageServiceTests` cover rollback of earlier files, blocked directories, malformed shares,
archive replacement and activation failure; `rook-modules/gate.sh` runs them.
