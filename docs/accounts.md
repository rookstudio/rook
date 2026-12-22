# Accounts and provider modules

Status: **implemented** for the offline, Microsoft, Ely.by, Hytale and SS14 boundary. This document
records the provider-neutral account model, the capability contract and the module boundary.

Owner: rook · Read next: [module-sdk.md](module-sdk.md)

## Goal

`rl` is a multi-game launcher. An account must not belong to a game module, and a game must not
require every account provider to be installed.

```text
AccountProvider -> AccountCapability -> GameModule
```

A game asks for a capability, not for a provider-specific account type:

```text
Minecraft -> minecraft:game-session              (any launch provider)
          -> minecraft:java-session              (official licence proof only)
Sunrise   -> minecraft:java-session              (official session only)
Terraria  -> steam:ticket (future)
```

## Implemented domain

### Account

`Re.Accounts.Account` is a provider-neutral durable record:

```text
Account {
  id                 launcher-stable id
  provider           offline / microsoft / elyby / future provider
  username           provider-visible display name
  profileId          optional primary service profile
  profiles           optional service profiles keyed by service
  expiryUtc          optional credential expiry
  credentialHandle   opaque vault reference, never a token
  schemaVersion
}
```

`Re.Accounts.AccountRepository` persists records under `account` and stores explicit
`AccountBinding(consumerId, accountId)` records. The account database is created only from the
provider-neutral model.

The account database never contains tokens. The vault keeps an `AccountCredential` JSON bundle
(`accessToken`, optional `refreshToken`) behind the handle.

### Provider

`Re.Accounts.IAccountProvider` owns login and refresh:

```text
IAccountProvider {
  Id
  DisplayName
  Capabilities
  LoginAsync(AccountLoginRequest, ct)
  RefreshAsync(Account, AccountCredential, ct)
}

AccountLoginRequest {
  PresentChallenge(...)          // device-code flow
  Name                           // offline identity hint
  AskCredentials(...)            // interactive username/password prompt
  AskSecret(...)                 // one secret discovered after a challenge, e.g. TOTP
}
```

A provider that needs a password or one-time code calls `AskCredentials`; the account module owns
the terminal or GUI prompt. `IPrompt.AskSecretAsync` masks terminal input and sends a `secret`
prompt frame to a GUI, so a provider never reads a credential from an environment variable.
`IAccountRegistrar` is the public write seam (`AddAsync`, `RefreshAsync`, `LogoutAsync`); a game
uses it instead of casting to `AccountService` or `AccountRepository`. `Re.Module.Accounts` provides
it alongside `IAccountDirectory` and `IAccountSessionBroker`.

`AccountProviderRegistry` is seeded by the composition root; modules contribute providers through
`IModuleConfiguration.AddAccountProvider`, and the loader applies accepted contributions after a
successful load. `Re.Module.Accounts` always contributes the offline provider; Microsoft and
Ely.by are separate startup modules (`accounts.microsoft`, `accounts.elyby` in `rook-modules`).
Game-specific providers travel as host-trusted package components inside the game package:
Hytale's `accounts.hytale` (`Re.Module.Accounts.Hytale` under `games/hytale/modules`) and SS14's
`accounts.ss14` (`Re.Module.Accounts.SS14` under `games/ss14/modules`) are declared by those
packages' `components.json`, not by separate add-on modules. A refresh cannot invent a missing UUID or username,
cannot rebind an account to a different provider profile, and a failed deletion of the superseded
vault handle is retried by the next account refresh.

### Capabilities

Capabilities are open strings. The shipping ones are:

| Capability | Issuer | Consumers |
|---|---|---|
| `minecraft:java-session` | Microsoft/Xbox | Sunrise and Minecraft's official licence gate |
| `minecraft:game-session` | Microsoft/Xbox, Ely.by, future providers | Minecraft launch |
| `hytale:game-session` | Hytale official provider (`accounts.hytale`) | Hytale launch |
| `ss14:session` | SS14 official provider (`accounts.ss14`) | SS14 launch |
| `steam:ticket` | future Steam provider | future Steam-backed game |

`minecraft:java-session` is the official Mojang/Microsoft session capability: Sunrise asks for it
directly, and Minecraft uses `Supports(account, "minecraft:java-session")` as the entitlement proof
for game-file downloads and `--offline`. `minecraft:game-session` is the provider-neutral Minecraft
launch session: any provider that can supply a Minecraft-compatible online session advertises it
and returns the same named material contract. Minecraft never inspects `Account.Provider` and does
not know which official or third-party provider is selected. A third-party provider therefore
enables online play without requiring a Microsoft account, while official downloads remain gated
by the separate official capability.

