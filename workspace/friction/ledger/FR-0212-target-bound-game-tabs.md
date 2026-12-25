# FR-0212: A game editor needs the inspected instance, not the launch default
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/NativeGameTabHeadlessTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftEditorExchangeTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/Composition/SurfaceModule.cs`; `rook/apps/desktop/Rook.Desktop.App/ViewModels/ShellWindowViewModel.cs`
- **Symptom:** A native companion could render a whole route but a game tab could only show a data form. Opening the route lost the inspected instance.
- **Cause:** A surface snapshot may describe many instances, while an editor must scope every private read and mutation to one.
- **Resolution:** Mount an optional native game tab for the selected target. Reject stale or foreign exchanges, bind saves to the instance revision and keep the data form as fallback.
- **Prevention:** Switch targets with a retained editor callback, try a cross-target edit and a stale save, and verify detailed review still intercepts a write.
