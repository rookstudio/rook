# FR-0125: Netplay registered party providers during package validation

- **Status:** fixed
- **Severity:** p1
- **Area:** module/netplay
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/NetplayPartyRegistrationTests.cs
- **Source:** `rook-modules/modules/Re.Module.Netplay/NetplayModule.cs`; `NetplayProductPlugin.cs`

## Symptom

Loading a netplay package for validation mutated the live `PartyInviteRegistry`: the registration
path added a joiner and invite source from a throwaway module generation. A second validation or a
module already loaded could then fail with a duplicate provider id, and deactivating the plugin
could not withdraw a provider that had never been owned by it.

## Cause

`NetplayModule.Register` performed registry side effects. Validation uses the real module
registration path with a forked service bag; the fork shares registry references, so a validation
load reached the live composition.

## Resolution

The party joiner and source are now owned by `NetplayProductPlugin`. `Register` only constructs
the plugin and passes the registry, session store and clock; `ActivateAsync` removes a stale
same-id provider and adds the live ones; `DeactivateAsync` removes them. Registration is
side-effect free, and re-activation is idempotent.

## Prevention

`NetplayPartyRegistrationTests` proves registration alone does not mutate the registry, activation
registers both providers, deactivation returns `party.join-unavailable`, and a stale same-id joiner
is replaced on re-activation.
