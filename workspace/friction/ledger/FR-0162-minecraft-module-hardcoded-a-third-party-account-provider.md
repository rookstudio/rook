# FR-0162: Minecraft module hardcoded a third-party account provider

- **Status:** fixed
- **Severity:** p1
- **Area:** game/minecraft
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Accounts.Tests/AccountProviderTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftModuleTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Eco.Minecraft.Tests/LaunchTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Guard:** gate: rook-games/gate.sh
- **Source:** `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftProductPlugin.cs`

## Symptom

The public Minecraft game module contained explicit hooks for one unofficial third-party
authentication provider: it switched on `AccountProviders.ElyBy`, requested the provider-specific
`minecraft:elyby-session` capability alongside Microsoft's session, encoded an `elyby|` launch
identity, passed `--userType elyby`, and special-cased the provider in status/licence checks. A
third-party provider could therefore play Minecraft without a Microsoft account only because the
game module named it. Adding another compatible provider required editing the game module.

## Cause

Minecraft treated the two authentication ecosystems as a provider-id switch inside the game
module instead of consuming a provider-neutral session contract. Licence proof and online-launch
eligibility were both derived from `Account.Provider`, and the launch identity format itself was
split into `msa|` and `elyby|` prefixes.

## Resolution

Minecraft now knows one generic launch capability, `minecraft:game-session`, and one official
licence capability, `minecraft:java-session`. Microsoft and Ely.by both implement
`IAccountSessionProvider` for `minecraft:game-session` and return the same named material contract
(`username`, `uuid`, `user-type`, `access-token`); only Microsoft advertises the official
`minecraft:java-session` used for downloads, `--offline` and Sunrise. Minecraft acquires the
material lease through `IAccountSessionBroker.AcquireMaterialAsync`, builds a generic
`session|username|uuid|user-type` identity, maps the token to its launch placeholder and never
reads `Account.Provider` or names a provider-specific capability. Official files and offline mode
still require the official capability; any session-capable provider can launch an installed
instance online.

## Prevention

`AccountProviderTests` pins the capability lists and material values of both provider modules;
`MinecraftModuleTests` exercises the generic alternative-provider path without any provider id in
the game module; `LaunchTests` pins generic session identity parsing and arbitrary provider user
types. `rg -i "elyby" rook-games/games/minecraft` is expected to stay empty.
