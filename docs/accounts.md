# Accounts and provider modules

Status: **planned, not implemented**. This document is the working design for the next account
slice after the game-module extraction. It records the decision to separate account identity,
credential providers, capabilities and game-specific account bindings.

## Goal

`rl` is a multi-game launcher. An account must not belong to a game module, and a game must not
require every account provider to be installed.

The target shape is:

```text
AccountProvider -> AccountCapability -> GameModule
```

A game asks for a capability, not for a provider-specific account type:

```text
Minecraft -> minecraft:java-session
Sunrise   -> minecraft:java-session (current implementation)
Terraria  -> steam:ticket (future)
```

Offline identities are common to every game that explicitly supports offline play. A game decides
how to derive its local identity from a display name.

## Current state

The game-module extraction is complete, but accounts still live inside the Minecraft module:

- `src/Re.Accounts.Minecraft/MinecraftAccountRepository.cs` persists
  `MinecraftAccount` records under the `account:minecraft` entity kind.
- `MinecraftAccount` carries Minecraft-specific fields: `ProfileId` (Minecraft UUID),
  `Username` (Minecraft name), and a provider string.
- `modules/Re.Module.Minecraft/AccountProductPlugin.cs` registers both account commands and
  Minecraft instance/Java commands.
- Account commands are currently mounted as `rl minecraft account ...`.
- `modules/Re.Module.Sunrise/HorizonPlatformSessions.cs` reads the selected Microsoft account
  through `ModulePluginIds.Accounts` and the Minecraft plugin's scoped secret vault.
- Therefore offline Sunrise works without Minecraft, but online Sunrise depends on the Minecraft
  module. This is the coupling this slice removes.

## Domain model

### Account

A provider-neutral durable record, not a Minecraft profile:

```text
Account {
  id                 launcher-stable id
  provider           provider id, e.g. microsoft/elyby/offline/steam
  providerAccountId  stable id at the provider
  displayName        provider-visible name
  profiles           linked service profiles, keyed by service/capability
  credentialRef      opaque vault reference, never a token
  expiresAt          optional credential expiry
  schemaVersion
}
```

`profiles` is where game/service-specific data belongs:

```text
minecraft:java -> { uuid, name }
xbox           -> { xuid, gamertag }
steam          -> { steamId }
```

The account contract must not have a required Minecraft UUID or Minecraft username.

### Account provider

A provider module owns login, refresh and session acquisition:

```text
IAccountProvider {
  ProviderId
  DisplayName
  capabilities
  BeginLoginAsync(...)
  CompleteLoginAsync(...)
  RefreshAsync(account, ...)
  AcquireSessionAsync(account, capability, ...)
}
```

Providers are discovered from optional startup modules. The core account module always supplies
`offline`; Microsoft, Ely.by and Steam are separate optional modules.

### Account capability

Capabilities are opaque, game-owned strings. The account core does not need a closed enum:

```text
minecraft:java-session
xbox:identity
steam:ticket
```

A provider advertises what it can issue. A game module declares what it needs. Capability
mismatch is a typed refusal before launch, not a fallback to another account.

Microsoft can advertise `xbox:identity` and `minecraft:java-session`; Ely.by advertises
`minecraft:java-session`; Steam will advertise `steam:ticket`.

### Account binding

One global selected account is insufficient in a multi-game launcher:

- selecting a Microsoft account must not break a Steam game;
- selecting a Steam account must not break Minecraft;
- offline accounts may be used by several games.

Selection is therefore keyed by consumer:

```text
AccountBinding(consumerId, accountId)
```

`consumerId` is a game module id such as `minecraft`, `sunrise` or `terraria`. An instance may
optionally override the binding. A global default is allowed as a convenience, but it is never a
silent fallback when the selected account lacks the required capability.

Resolution order:

1. instance binding, if present;
2. consumer binding;
3. global default, only when compatible;
4. the sole compatible account, only when exactly one exists;
5. otherwise refuse with the compatible account ids and the missing capability.

## Offline identity

Offline is a platform-provided identity with no credential:

```text
Account { provider = offline, displayName = "Steve" }
```

The account core stores only the display name. Each game module derives its own local identity:

- Minecraft derives the version-3 offline UUID from `OfflinePlayer:NAME`;
- Sunrise passes `SUNRISE_PLAYER_NAME`;
- a future game may derive a different local id.

A game declares whether offline is allowed. An online-only game refuses an offline binding with a
capability-specific diagnostic.

## Module layout

