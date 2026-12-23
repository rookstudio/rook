# ADR 0001 — Local identity is product data; Rook ID is reserved for an optional account

Status: accepted · Owner: rook · Read next: [identity.md](../identity.md)

## Context

Rook is local-first: games, modules, sharing codes, stats and party invites work without an account.
Future social features still need a stable answer to "who is using this installation" (share
authorship, play attribution, contacts, later an optional account). Identity is not a kernel
concern; core and module host must stay user-neutral.

## Decision

1. **Local identity is product data.** `LocalIdentity`/`ILocalIdentities` live in `Re.Product`, not `rook-core`, `Re.Abi`, `Re.Kernel.Contracts` or the module entry contract. Stable opaque `Id`, display name, timestamps; no credentials, email, tokens, avatar fetch or network state. ID is generated once, never derived from name or game account.
2. **One local identity per installation.** Current/ensure/rename only; no multiple personas, cross-device identity or storage partitioning.
3. **Naming is deliberate.** Local object = **local identity**. **Rook ID** is reserved for a future optional Rook Account (not issued/stored here). **Game accounts** stay in `Re.Accounts`; a game account is never the launcher user's identity.
4. **Rook Account is optional, not a dependency.** It would own canonical Rook ID, link sign-in methods (Steam/Google/Discord/passkeys) and devices, and may link local identity without making local features require it or weakening offline guarantees.
5. **Everything local works without an account.** Local identity is never uploaded implicitly; no command, launch, module, share, party or stats path blocks on a server. Cloud sync/shares/friends/presence/billing are opt-in and degrade offline.
6. **Contracts only.** No server, OAuth flow, storage, CLI, seed or migration; later storage change seeds `ILocalIdentities` and consumers declare their own dependency.

## Rejected alternatives

- Identity in `Re.Kernel.Contracts`/`rook-core`: product data with no kernel effect; core must stay user-neutral.
- Hosted Rook Account as primary: no users yet; mandatory server breaks offline/privacy.
- Game account or OAuth provider as launcher identity: per-capability credentials, losable/changed, multiple must link to one future Rook ID.
- Calling the local object Rook ID: implies portability/server record that does not exist.

## Consequences

Surfaces/modules bind to one stable local identity without auth/backend knowledge; kernel and core
stay untouched; no behavior/CLI/persisted profile changes yet. `Re.Product` adds two types recorded
in its API baseline; `ModuleContract.Version` and kernel are unchanged.
