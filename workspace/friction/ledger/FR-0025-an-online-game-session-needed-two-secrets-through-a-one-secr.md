# FR-0025: An online game session needed two secrets through a one-secret seam

- **Status:** fixed
- **Severity:** p2
- **Area:** game/hytale
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleOnlineLaunchTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Accounts.Tests/AccountMaterialTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/Accounts/HytaleAccountSessionProviderTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleSessionMaterialTests.cs
- **Source:** no public issue

## Symptom

Hytale's authenticated client needs two argument tokens from one official game session, the
identity token and the session token. The launch contract accepts one `LaunchSecretMaterial` from
an account broker, so the obvious path either needed a platform change or would have put one token
in a second argv value outside the secret boundary.

## Cause

`LaunchSecretMaterial` models one provider-owned credential projected to one placeholder. A game
session is a derived pair, not the account credential itself, and the client requires both values
as separate arguments.

## Resolution

The first fix kept the pair in the Hytale plugin: `StartAsync` minted the game session, stored both
values in its plugin-scoped vault for one operation, and deleted them after start. That workaround
is gone. The platform now carries a list of `LaunchSecretMaterial` through `LaunchWorkflow`, routes
each alias through a composite vault, and the Hytale provider implements
`IAccountSessionProvider`; `AccountService.AcquireMaterialAsync` returns an `AccountSessionLease`
that owns the two values and deletes them on dispose. The game maps provider names to its two argv
placeholders, and `HytaleLaunch` only forwards the approved secret refs. The preview never acquires
a lease.

## Prevention

`HytaleOnlineLaunchTests` asserts that a preview carries no secrets or values and that an approved
start forwards exactly the platform-supplied refs. `AccountMaterialTests` asserts named material,
the one-shot session-vault scope, expiry, and disposal; `HytaleAccountSessionProviderTests` asserts
the provider's values and refusal paths. The Hytale README records that tokens are substituted only
at the process boundary and owned by the platform lease.
