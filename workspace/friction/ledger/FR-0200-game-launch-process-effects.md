# FR-0200: A launch hook could disappear from the process list
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-23 · **Fixed:** 2026-12-23
- **Guard:** test: rook/tests/Re.Application.Tests/Api/OverviewAndGamesApiTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceConsentHeadlessTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/src/Re.Application/Api/GamesApi.cs`; `rook/apps/desktop/Rook.Desktop.App/ViewModels/ShellWindowViewModel.QuickPlay.cs`
- **Symptom:** A launch and a hook using the same executable appeared as a single process in the review.
- **Cause:** The launch projection deduplicated effects as if they were grant kinds. Process count matters when deciding whether Play can start the selected game directly.
- **Resolution:** Preserve each effect, deduplicate only grant kinds and apply the exact reviewed plan for ordinary single-process launches. Route additional effects to manual review.
- **Prevention:** Exercise repeated executable scopes in the API, exact one-click grants and repeated presses during planning in the workspace, and a controller launch with two identical process effects.
