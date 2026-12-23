# Accounts and provider modules

Status: current · Owner: rook · Read next: [module-sdk.md](module-sdk.md)

Implemented for offline, Microsoft, Ely.by, Hytale and SS14 boundaries. Accounts are provider-
neutral: `AccountProvider -> AccountCapability -> GameModule`. Minecraft asks for
`minecraft:game-session` (any launch provider) or `minecraft:java-session` (official licence proof);
Sunrise asks `minecraft:java-session`; Terraria future `steam:ticket`.

## Domain and capabilities

`Re.Accounts.Account` is durable: `id` (launcher-stable), `provider`, `username`, `profileId`,
optional `profiles` keyed by service, optional `expiryUtc`, `credentialHandle` (opaque vault ref,
never a token), `schemaVersion`. `AccountRepository` persists under `account` and stores explicit
`AccountBinding(consumerId, accountId)`; tokens never enter the database. The vault keeps an
`AccountCredential` JSON bundle (`accessToken`, optional `refreshToken`) behind the handle.

`IAccountProvider` (`Id`, `DisplayName`, `Capabilities`, `LoginAsync`, `RefreshAsync`) owns login and
refresh. `AccountLoginRequest` offers `PresentChallenge` (device code), `Name` (offline hint),
`AskCredentials` and `AskSecret` (one secret after a challenge); the account module owns prompts
(`IPrompt.AskSecretAsync` masks terminal input and supports GUI `secret` frames; never env
credentials). `IAccountRegistrar` (`AddAsync`, `RefreshAsync`, `LogoutAsync`) is the public write
seam; `Re.Module.Accounts` provides it with `IAccountDirectory` and `IAccountSessionBroker`.
`AccountProviderRegistry` is seeded by composition; modules contribute via
`IModuleConfiguration.AddAccountProvider` and the loader applies accepted contributions after load.
`Re.Module.Accounts` contributes `offline`; Microsoft/Ely.by are separate modules
(`accounts.microsoft`, `accounts.elyby`); Hytale's `accounts.hytale` and SS14's `accounts.ss14` are
host-trusted game-package components (`components.json`), not add-ons. Refresh cannot invent a
missing UUID/username, rebind provider profile, or hide a failed deletion of a superseded vault
handle (retried next refresh).

| Capability | Issuer | Consumers |
|---|---|---|
| `minecraft:java-session` | Microsoft/Xbox | Sunrise and Minecraft official licence gate |
| `minecraft:game-session` | Microsoft/Xbox, Ely.by, future | Minecraft launch |
| `hytale:game-session` | `accounts.hytale` | Hytale launch |
| `ss14:session` | `accounts.ss14` | SS14 launch |
| `steam:ticket` | future | future Steam-backed game |

`minecraft:java-session` is the official entitlement proof for downloads and `--offline`.
`minecraft:game-session` is provider-neutral: any provider returning the same named material
contract launches Minecraft; Minecraft never inspects `Account.Provider`. Official downloads remain
separately gated. `IAccountSessionBroker.AcquireAsync(account, capabilities)` selects the first
advertised capability, refreshes expiring credentials and returns an opaque `AccountSession` with a
read-only `ProjectCredential()` bound to that credential (cannot read another account).
`Supports(account, capability)` answers without refresh/read. `AcquireMaterialAsync` asks an
`IAccountSessionProvider` for named values behind an operation-scoped `AccountSessionLease` that
deletes temp vault refs on disposal. Minecraft material: `username`, `uuid`, `user-type` (passed
verbatim), `access-token` (operation-scoped; never metadata/args/logs/JSON). `AccountSessionValue`
defaults `Secret: true`; providers mark `Secret: false` only for safe public metadata; launch
boundary carries the same flag via `AccountSecretMaterial`.

`Re.Application.Launching.AccountLaunchMaterials` binds a lease to one launch. `AccountLaunchMaterialRequest(accountId,
capability, parameters?, placeholders?)` is bounded (16 params, 32 materials, placeholder ≤128 chars
no whitespace/control); every secret material needs a placeholder (`session-material-missing`,
`session-material-unmapped`), non-secret materials need none. `AccountLaunchMaterialLease` exposes
`Materials` (secret `LaunchSecretMaterial` handles), `VisibleValues` (only `Secret:false`, ≤4096,
no control) and `ExpiresUtc`; disposal deletes every derived value even after mapping failure.
`IAccountLaunchWorkflow.LaunchAsync(ApplicationLaunchRequest, AccountLaunchMaterialRequest, ct)`
resolves account, checks capability support, acquires/maps material, launches with placeholder
handles and returns `AccountLaunchResult(Launch, VisibleValues)`; lease disposed after every outcome.
`AccountLaunchWorkflow` is the in-process implementation; composition root/test host provide it.
Guests use host-call proxy `launch.workflow.account-launch` requiring selected/authorized account,
declared manifest capability, broker support and one-shot launch consent; host acquires/injects/
returns only non-secret facts/disposes; direct guest broker material/token calls and raw
`LaunchSecretMaterial` are refused.

