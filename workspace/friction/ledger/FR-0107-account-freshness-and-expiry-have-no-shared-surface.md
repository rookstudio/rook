# FR-0107: Account freshness and expiry have no shared surface

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/accounts
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Cli.Tests/AccountHealthTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftAccountHealthTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleCapabilityTests.cs
- **Guard:** test: rook-games/games/ss14/tests/Re.Module.SS14.Tests/SS14ModuleTests.cs
- **Guard:** test: rook-games/games/sunrise/tests/Re.Module.Sunrise.Tests/SunriseModuleTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/GameStatus.cs`; `rook/src/Re.Module.Contracts/Product/DiagnosticContracts.cs`; `rook-games/games/ss14/modules/Re.Module.SS14/SS14GameStatus.cs`

## Symptom

An authenticated game can only discover an expired or soon-to-expire login by trying to acquire a
session during a launch, and no status, doctor or diagnostic surface can say "sign in again". SS14's
redial handoff must preserve the selected account without knowing whether its token is still usable,
and a failed acquire surfaces as a launch failure rather than an account-health fact.

## Cause

The shared account service owns refresh policy and expiry, but exposes it only through acquire.
`IGameStatus` has no account-health field, `IDiagnostics` has no source for it, and there is no
provider-neutral "check/refresh now" read. Each game therefore either refreshes at an arbitrary
moment or dead-ends at the launch gate.

## Resolution

The account contracts add `AccountHealth` (state, expiry, `CanRefresh`, optional exact `Next`
command) and `AccountHealthStates` (fresh, expiring, expired, sign-in-required, offline,
provider-unavailable, capability-unavailable), exposed through
`IAccountSessionBroker.GetHealth(account, capability)` with a conservative default. `AccountService`
implements provider-aware health using its existing expiry skew and capability checks without
refreshing or mutating the account. Account list/show commands surface `Health`, `CanRefresh` and
`AccountNext`. Minecraft, Hytale, SS14 and Sunrise publish `accountHealth` (plus expiry,
refreshability and next where available) through `GameStatus.Facts`; refresh policy stays in the
account service.

## Prevention

`AccountHealthTests` covers offline, unavailable provider/capability, missing credential,
expired/expiring/fresh transitions and that `GetHealth` neither refreshes nor mutates state;
`MinecraftAccountHealthTests`, `HytaleCapabilityTests`, `SS14ModuleTests` and
`SunriseModuleTests` assert each game publishes broker health facts and a remediation command for
expired/missing sign-ins while omitting facts when no account is selected.
