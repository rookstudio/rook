# ADR 0004 — Protected release inventory and guest-only external packages

Status: accepted · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [Key custody](../key-custody.md), [Asset packages](../asset-packages.md)

## Decision

1. The protected release inventory is embedded in the verified launcher artifact under the
   [update role](../key-custody.md) and is the sole exact-match authority for in-process release
   membership. It binds release id, RID, module id/version, exact descriptor digest, file tree,
   allowed entry, transitive managed/native dependencies, runners and policy versions. Both an
   in-process-marked entry and origin in the verified release image are required.
2. Release authority cannot be granted by `distribution: bundled`, directory name, id prefix,
   registry row, module signer, publisher signature, manifest field, profile setting, environment
   override, portable root, cached receipt or copied file. Never derive the inventory from a
   directory scan at startup; resolve members from the verified release image/pinned runtime and
   bind verification to bytes actually opened; disable if binding cannot be guaranteed. A
   mismatching/missing entry is refused (including host→guest downgrade) and never falls through
   to another package with the same id.
3. Keep the inventory minimal and review changes like launcher code. Host generic workflows
   (routing, validation, merge, credential exchange, launch, recovery) stay compiled host code with
   static descriptors. Bundled base features still expose passive descriptors/read models and sleep
   when not invoked; audit every bundled module against this.
4. External packages are guest-only or passive data-only. Assets/module-owned data share the
   bounded data-only inspector/catalog; mixed roles refused. No `kind: library`, generic broker
   hooks or dynamic runtime contributions. A release may ship passive data or an ordinary publisher
   guest; each role is recorded explicitly and checked before placement.
5. Publishers earn guest execution only through namespace enrollment tied to a pinned trust domain
   and key fingerprint; local development runs unsigned/self-signed guests only in a separate
   disposable profile with fixtures and the same runner/limits/broker. Release members are replaced
   by launcher update+restart; in-process revocation cannot recall executed code.
6. Signed first-party optional modules may run in-process only when a detached, independently
   versioned, update-key-signed `official-addons` snapshot authorizes exact bytes. Strict canonical
   JSON for one channel with `rid`, `hostContractVersion`, `kind: rook.official-addons`; each entry
   declares exact `official-addon` role, id/version, assembly/entry, package digest, canonical
   descriptor digest, sealed file-tree digest/count/bytes, dependency closure pins and min host API.
   Signed by the update-role key (`OfficialTrust.UpdatePublicKeyPem`/`RL_UPDATE_TRUST_KEY`, one
   previous anchor during rotation); module/registry/enrollment keys never authorize it. Built and
   verified from an explicit allowlist (`Re.ReleaseInventory official-addons build|sign|verify`),
   never directory auto-discovery.
7. Accepted snapshot + independent monotonic watermark live under
   `trust/official-addons/<channel>/` (snapshot, detached `.sig`/optional `.sig.next`, watermark with
   channel/generation/canonical digest), separate from revocation state and user modules. Acceptance
   verifies signature, canonical shape, RID/contract, freshness and reserved-id overlap before
   promotion, serializes through a cross-process lock and writes watermark last. Equal-generation
   conflicting digests, older generations and rollbacks are refused; cached signature reverifies at
   every startup/generation. Missing/corrupt/expired/unavailable evidence disables only the add-on
   branch; no embedded seed; no cross-document generation floor with revocation.
8. Admission requires the candidate in `<user-modules>/.official/store/<treeDigest>/<id>`, matching
   one exact inventory entry, a valid v6 package signature whose verified signer matches an official
   enrollment domain (`authority: official`) whose namespace contains the id, passing revocation,
   resolving every dependency pin to an admitted release/add-on with exact version/descriptor digest,
   and matching descriptor/file tree/byte counts/entry metadata/RID/host API. Plain
   `<user-modules>/<id>` copies, symlinks/traversal, unlisted files, duplicates across roots,
   revoked/stale evidence and role substitution are refused before CLR probing/loading. Discovery,
   registry rows, manifest distribution, trust history and receipts are audit/discovery only.
9. Official add-on registry installs need a signed registry offer and stage/verify archive digest,
   package signature, descriptor, file tree and exact inventory entry before atomically promoting
   verified bytes into the content-addressed store; local installs of an approved add-on id are
   refused (no registry provenance). Updates/rollbacks install only an exact inventory-approved
   version; failed installs/updates leave the previous pointer/bytes intact. Withdrawal requires a
   higher-generation signed snapshot; admission disables on next generation/startup and
   already-executed in-process code is recalled only by process replacement. Receipts record
   archive/descriptor/tree/inventory generation/signer for audit only.

## Ownership and custody

`rook` release tooling generates the inventory; update-role custodian approves the release image.
Pipeline: `rook/scripts/build-official-addons.sh` and `official-addons-inventory.sh`, invoked by
`rook-registry/scripts/release-registry.sh --official-addons` with a protected host release
inventory; publishes `official-addons/<channel>/<rid>/inventory.v1.json` with `.sig` (and `.sig.next`
during rotation) on the `registry` branch (`linux-x64` default feed; other RIDs use
`RL_OFFICIAL_ADDONS_URL`). Namespace enrollment belongs to the registry-role custodian; publisher
keys stay under module-role custody. Disabled/developer sources (`registries/dev`) are excluded
from the allowlist. See [key custody ownership gaps](../key-custody.md#sandbox-plan-ownership-gaps-proposed-not-implemented).

## Consequences

First-party and third-party executable packages share the guest threat model unless a small
reviewed release member is needed. The signed official-add-on snapshot is a narrow update-key
positive allowlist for exact first-party optional bytes; it does not turn an arbitrary package,
local copy or publisher signature into host authority. A capability needing host execution must be
added to the protected release image through launcher review; packaging metadata/signing keys never
promote host privilege.
