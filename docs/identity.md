# Local identity and the Rook Account boundary

Status: current · Owner: rook · Read next: [accounts.md](accounts.md), [adr/0001-local-first-identity.md](adr/0001-local-first-identity.md)

Rook distinguishes three identities that must not merge in code, storage or language:

| Term | What it is | Where it lives |
|---|---|---|
| **Local identity** | The person using this installation; no credentials or network record | Product seam in `Re.Product` |
| **Game account** | Provider-neutral credential/session (Microsoft, Ely.by, offline, future) | `Re.Accounts` and account-provider modules |
| **Rook ID** | Reserved name for an optional hosted Rook Account | Not implemented or issued |

## Local contract

`Re.Product` declares the local-only seam (`src/Re.Product/LocalIdentityContracts.cs`), outside
`rook-core` and the kernel. It is product data, not kernel identity, the module entry contract or a Rook Account.

- `LocalIdentity` carries opaque stable `Id`, `DisplayName`, `CreatedAt`/`UpdatedAt`.
- `ILocalIdentities` exposes `CurrentAsync`, idempotent `EnsureAsync`, `RenameAsync`.
- One local identity per installation; rename preserves `Id` and `CreatedAt`.
- Display names are non-empty, have no control characters and are at most 64 characters.
- No credentials, tokens, email, account link, avatar fetch or network state.
- Contracts only: no storage service, CLI command, module seed or migration is wired yet.

## Rook Account is optional

**Rook ID** belongs to a future optional Rook Account owning the canonical identifier and linked
sign-in methods (Steam, Google, Discord, passkeys) and devices. External providers are login methods, not the canonical ID.
Linking a local identity to a Rook Account is a separate account-layer operation.

No local path — launch, modules, `rl share`, party, local statistics, accounts or settings — may
require a Rook Account or block on the network. Cloud sync, hosted share directory, friends,
presence or billing must be opt-in modules/services that degrade to local behavior when offline.
Local identity data is never uploaded implicitly; future sync needs explicit opt-in and export/delete.
See [ADR 0001](adr/0001-local-first-identity.md). This stays under pre-release contract versioning.