Selection is per consumer (`AccountBinding`); resolution order explicit binding, `default`, then
none. An instance may name an explicit account; the game checks the override when requesting
capability. `rl account use NAME --for minecraft` writes only that binding.

## Modules and commands

`src/Re.Accounts/` (records/repository/credentials/providers/broker); optional registry module
`modules/Re.Module.Accounts/` (store/vault/offline/commands); `rook-modules` Microsoft/Ely.by
provider modules; Hytale/SS14 game packages carry `Re.Accounts.Hytale`/`Re.Accounts.SS14` plus
host-trusted component modules. Game modules and providers reference `Re.Accounts`; no game
references a provider; account plugin owns secret scope `re.accounts`. Minecraft consumes directory/
broker with no account commands, credential storage or provider branches; Microsoft/Ely.by implement
`IAccountSessionProvider` for `minecraft:game-session` (Microsoft also `minecraft:java-session`);
Sunrise uses `SunrisePlatformSessions`. Hytale/SS14 use `IAccountLaunchWorkflow`; guest sign-in/
refresh refuse (host-owned registration). Alternate providers are installed modules advertising the
game's capability, plus `ILaunchExtension` where launch args/env/files are needed
([`module-sdk.md`](module-sdk.md#contributions)).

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

Provider availability follows installation. With `accounts` and no online provider, offline works
and online login reports `account.provider-unavailable`. Capability login picks lowest-id installed
provider advertising it; status cells/refusals use that command. `account list` carries installed
online providers in its payload; desktop sign-in card renders one button per provider; no optional
provider name is compiled into the base. `AccountProviders` exposes only `offline`; optional
providers own ids. Account commands are global; Minecraft keeps `--account` as an instance/launch
override checked against a capability. Online login is device-code (long-running, prompt channel);
redirected/automated runs refuse `account.interactive-required` before the first provider request;
offline works headless. Timeout → `account.timeout`; caller cancellation stays cancellation. Refresh
must return the same profile (`identity-mismatch` otherwise); HTTP failures retain status and OAuth
error description.

## Offline identity, acceptance and boundaries

Offline `Account { provider = offline, username = "Steve" }` stores only the name. Each game derives
its own identity: offline is useful where accepted; Minecraft refuses it for downloads/launch
(`--offline` still needs a selected Microsoft account owning the game and derives a v3 UUID from the
name); Sunrise passes `SUNRISE_PLAYER_NAME` only after Microsoft proves the Minecraft licence.

Acceptance: with `accounts` and no online provider, offline works; base without `accounts` has no
account module/commands. Removing Microsoft keeps offline/Ely.by login but Minecraft/Sunrise refuse
downloads and Play without ownership proof. Removing Minecraft still allows login/management;
Sunrise reports capability refusal without referencing Minecraft. Ely.by is refused for online
Sunrise and Minecraft downloads/`--offline` but can launch an installed instance through
`minecraft:game-session`. Selecting Steam for Minecraft reports a capability mismatch before launch.
Tokens never appear in state/args/logs/journals/JSON.

Boundaries: account providers are host-trusted, never guest contributions. Hytale/SS14 providers are
host-trusted game-package components; Microsoft/Ely.by are `rook-modules` add-ons. Guest placement/
grants follow host policy ([`security.md`](security.md)); `accountProvider` is unsupported in guests;
third-party host-backed providers use host-trusted components and run in-process when placed there
or granted unsandboxed. In guests, accounts stay host-side: capability queries and session-file
projection; `AcquireAsync`/`AcquireMaterialAsync`/`ReadAccessTokenAsync` fail so raw tokens never
cross. `IAccountSessionFileProjection.ReserveAsync` reserves a single-use host path;
`MaterializeAsync` derives named material and writes an owner-only private file, returning only path
and lease id; disposal/expiry deletes host-side. Reservations bind account/provider/capability,
expire, validate against authorized guest accounts, and the host session dir is outside guest roots
(overlap refused). Guest selection is capability-scoped: `account.session.selected` authorizes for
the session; preferred consumer id must be owned by the module (`eco:` accepted); `account.select`
refused; launch material needs selected/authorized account + manifest capability; missing selection/
capability/support/bounds/one-shot consent fail closed. In-process providers use the full broker;
guest projection/visible facts are not a general information-flow boundary. Records carry
`profileId` + `profiles` (Minecraft under `profiles["minecraft:java"]`); Microsoft advertises the
Minecraft Java capability, not generic Microsoft identity. Account list/show is plain (no skin
preview); Steam remains future.
