# FR-0107: Account freshness and expiry have no shared surface

- **Status:** open
- **Severity:** p2
- **Area:** sdk/accounts
- **Found:** 2026-12-13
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

## Next

Add a read-only account-health query to the account contracts (state, expiry, whether refresh is
possible) and a next command, then surface it through `IGameStatus.Facts` or a diagnostic source in
every authenticated game. Keep refresh policy in the account service so a game never invents its own
expiry rule.
