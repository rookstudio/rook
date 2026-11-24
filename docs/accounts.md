# Accounts and provider modules

Status: **implemented** for the offline, Microsoft and Ely.by boundary. This document records the
provider-neutral account model, the capability contract and the migration from the former
Minecraft-owned account surface.

## Goal

`rl` is a multi-game launcher. An account must not belong to a game module, and a game must not
require every account provider to be installed.

```text
AccountProvider -> AccountCapability -> GameModule
```

A game asks for a capability, not for a provider-specific account type:

```text
Minecraft -> minecraft:java-session OR minecraft:elyby-session
Sunrise   -> minecraft:java-session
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

`Re.Accounts.AccountRepository` persists records under `account` and reads legacy
`account:minecraft` records so existing state migrates in place. SQLite keys rows by
assembly-qualified CLR type, so `Re.Module.Accounts` uses a small `IAccountLegacyReader` bridge
backed by the former `Re.Accounts.Minecraft` repository; the generic record never depends on that
assembly. The repository also stores explicit `AccountBinding(consumerId, accountId)` records.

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
```

`AccountProviderRegistry` is seeded by the composition root and filled by optional provider
modules. `Re.Module.Accounts` always registers the offline provider; Microsoft and Ely.by are
separate startup modules.

### Capabilities

Capabilities are open strings. The shipping ones are:

| Capability | Issuer | Consumers |
|---|---|---|
| `minecraft:java-session` | Microsoft/Xbox | Minecraft, Sunrise |
| `minecraft:elyby-session` | Ely.by | Minecraft |
| `steam:ticket` | future Steam provider | future Steam-backed game |

Minecraft asks for both Minecraft flavors in one broker call. Sunrise asks only for
`minecraft:java-session`, so an Ely.by account is correctly refused for online Sunrise rather than
being passed through as a Mojang session.

`IAccountSessionBroker.AcquireAsync(account, capabilities)` selects the first capability the
provider advertises, refreshes an expiring credential, and returns an `AccountSession` with the
opaque reference and a read-only view of the account vault. `Supports(account, capability)` answers
the same question without refreshing or reading a credential, so a game status can say whether an
online session is available before Play is attempted. A game converts the access token to its
own launch boundary; the token never enters product metadata, command arguments, logs or JSON.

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
src/Re.Accounts.Microsoft/        Microsoft/Xbox login and refresh
src/Re.Accounts.ElyBy/            Ely.by login and refresh
modules/Re.Module.Accounts/       store, vault, offline provider, rl account commands
modules/Re.Module.Accounts.Microsoft/
modules/Re.Module.Accounts.ElyBy/
```

Dependency direction:

```text
Game modules -> Re.Accounts
Provider modules -> Re.Accounts
Re.Module.Accounts -> Re.Accounts
```

No game module references a provider module. The account plugin keeps the historical
`re.product` secret scope so credentials written by the former Minecraft-owned account surface
remain readable after migration.

Minecraft consumes `IAccountDirectory` and `IAccountSessionBroker`; `Re.Module.Minecraft` no longer
owns account commands or credential storage. Sunrise does the same through
`HorizonPlatformSessions`.

## Commands

Account login and inspection are global:

```text
rl account login offline --name NAME
rl account login microsoft
rl account login elyby
rl account list
rl account show NAME
rl account refresh NAME
rl account logout NAME
rl account use NAME --for minecraft|sunrise
rl account bindings
```

Provider availability follows module installation. With only `modules/accounts`, offline works and
`rl account login microsoft` reports `account.provider-unavailable`. The old
`rl minecraft account ...` surface is not registered by production.

## Offline identity

Offline is a platform identity with no credential:

```text
Account { provider = offline, username = "Steve" }
```

The account core stores only the name. Each game derives its own local identity:

- Minecraft derives the version-3 offline UUID from `OfflinePlayer:NAME`;
- Sunrise passes `SUNRISE_PLAYER_NAME`;
- a future game may derive a different local id.

## Acceptance

- Core `rl` starts without any online provider module and still offers offline accounts.
- Removing `Re.Module.Accounts.Microsoft` does not break offline Minecraft, offline Sunrise or
  Ely.by login.
- Removing `Re.Module.Minecraft` still allows account login and offline Sunrise; online Sunrise
  reports a capability refusal rather than referencing a Minecraft plugin.
- An Ely.by account is refused for online Sunrise, while it remains usable by Minecraft.
- Selecting a Steam account for Minecraft reports a capability mismatch before launch.
- Tokens are absent from product state, command lines, logs, journals and JSON output.
- Existing account ids and opaque credential handles survive migration.

## Remaining boundaries

- Provider modules are trusted startup code; there is no signature verification, sandbox or hot
  unload.
- The account record still carries a legacy `profileId` convenience field in addition to
  `profiles`; Minecraft uses it for launch identity.
- Microsoft currently advertises the Minecraft Java capability, not a generic Microsoft identity
  capability. A future non-Minecraft Microsoft-backed game needs another capability, not a new
  account type.
- Account list/show rendering is plain; the former Minecraft skin preview was not moved into the
  provider-neutral surface.
- Steam remains a future provider module.
- The acceptance suite still contains a test-only bridge for instance tests written against the
  former Minecraft-owned account plugin; production composition uses the modules above.
