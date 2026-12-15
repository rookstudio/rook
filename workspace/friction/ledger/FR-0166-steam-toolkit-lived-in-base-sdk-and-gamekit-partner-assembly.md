# FR-0166: Steam toolkit lived in the base SDK and GameKit partner assembly

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/steam
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Steam.Tests/SteamClientTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/BundledContractApiTests.cs
- **Guard:** gate: rook/gate.sh
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook/src/Re.Module.Sdk/Re.Module.Sdk.csproj`

## Symptom

The base launcher repository owned the `Re.Steam` provider toolkit, packed its assembly into
`Re.Module.Sdk`, and granted it `InternalsVisibleTo` from `Re.GameKit`. A Steam implementation
detail therefore sat in the game-free base and in the SDK ABI surface, while game and module
projects depended on `$(RookRoot)\src\Re.Steam`.

## Cause

`Re.Steam` started as a host convenience library before the provider/package boundary existed.
When games needed Steam manifest and launch helpers, the simplest path was to keep it in the base
tree and bundle it in the SDK rather than give it a provider-owned package location and a public
GameKit contract.

## Resolution

Moved `Re.Steam` and its tests to `rook-modules/libs/Re.Steam` and
`rook-modules/tests/Re.Steam.Tests`. `Re.Module.Sdk` no longer references or packs `Re.Steam.dll`.
`Re.GameKit` no longer friends `Re.Steam`: the one internal helper it used (`RegularFile`) is now a
documented public GameKit surface. `ModulesRoot` path properties point every module and game
project at the provider toolkit without putting it in the base. The loader and provenance
classifier still recognize `Re.Steam` as a shared module-owned library so packages carrying it
resolve one runtime copy.

## Prevention

The SDK bundle test asserts `Re.Steam.dll` is absent and not loadable from the SDK package;
`check-sdk-consumer.sh` tests the same property on the packed package. The Steam tests and their
88 cases now run in the `rook-modules` gate, and `rook/scripts/check-architecture.sh` keeps the
base source tree free of the provider project.
