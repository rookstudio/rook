# ADR 0001 — Local identity is product data; Rook ID is reserved for an optional account

Date: 2026-12-14
Status: accepted
Scope: product identity seam in `Re.Product`

## Context

Rook is local-first: games, modules, sharing codes, local play statistics and party invites all
work without an account or a network service. Extensibility and future social features still need
one stable answer to "who is using this installation" — for share authorship, play attribution,
local contacts, and later an optional account.

Identity is not a kernel concern. The kernel, `rook-core` contracts and the module host must stay
game- and product-neutral; they must never carry a user profile, a login, a game account or an
account backend. Identity belongs in the product layer, where other product seams already live.

## Decision

1. **A local identity is product data.** This change introduces `LocalIdentity` and
   `ILocalIdentities` in the product assembly `Re.Product` (not in `rook-core`, `Re.Abi`,
   `Re.Kernel.Contracts` or the module entry contract). A local identity has a stable opaque `Id`, a display name
   and creation/update timestamps. It carries no credentials, email, tokens, avatar fetch or
   network state. The ID is generated once by the implementing service and never derived from
   the display name or a game account.
2. **One local identity per installation.** The contract exposes the current identity and
   idempotent ensure/rename operations. Multiple personas, cross-device identity and storage
   partitioning are not part of this decision.
3. **Naming is deliberate.** The local object is **local identity**. **Rook ID** is reserved for a
   future optional Rook Account and is not issued, stored or modeled by this contract. **Game
   accounts** remain the existing provider-neutral records in `Re.Accounts` (Microsoft, Ely.by,
   offline and future providers); a game account is never the launcher user's local identity.
4. **Rook Account is an optional future layer, not a core dependency.** When it exists, its
   service will own the canonical **Rook ID** and link one or more sign-in methods (for example
   Steam, Google, Discord or passkeys) plus devices. External providers are only login methods;
   a user must be able to link several to one Rook ID. The account layer may link a local identity
   to a Rook ID, but it must not make local features require the account or change the local
   identity contract's offline guarantees.
5. **Everything local works without an account.** The local identity is never uploaded
   automatically, and no command, launch, module, share, party or local-statistics path may block
   on a server because identity exists. Cloud sync, hosted shares, friends, presence and billing
   are separate opt-in products that degrade to local behavior when offline or signed out.
6. **This change adds contracts only.** It explores no server, OAuth flow, storage implementation,
   CLI command, seed service or schema migration. A later change implements storage and seeds
   `ILocalIdentities`; any module that consumes the service must still declare its own dependency
   and minimum host API at that time.

## Rejected alternatives

**Put identity in `Re.Kernel.Contracts` or `rook-core`.** Rejected because identity is product
data with no kernel effect; the core must stay game- and user-neutral.

**Make a hosted Rook Account the primary identity now.** Rejected because there are no users yet,
and a mandatory server would break offline use, privacy expectations and the local-first product.

**Treat a game account or OAuth provider as the launcher identity.** Rejected because game
providers are per-capability credentials, OAuth providers can be lost or changed, and one person
may link several of them to one future Rook ID.

**Call the local object a Rook ID.** Rejected to keep the future account identity unambiguous and
avoid implying portability or a server record that does not exist.

## Consequences

* Product surfaces and modules can bind to one stable local identity through a small seam without
  knowing about authentication, game accounts or a backend.
* The kernel and core contract packages stay untouched by user identity and account policy.
* No behavior changes for current users: no CLI surface or persisted profile is created yet.
* `Re.Product` exports two new product types; its public API baseline records the decision. The
  kernel, `Re.Module.Contracts` entry contract and `ModuleContract.Version` are unchanged.
