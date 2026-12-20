# ADR 0004 — Protected release inventory and guest-only external packages

Status: accepted · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [Key custody](../key-custody.md), [Asset packages](../asset-packages.md)

## Decision

1. The protected release inventory is embedded in the verified launcher artifact under the
   [update role](../key-custody.md) and is the sole exact-match authority for in-process release
   membership. It binds release id, RID, module id and version, exact descriptor digest, file
   tree, allowed entry, transitive managed and native dependencies, runners and policy versions.
   Both an inventory entry marked for in-process execution and origin in the verified release
   image are required.
2. Release authority cannot be granted by `distribution: bundled`, a directory name, id prefix,
   registry row, module signer, publisher signature, manifest field, profile setting, environment
   override, portable root, cached receipt or copied file. Never derive the inventory from a
   directory scan at startup. Resolve release members from the verified release image and pinned
   runtime only, bind verification to the bytes actually opened, and disable a member if that
   binding cannot be guaranteed. A mismatching or missing entry is refused, including a downgrade
   from host to guest; it never falls through to another package with the same id.
3. Keep the release inventory minimal and review every change like launcher code. Host-owned
   generic workflows (routing, validation, merge, credential exchange, launch and recovery) stay
   in compiled host code with static descriptors. Bundled base features still expose passive
   descriptors and read models and sleep when not invoked; audit every bundled module against
   this rule.
4. External packages are guest-only or passive data-only packages. Asset packages and
   module-owned data use the same bounded data-only inspector and catalog as module packages,
   and mixed package roles are refused. Do not add `kind: library`, generic broker hooks or
   dynamic runtime contributions. A verified release may ship passive data or an ordinary
   publisher guest, but each role is recorded explicitly in the inventory and checked before
   placement.
5. Publishers earn guest execution only through namespace enrollment tied to a pinned trust
   domain and key fingerprint; local development runs unsigned or self-signed guests only in a
   separate disposable profile with fixtures and the same runner, limits and broker. Release
   members are replaced by launcher update and restart; in-process revocation cannot recall
   executed code.
6. Signed first-party optional modules may execute in-process only when a detached,
   independently versioned, update-key-signed `official-addons` snapshot authorizes their exact
   bytes. The snapshot is a strict canonical JSON document for one channel with an explicit
   `rid`, `hostContractVersion` and `kind: rook.official-addons`; every entry declares the exact
   `official-addon` role, id, version, assembly, entry, package digest, canonical descriptor
   digest, sealed file-tree digest/count/bytes, transitive dependency closure pins and minimum host
   API. It is signed over its canonical unsigned body by the existing update-role key
   (`OfficialTrust.UpdatePublicKeyPem` or `RL_UPDATE_TRUST_KEY`, with one previous anchor from
   `RL_UPDATE_PREVIOUS_TRUST_KEY` during a rotation window). Module, registry and enrollment keys
   never authorize this snapshot. Generation and verification run from an explicit package
   allowlist (`Re.ReleaseInventory official-addons build|sign|verify`), never a directory
   auto-discovery.
7. The accepted snapshot and its independent monotonic watermark live in durable profile trust
   state below `trust/official-addons/<channel>/` (snapshot, detached `.sig`/optional `.sig.next`
   and watermark recording channel, generation and canonical digest), separate from revocation
   state and user modules. Acceptance verifies signature, canonical shape, RID/contract, freshness
   and reserved-id overlap before promotion, serializes through a cross-process lock and writes
   the watermark last. Equal-generation conflicting digests, older generations and rollbacks are
   refused; the cached signature is re-verified at every startup/generation. Missing, corrupt,
   expired or unavailable evidence disables only the official add-on branch while the bundled
   composition continues; there is no embedded add-on seed. No cross-document generation floor is
   invented between this snapshot and the revocation format.
8. Admission requires the candidate to sit in the host-owned content-addressed store
   `<user-modules>/.official/store/<treeDigest>/<id>`, match one exact inventory entry, carry a
   valid signature-version-6 package signature whose verified signer matches an official
   enrollment domain (`authority: official`) whose namespace contains the id, pass the existing
   revocation gate, resolve every dependency pin to an admitted release or official add-on entry
   with the exact version/descriptor digest, and match the exact descriptor, file tree, byte
   counts, entry metadata, RID and host API. Plain `<user-modules>/<id>` copies, symlinks/traversal,
   unlisted files, duplicates across roots, revoked or stale evidence and role substitution are
   refused before CLR probing or loading. Discovery, registry rows, manifest distribution, trust
   history and receipts never grant authority; they remain audit and discovery data.
9. Official add-on registry installs require an offer from a signed registry
   (`ModuleRegistry.IsSigned`) and stage/verify the archive digest, package signature, descriptor,
   file tree and exact inventory entry before atomically promoting verified bytes into the
   content-addressed store; local directory/archive installs for an approved add-on id are refused
   because they cannot prove registry provenance. Updates and rollbacks install only an exact
   inventory-approved version, and failed installs/updates leave the previous active pointer and
   bytes intact. Withdrawing an approved version requires publishing a higher-generation signed
   snapshot; it disables admission on the next generation/startup, and already-executed in-process
   code is recalled only by process replacement/restart. Receipts record archive, descriptor,
   tree, inventory generation and signer for audit only.

## Ownership and custody

The `rook` release tooling generates the inventory; the existing update-role key custodian
approves the release image that carries it. The production pipeline is
`rook/scripts/build-official-addons.sh` and `official-addons-inventory.sh`, invoked by
`rook-registry/scripts/release-registry.sh --official-addons` from the registry release workflow
with a protected host release inventory; it publishes `official-addons/<channel>/<rid>/inventory.v1.json`
with `.sig` (and `.sig.next` during rotation) on the `registry` branch for an explicit RID
(`linux-x64` is the default feed; other RIDs use `RL_OFFICIAL_ADDONS_URL`). Namespace enrollment
is owned by the `rook-registry` registry-role custodian; publisher keys remain under the
module-role custodian. Disabled/developer sources such as `registries/dev` are excluded from the
release allowlist. See the proposed ownership assignments in
[key custody](../key-custody.md#sandbox-plan-ownership-gaps-proposed-not-implemented).

## Consequences

First-party and third-party executable packages share the guest threat model unless a small,
reviewed release member is needed. A signed official add-on snapshot is a narrow, update-key
approved positive allowlist for exact first-party optional package bytes; it does not turn an
arbitrary registry package, local directory copy or publisher signature into host authority.
Any capability that needs host execution must be added to the protected release image through
launcher review; packaging metadata and signing keys never promote a package to host privilege.