`IAccountSessionBroker.AcquireAsync(account, capabilities)` selects the first capability the
provider advertises, refreshes an expiring credential, and returns an `AccountSession`. The session
is broker-issued and opaque: its credential reference and source vault are private, and a game asks
for a read-only `ProjectCredential()` projection bound to that one credential. It cannot use the
session to read another account. `Supports(account, capability)` answers the same question without
refreshing or reading a credential, so a game status can say whether an online session is
available before Play is attempted.

For game sessions that need more than one derived value, `IAccountSessionBroker.AcquireMaterialAsync`
asks an `IAccountSessionProvider` to derive named values behind an operation-scoped
`AccountSessionLease`. The lease owns temporary vault references and deletes them when disposed.
Minecraft's `minecraft:game-session` material contract (and Sunrise's
`minecraft:java-session` material contract) is:

| Material name | Meaning |
|---|---|
| `username` | Minecraft player name |
| `uuid` | Minecraft profile UUID |
| `user-type` | Provider-supplied authentication type passed through to the game |
| `access-token` | Operation-scoped session token |

Providers validate missing material and return it with `AccountSessionResult`; the game validates
the exact names and uses the provider-supplied `user-type` verbatim instead of assuming a provider
flavor. The token never enters product metadata, command arguments, logs or JSON.

Every `AccountSessionValue` defaults to `Secret: true`. A provider may explicitly mark a value
`Secret: false` only for safe public profile metadata (for example username or UUID) that a
consumer may read as a visible fact; anything else remains a vault handle. `AccountSecretMaterial`
carries the same flag so the host launch boundary can distinguish secret placeholders from visible
facts.

### Launch material binding

`Re.Application.Launching.AccountLaunchMaterials` is the shared game-neutral adapter from one
account material lease to a launch:

- `AccountLaunchMaterialRequest(accountId, capability, parameters?, placeholders?)` names the
  launcher-stable account, the capability that derives values, up to 16 bounded parameters, and a
  material-name to distinct launch-placeholder map (up to 32 materials; placeholder <=128 chars,
  no whitespace/control). Every secret material must have a placeholder; a requested placeholder
  whose material is missing fails (`session-material-missing`), and a secret material without a
  placeholder fails (`session-material-unmapped`). Non-secret materials never need a placeholder.
- `AccountLaunchMaterialLease` owns the provider lease, exposes `Materials` (secret
  `LaunchSecretMaterial` handles with placeholders), `VisibleValues` (only values the provider
  marked `Secret: false`, bounded to 4096 chars with no control), and `ExpiresUtc`; disposing it
  deletes every derived value, including on mapping failure.
- `IAccountLaunchWorkflow.LaunchAsync(ApplicationLaunchRequest, AccountLaunchMaterialRequest, ct)`
  resolves the account, checks broker capability support, acquires and maps the material, launches
  with the placeholder handles, and returns `AccountLaunchResult(Launch, VisibleValues)`. The lease
  is disposed after success, refusal, preview or exception. `AccountLaunchWorkflow` is the
  in-process implementation; the composition root and test host provide `IAccountLaunchWorkflow`.

In a guest module, the same seam is exposed through a host-call proxy
(`launch.workflow.account-launch`) and is the only way to pass account-derived secrets into a
launch. The guest supplies only the bounded account id, capability, parameters and material-name to
placeholder map; the host requires the account to be selected/authorized for that guest, requires
the capability to be declared in the module's manifest `capabilities`, checks broker support and
one-shot launch dispatch consent, acquires the material host-side, injects secret
`LaunchSecretMaterial` placeholders at the process boundary, returns only explicitly non-secret
visible facts, and disposes the lease after every outcome. Direct guest
`IAccountSessionBroker.AcquireAsync`, `AcquireMaterialAsync` and `ReadAccessTokenAsync` calls remain
refused; the guest also cannot call the launch workflow with raw `LaunchSecretMaterial` instances.

### Selection

Selection is per consumer:

```text
AccountBinding(consumerId, accountId)
```

Resolution order is the explicit consumer binding, the `default` binding, then no account. An
instance may still name an explicit account; that override is checked by the game when it requests
a capability. `rl account use NAME --for minecraft` writes a consumer binding without disturbing a
Sunrise or future Terraria binding.

## Modules

