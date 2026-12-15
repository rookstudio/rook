# FR-0161: Account provider roots loaded unrelated game commands

- **Status:** fixed
- **Severity:** p2
- **Area:** module/accounts
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Accounts.Tests/AccountModuleTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Accounts.ElyBy/module.json`

## Symptom

`contributes.commandRoots` on the Ely.by and Microsoft account provider manifests listed every
account-using game root: `hytale`, `ss14` and `sunrise` were present even though Ely.by only
provides the generic `minecraft:game-session` launch material and Microsoft supplies the official
`minecraft:java-session` capability consumed by Sunrise and by Minecraft's licence gate. Running
`rl hytale`, `rl ss14` or `rl sunrise` therefore loaded and registered unrelated authentication
providers under lazy composition.

## Cause

When lazy composition moved from `command:<root>` capabilities to `contributes.commandRoots`, both
provider manifests received the same blanket list of account-using game roots instead of declaring
only the commands that consume their provider capability. Hytale and SS14 register their own account
providers inside their game modules, so they never needed the Minecraft-only providers.

## Resolution

Ely.by now declares `library`, `minecraft` and `party`; Microsoft declares `library`, `minecraft`,
`party` and `sunrise`. `party` remains because `rl party join --launch` can launch Minecraft with
either provider, and `library` remains the platform aggregator that keeps account-aware game
statuses. Hytale and SS14 rely on their own game-module providers.

## Prevention

`AccountModuleTests.ProviderManifestsDeclareOnlyConsumingRoots` reads both checked-in manifests and
pins their root sets; the modules gate validates both manifests in every run.
