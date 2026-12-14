# Local identity and the Rook Account boundary

Status: current · Owner: rook · Read next: [accounts.md](accounts.md), [adr/0001-local-first-identity.md](adr/0001-local-first-identity.md)

Rook distinguishes three identities. They must not be merged in code, storage or language:

| Term | What it is | Where it lives |
|---|---|---|
| **Local identity** | The person using this local launcher installation; no credentials, no network record | Product seam in `Re.Product` |
| **Game account** | A provider-neutral credential and session for a game provider (Microsoft, Ely.by, offline, future providers) | `Re.Accounts` and account-provider modules |
| **Rook ID** | Reserved name for an optional hosted Rook Account in the future | Not implemented or issued yet |

## Local contract

The product assembly `Re.Product` declares the local-only identity seam. It is product data,
not kernel identity, not the module entry contract and not a Rook Account.

- `LocalIdentity` carries an opaque stable `Id`, `DisplayName`, and `CreatedAt`/`UpdatedAt`.
- `ILocalIdentities` exposes `CurrentAsync`, idempotent `EnsureAsync`, and `RenameAsync`.
- One local identity exists per installation. Renaming preserves `Id` and `CreatedAt`.
- Display names are non-empty, contain no control characters, and are at most 64 characters.
- The contract has no credentials, tokens, email, account link, avatar fetch or network state.
- This change adds contracts only: no storage service, CLI command, module seed or migration is
  wired yet.

The seam lives in `src/Re.Product/LocalIdentityContracts.cs`, so it stays in the product layer
outside `rook-core` and the kernel. An implementation will own local persistence and seed
`ILocalIdentities` into the host services. Any module or surface that later reads it still has to
depend on the service explicitly.

## Rook Account is optional

**Rook ID** belongs to a future optional Rook Account, not to the local identity. That service will
own the canonical account identifier and link one or more sign-in methods (for example Steam,
Google, Discord or passkeys) and devices. External providers are only login methods; they are not
the canonical Rook ID. Linking a local identity to a Rook Account is a separate account-layer
operation.

No local path — launch, modules, `rl share`, party, local statistics, accounts or settings — may
require a Rook Account or block on the network. Any future cloud sync, hosted share directory,
friends, presence or billing layer is its own opt-in module or service and degrades to local
behavior when offline or signed out. Local identity data is never uploaded implicitly.

## Privacy and compatibility

Local identity data stays in the installation's product state. Future sync requires an explicit
opt-in and a clear export/delete path. The decision and rejected alternatives are recorded in
[ADR 0001](adr/0001-local-first-identity.md). This remains under normal pre-release contract
versioning: a later service implementation can extend the seam or add Rook Account contracts
without putting identity into `rook-core` or `Re.Kernel.Contracts`.