```text
src/Re.Accounts/                  records, repository, credentials, providers, broker
# optional registry module, not in the base launcher archive:
modules/Re.Module.Accounts/       store, vault, offline provider, rl account commands
# in rook-modules, shipped as optional registry packages:
src/Re.Accounts.Microsoft/        Microsoft/Xbox login and refresh
modules/Re.Module.Accounts.Microsoft/
src/Re.Accounts.ElyBy/            Ely.by login and refresh
modules/Re.Module.Accounts.ElyBy/
games/hytale/src/Re.Accounts.Hytale/  Hytale OAuth login and game-session material
games/hytale/modules/Re.Module.Hytale.Accounts/   host-trusted Hytale package component
games/ss14/src/Re.Accounts.SS14/      SS14 auth login and session material
games/ss14/modules/Re.Module.SS14.Accounts/       host-trusted SS14 package component
```

The `accounts` module, the online providers and all game modules are registry packages; the base
launcher archive contains none of them.

Dependency direction:

```text
Game modules -> Re.Accounts
Provider modules -> Re.Accounts
Re.Module.Accounts -> Re.Accounts
```

No game module references a provider module. The account plugin owns its `re.accounts` secret
scope.

Minecraft consumes `IAccountDirectory` and `IAccountSessionBroker`; `Re.Module.Minecraft` no longer
owns account commands or credential storage, and has no provider-specific branches. Both Microsoft
and Ely.by implement `IAccountSessionProvider` for the generic `minecraft:game-session` material
contract, while Microsoft also supplies the official `minecraft:java-session` capability. Sunrise
does the same through `SunrisePlatformSessions`. The Hytale game module carries no account provider:
its host-trusted `accounts.hytale` package component contributes `hytale:game-session` material,
and Hytale launch requests it through host-owned `IAccountLaunchWorkflow` placeholders. SS14
likewise carries `accounts.ss14` as a host-trusted package component; its launch uses
`IAccountLaunchWorkflow` with capability `ss14:session` and the `access-token` placeholder, while
guest sign-in/refresh refuse cleanly because account registration is host-owned and not exposed
to guests.

