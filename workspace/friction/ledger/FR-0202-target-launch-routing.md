# FR-0202: One-click play lost the build’s launch provider in a multi-module host
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-23 · **Fixed:** 2026-12-23
- **Guard:** test: rook/tests/Re.Application.Tests/Api/OverviewAndGamesApiTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibraryModuleTests.cs
- **Source:** `rook/src/Re.Application/Api/GamesApi.cs`; `rook-modules/modules/Re.Module.Library.Local/LibraryGameStatus.cs`
- **Symptom:** Play on a named build reported an ambiguous launch kind with several game modules installed. A local profile id alone did not identify its owning game.
- **Cause:** Desktop sent only the selected target id and the API treated it as a globally routable subject. A single-provider fixture masked the ambiguity.
- **Resolution:** Use the selected target’s launch.kind and optional launch.subject facts for default play and retain the reviewed subject through apply. Refuse an unbound target rather than guessing a runner.
- **Prevention:** Exercise preview and start with competing providers and different display and runtime ids. Resolve each local profile back to its own game and profile pair.
