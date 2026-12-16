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

## Ownership and custody

The `rook` release tooling generates the inventory; the existing update-role key custodian
approves the release image that carries it. Namespace enrollment is owned by the `rook-registry`
registry-role custodian; publisher keys remain under the module-role custodian. See the proposed
ownership assignments in [key custody](../key-custody.md#sandbox-plan-ownership-gaps-proposed-not-implemented).

## Consequences

First-party and third-party executable packages share the guest threat model unless a small,
reviewed release member is needed. Any capability that needs host execution must be added to the
protected release image through launcher review; packaging metadata and signing keys never
promote a package to host privilege.
