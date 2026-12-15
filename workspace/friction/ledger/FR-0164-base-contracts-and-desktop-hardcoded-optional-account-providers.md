# FR-0164: Base contracts and desktop hardcoded optional account providers

- **Status:** fixed
- **Severity:** p1
- **Area:** module/accounts
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Accounts.Tests/AccountModuleTests.cs
- **Guard:** test: rook/apps/desktop/test/accounts_page_test.dart
- **Guard:** test: rook-games/games/sunrise/tests/Re.Module.Sunrise.Tests/SunriseModuleTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftModuleTests.cs
- **Guard:** gate: rook/gate.sh
- **Guard:** gate: rook-modules/gate.sh
- **Guard:** gate: rook-games/gate.sh
- **Source:** `rook/src/Re.Module.Contracts/Accounts/AccountModels.cs`

## Symptom

The base launcher knew optional account providers by name: `Re.Module.Contracts` exported
`AccountProviders.Microsoft` and `AccountProviders.ElyBy`, the desktop accounts page always showed
Microsoft and Ely.by login buttons, shared account help text named both providers, and desktop
domain/UI code special-cased `eco:minecraft` and `steam:` identities. Game status commands and
refusals in Minecraft and Sunrise also dispatched to `rl account login microsoft`, while Sunrise
hardcoded `user_type = "msa"` instead of reading the provider-supplied session material.

## Cause

Optional provider modules were treated as compile-time parts of the base launcher instead of
installed contributions behind the account broker. Capability checks existed for license/session
ownership, but the CLI and desktop guidance still routed by provider id and game code bypassed the
material contract for Sunrise.

## Resolution

- `AccountProviders` keeps only the built-in `offline` id; provider modules define and own their
  `ProviderId`.
- Added the generic `account login-capability <capability>` command. It resolves the lowest-id
  installed provider advertising the capability and shares the interactive prompt flow with
  `account login`; game status commands and refusal messages use it instead of a provider id.
- `LauncherAccountList` carries the installed online providers (`LauncherAccountProvider`), and the
  desktop accounts page renders provider buttons from that payload; no optional provider brand is
  in the base UI.
- Sunrise consumes `AcquireMaterialAsync` for `minecraft:java-session`, validates the material
  names and writes the provider-supplied `user-type` into its read-once session file. Minecraft
  uses the same provider-neutral capability command for its official ownership gate.
- Base desktop `instanceLoader` and library source/kind inference no longer branch on
  `eco:minecraft` or `steam:`; games publish their own loader facts and status source tokens.
- Base tests use generic provider fixtures instead of provider brands.

## Prevention

Account module tests pin capability login (success, unknown capability, headless refusal) and
provider discovery in the account list payload; the desktop widget test renders daemon-reported
providers and dispatches their ids; Minecraft and Sunrise module tests pin capability commands and
provider-supplied Sunrise session material. The SDK public API baseline no longer exposes optional
provider constants. All three repository gates cover the affected modules.
