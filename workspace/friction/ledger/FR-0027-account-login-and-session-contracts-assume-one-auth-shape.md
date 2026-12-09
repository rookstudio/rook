# FR-0027: Account login and session contracts assume one auth shape

- **Status:** fixed
- **Fixed:** 2026-12-10
- **Guard:** test: rook-modules/tests/Re.Module.Accounts.Tests/AccountChallengeTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/Accounts/HytaleAccountProviderTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/Accounts/HytaleAccountSessionProviderTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Accounts.Tests/AccountMaterialTests.cs
- **Guard:** test: rook/tests/Re.Modules.Tests/LauncherModuleLoaderTests.cs
- **Severity:** p1
- **Area:** sdk/accounts
- **Found:** 2026-12-10
- **Source:** no public issue

## Symptom

The account surface has one interactive login shape and one session shape, but the games do not.
Hytale uses browser authorization-code + PKCE with a loopback callback and then exchanges the account
access token for a two-token game session. Microsoft/Minecraft uses device-code or browser flows
depending on the host. SS14-style providers use a direct username/password exchange. Steam and
similar stores use a ticket or local session. Offline profiles need no network at all. An API-key
provider needs no interactive challenge.

The current `AccountChallengePresenter(code, uri)` is device-code-shaped. Hytale has to pass the
literal string `"browser"` as the code to fit a browser redirect into it. `IAccountSessionBroker`
returns one access token, so a derived game session is either stored through a game-owned workaround
or cannot be represented at all. Adding a second auth format currently means adding another
provider-specific exception rather than another data point in one model.

## Cause

The account contracts were shaped around the first providers and a single access-token session. A
challenge is a protocol fact (show a code, open a URL, ask for credentials, ask for an API key, ask
for nothing), not a pair of strings. A session is a set of named materials with one expiry, not
necessarily one token. The provider registry already isolates provider code, but the data crossing
the boundary is narrower than the providers it must carry.

## Next

1. Replace the presenter call with a typed challenge model: `DeviceCode`, `BrowserUri`, `Credentials`,
   `ApiKey`, `None`, each carrying only the fields the surface needs. Keep a compatibility overload
   while first-party providers migrate.
2. Add `IAccountSessionProvider` (or an equivalent capability) in `Re.Accounts` that returns named,
   operation-scoped materials and an expiry, not an untyped string. A provider that only supports a
   raw access token returns one material; Hytale returns identity and session tokens; an offline
   provider returns none.
3. Make the game request format-neutral: a capability plus optional parameters, never a provider id
   switch. Do not copy an OAuth assumption into the request type.
4. Add a conformance matrix with one fake provider per shape (device code, browser redirect,
   username/password + TOTP, API key, offline) and assert each one can log in, refresh where
   supported, and produce the materials its capability advertises.
5. Keep `after` optional for account ordering. A game must stay loadable without an account module;
   online play can refuse, offline play must not.

This is a host API release, not a game-local patch: it adds public `Re.Accounts` types and changes
the account login contract. Plan it with the contract-version wave rather than smuggling it into a
game module.

## Resolution

Typed `AccountChallenge`/`AccountChallengeKind` and `AccountChallengeHandler` landed in the
contract-3 wave. Hytale presents `BrowserUri`; Microsoft and Ely.by present `DeviceCode`; SS14 uses
the provider-neutral credential prompt and TOTP secret; offline and API-key shapes are covered by the
same contract. The legacy `AccountChallengePresenter` constructor maps `browser` to `BrowserUri` and
every other code to `DeviceCode`, so an unmigrated caller still compiles. Derived sessions are
`IAccountSessionProvider` + `AccountSessionLease` + named `AccountSecretMaterial`, and games ask by
capability plus parameters. Optional account ordering is schema 2 `afterOptional`, not a required
`after` edge.

Guards: `AccountChallengeTests.cs`, `HytaleAccountProviderTests.cs`,
`HytaleAccountSessionProviderTests.cs`, `AccountMaterialTests.cs`, and
`LauncherModuleLoaderTests.cs` (optional ordering present/absent/cycle).

## Prevention

`AccountChallengeTests` exercises every challenge shape through the provider interface and asserts
the legacy constructor still maps browser and device codes. Hytale's provider test asserts the
browser challenge carries no fake code, and the account material tests keep the lease/expiry/refusal
path explicit. The loader tests cover present, absent and cyclic optional ordering so an account
dependency cannot silently become required again.