```text
src/Re.Accounts/                 contract records, capabilities, provider and broker interfaces
modules/Re.Module.Accounts/      durable store, selection, vault, offline provider, account commands
modules/Re.Module.Accounts.Microsoft/
modules/Re.Module.Accounts.ElyBy/
modules/Re.Module.Accounts.Steam/       later
```

Dependency direction:

```text
Game modules -> Re.Accounts
Provider modules -> Re.Accounts
Re.Module.Accounts -> Re.Accounts
```

No game module references a provider module. No provider module references a game module.

`Re.Module.Minecraft` should consume the broker for `minecraft:java-session`; it should not know
whether the token came from Microsoft or Ely.by.

## Commands

Account login and inspection are global. Game modules do not own the account root.

```text
rl account login offline --name NAME
rl account login microsoft
rl account login elyby
rl account list
rl account show NAME
rl account refresh NAME
rl account logout NAME
rl account use NAME --for minecraft
rl account bindings
```

`--for` values are loaded module ids with completion. A missing provider command simply means that
provider module is not installed; it must not be an enum compiled into the core.

`rl minecraft account ...` is transitional and should be removed when the account module lands.
Minecraft keeps `--account` on instance and launch commands as an override that is checked against
`minecraft:java-session`.

## Session handling

- Tokens stay in the existing secret vault; the account database stores only opaque references.
- `IAccountSessionBroker.AcquireAsync(account, capability)` returns a short-lived opaque session
  handle with an expiry.
- A game module consumes the handle and converts it to its own launch environment (Minecraft
  launch details, Sunrise session file, future Steam ticket).
- The broker refuses an expired credential and asks the provider to refresh only where the
  provider supports refresh.
- Session values never enter command-line arguments, journals, logs, JSON results or account
  metadata.

There is an open design choice:

1. provider issues a capability-specific payload and the game module receives it; or
2. provider issues a provider-native token and the game module has an adapter.

The first keeps game behavior out of provider modules but requires a typed payload contract. The
second is more flexible but exposes provider tokens to game code. The safer default is the first:
capability-specific sessions with opaque, typed payloads.

## Migration slices

### Slice 1: account contract and offline provider

- Add `Re.Accounts` with `Account`, provider/capability contracts and binding records.
- Add `Re.Module.Accounts` with the durable store, vault integration, offline provider and global
  account commands.
- Migrate the existing `account:minecraft` records to the generic schema without changing ids.
- Keep the existing `MinecraftAccountRepository` as an adapter until the Minecraft module is moved.

### Slice 2: split Minecraft product code

- Split account registration out of `AccountProductPlugin`.
- Add `MinecraftProductPlugin` for instances and Java; it no longer registers account commands.
- Move Minecraft profile fields into the account's `minecraft:java` profile.
- Minecraft asks the broker for `minecraft:java-session` for online launch.

### Slice 3: provider modules

- Extract Microsoft and Ely.by into optional provider modules.
- Remove `ModulePluginIds.Accounts` and the Sunrise-to-Minecraft secret-vault dependency.
- Sunrise asks the broker for `minecraft:java-session`; offline remains independent of providers.
- The core account module contains no Microsoft/Ely.by types or client ids.

### Slice 4: selection and UX

- Add consumer bindings and `rl account use NAME --for CONSUMER`.
- Add compatibility diagnostics that name the required capability.
- Show provider, capabilities and bound consumers in `rl account list/show`.

### Slice 5: future providers

- Steam provider for a future Steam-backed game.
- Any provider that a game needs can be installed independently.
- Adding a game or provider must not edit `Re.Cli.App`, `Re.Cli`, `Re.Application` or the kernel.

## Acceptance

- Core `rl` starts with no account provider module and still offers offline accounts.
- Removing `Re.Module.Accounts.Microsoft` does not break offline Minecraft or offline Sunrise.
- Removing `Re.Module.Minecraft` still allows account login and offline Sunrise; online Sunrise
  reports the missing `minecraft:java-session` capability instead of referencing a Minecraft
  plugin id.
- Microsoft and Ely.by both satisfy `minecraft:java-session`; a game cannot tell which provider
  supplied it except through account metadata.
- Selecting a Steam account for Minecraft reports a capability mismatch before launch.
- Selecting a Microsoft account for a Steam-only game reports a mismatch.
- Tokens are absent from product state, command lines, logs, journals and JSON output.
- Existing account ids survive migration; no credential is rewritten.
- The gate includes at least one provider-module composition and one provider-absent composition.

## Non-goals

- Sandboxing or signature verification for account provider modules.
- Hot install/uninstall of providers.
- A shared cloud account store.
- Automatically mapping a provider account to a game account without the game module's
  capability declaration.
