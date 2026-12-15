# FR-0165: Generic modules duplicated game-id and provider-specific branches

- **Status:** fixed
- **Severity:** p2
- **Area:** module/neutrality
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Discord.Tests/DiscordTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibraryModuleTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Discord/DiscordActivity.cs`

## Symptom

Generic modules carried their own game/provider hooks: Discord duplicated the `eco:` short-id
alias rule and help examples; Library inferred `store` from a `steam:` id prefix and mapped a
literal `"steam"` source; the local Windows shortcut scanner listed `/minecraft` and `/roblox`
among its game-path markers. Account provider tests also referenced another provider's capability
constant.

## Cause

Game-id equivalence and card source classification were reimplemented at each consumer instead of
using one shared identity/source contract, and provider-owned identity leaked into generic module
code and tests.

## Resolution

- Added `Re.Product.GameIdAliases` (`Matches`, `Short`, `Qualify`) as the single exact plus
  `eco:` short/qualified alias rule; Netplay and Discord both use it.
- Genericized Discord examples and errors to a neutral game id.
- Library classifies cards from declared source, `library:` prefix or `OwningStore` only; it no
  longer infers a store from a Steam-prefixed id or a literal source.
- Removed game-title markers from the shared Windows shortcut scanner.
- Provider modules own `ProviderId` constants and provider tests use neutral unknown capabilities.

## Prevention

Discord tests exercise exact, case-insensitive and alias matching through the shared helper;
Library tests cover source/kind classification through declared source and owning store; the
module gate checks manifests, account providers and generic modules together.