An alternative access provider is an installed module, not a branch in a game package. It
contributes an `IAccountProvider`/`IAccountSessionProvider` advertising the game's session
capability; when it also needs launch arguments, environment or client-file patching, it
contributes an `ILaunchExtension`. The host runs launch extensions generically in preview,
consent and the approved process boundary, so the game module has no trace of the side module.
See [`module-sdk.md`](module-sdk.md#contributions) for the launch extension contract.

## Commands

Account login and inspection are global:

```text
rl account login offline --name NAME
rl account login <provider>
rl account login-capability <capability>
rl account list
rl account show NAME
rl account refresh NAME
rl account logout NAME
rl account use NAME --for minecraft|sunrise
rl account bindings
```

Provider availability follows module installation. With the `accounts` module installed and no
online provider module, offline works and both `rl account login <provider>` and
`rl account login-capability <capability>` report
`account.provider-unavailable`. Capability login picks the lowest-id installed provider that
advertises the requested capability (for example
`rl account login-capability minecraft:java-session`); game status cells and refusal messages use
that command instead of naming a provider module. `account list` carries the installed online
providers in its typed payload, and the desktop sign-in card renders one button per provider from
that payload; no optional provider name is compiled into the base launcher. `AccountProviders`
exposes only the built-in `offline` id; optional providers own their provider ids. Account commands
are only global; Minecraft keeps `--account` as an instance/launch override checked against a
session capability.

Online login is a device-code flow, so it is declared long-running and requires a prompt channel.
A redirected or automated run refuses with `account.interactive-required` before the provider makes
its first request; offline login still works headless. A provider timeout becomes an
`account.timeout` failure payload, while cancellation by the caller remains cancellation. A
refresh must return the same provider profile; a changed UUID/profile id is refused with
`identity-mismatch`, and provider HTTP failures retain their status and OAuth error description.

## Offline identity

Offline is a platform identity with no credential:

```text
Account { provider = offline, username = "Steve" }
```

The account core stores only the name. Each game derives its own local identity:

- an offline account is a platform identity and remains useful for games that accept one;
- Minecraft refuses an offline account for a download and for a launch; `--offline` there still
  needs a selected Microsoft account that owns the game and derives the version-3 UUID from its
  name;
- Sunrise passes `SUNRISE_PLAYER_NAME` for `--offline`, but only after the selected Microsoft
  account proves the Minecraft licence;
- a future game may derive a different local id.

## Acceptance

- With the optional `accounts` module installed, `rl` starts without any online provider module and
  still offers offline accounts for games that accept them; the base launcher without `accounts`
  loads no account module or account commands.
- Removing `Re.Module.Accounts.Microsoft` does not break offline account management or Ely.by
  login, but Minecraft and Sunrise refuse downloads and Play without the Microsoft ownership
  proof.
- Removing `Re.Module.Minecraft` still allows account login and local account management; Sunrise
  needs the Microsoft provider and reports a capability refusal rather than referencing a
  Minecraft plugin.
- An Ely.by account is refused for online Sunrise and for Minecraft downloads and `--offline`,
  while it can still launch an installed Minecraft instance online through the generic
  `minecraft:game-session` material contract.
- Selecting a Steam account for Minecraft reports a capability mismatch before launch.
- Tokens are absent from product state, command lines, logs, journals and JSON output.

## Remaining boundaries

- Account providers are host-trusted code, not guest contributions. Official game-specific
  providers (`accounts.hytale`, `accounts.ss14`) are host-trusted components inside the single
  `hytale` and `ss14` game packages (`components.json`); shared Microsoft/Ely.by providers remain
  `rook-modules` add-ons. When admitted under the signed official add-on inventory they run as
  trusted in-process code under host placement policy. Guest placement is selected by host policy
  (`modules.placement`: `official-guest` default, `official-in-process`, `force-guest`), not by
  `sandbox.grants.json` alone; `sandbox.grants.json` is a signed capability declaration for guest
  execution, not a mode switch or authority grant. Publisher/third-party registry modules are
  guest-only by default, with an explicit per-module unsandboxed grant as the sole exception
  outside `force-guest` (CLI/API/backend/desktop UI; `force-guest` ignores every grant and fails
  closed). Account providers remain an unsupported guest contribution family (`accountProvider`),
  recorded and unavailable in the guest; third-party host-backed providers use a host-trusted
  package component with an unsandboxed grant. On platforms without a guest runtime,
  `official-guest` resolves admitted official add-ons in-process while publisher/third-party
  modules require a valid unsandboxed grant or refuse with `module.placement.guest-unavailable`.
  In-process official code remains
  trusted and can technically bypass API conventions; the guest placement is the enforced boundary.
  A running daemon hot-unloads a module generation; a one-shot process exits. Permissions are
  advisory.
- In a guest module, account session material stays host-side. The guest account directory and
  session broker expose capability queries (`Supports`, `GetHealth`, `GetSelectedForCapability`)
  and a host-owned session-file projection; `AcquireAsync`, `AcquireMaterialAsync` and
  `ReadAccessTokenAsync` fail in the guest seam, so raw token values never cross the host-call
  channel. For launch secrets, `IAccountLaunchWorkflow` is the host-proxied seam: the module
  supplies the bounded request and placeholder map (with its manifest declaring the requested
  capability), and the host acquires, injects placeholders, returns only explicitly non-secret
  visible facts and disposes the lease. `IAccountSessionFileProjection.ReserveAsync` reserves a
  single-use host path, `MaterializeAsync` asks the host broker to derive the requested named
  material and write a private session file (owner-only permissions), and returns only the path and
  lease id; disposal or lease expiry deletes the file host-side. Reservations are bound to the
  account id/provider and capability, expire, and are validated against the guest's authorized
  account set. The host session directory lives outside guest-accessible roots and is refused if it
  overlaps one.
- Guest account selection is capability-scoped and host-authorized: `account.session.selected`
  authorizes the returned account for that guest session, a preferred consumer id must be owned by
  the guest module (an `eco:`-prefixed owned consumer is accepted), and `account.select` is refused
  because selection changes are host-owned. Account launch material accepts only an account selected
  or capability-authorized for that guest and a capability declared in the module manifest
  `capabilities`; missing selection, an undeclared capability, an unsupported provider capability,
  invalid request bounds, or missing one-shot launch dispatch consent when `AllowLaunch` is
  requested fail closed. In-process provider
  modules still use the full `IAccountSessionBroker`; the host session-file projection and visible
  launch facts are not a general information-flow boundary.
- The account record carries a primary `profileId` in addition to `profiles`; providers publish
  the Minecraft profile under `profiles["minecraft:java"]`, and the game consumes the generic
  session material rather than a provider id.
- Microsoft currently advertises the official Minecraft Java capability, not a generic Microsoft
  identity capability. A future non-Minecraft Microsoft-backed game needs another capability, not
  a new account type.
- Account list/show rendering is plain; the former Minecraft skin preview was not moved into the
  provider-neutral surface.
- Steam remains a future provider module.
