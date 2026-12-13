# Compatibility

Status: current · Owner: rook · Read next: [`compatibility-matrix.md`](compatibility-matrix.md)

The launcher and a module agree on a small, explicit contract. Its numbers live in exactly one
place: [`compatibility-matrix.md`](compatibility-matrix.md). That page owns the matrix and the
checked-in manifest gate; this page only routes a question to the owner that answers it.

## Where a question is answered

| Question | Owner |
|---|---|
| Which host API, manifest schema, signature version, execution mode, distribution, platform or trust mode is current? | [`compatibility-matrix.md`](compatibility-matrix.md) |
| How host API changes are versioned and why `minHostApi` is not a negotiation | [`../../rook-core/docs/versioning.md`](../../rook-core/docs/versioning.md) |
| What a manifest field means and which schemas accept it | [`module-schema.md`](module-schema.md) |
| Which games and surfaces are integrated and verified | [`support-matrix.md`](support-matrix.md) |
| Authoring selectors and SDK package line for module writers | [`../../rook-devkit/docs/COMPATIBILITY.md`](../../rook-devkit/docs/COMPATIBILITY.md) |

## Admission in one pass

1. **PE reference.** Before the assembly enters the process, the loader requires its
   `Re.Module.Contracts` reference to name the host contract major. This is read from metadata, not
   from the manifest, and a mismatch is refused as `MODULE_ABI_MISMATCH`.
2. **Assembly stamp.** After load, the `LauncherModuleContractAttribute` value must equal
   `ModuleContract.Version`.
3. **Manifest.** `schemaVersion` must be inside the supported range and `minHostApi` must be at
   most the host contract with only documented kinds, distributions, execution modes and platform
   tokens.

A manifest claim never overrides the PE reference or the stamp. Rebuild against the contract the
launcher ships; do not hand-edit `minHostApi`.

The machine check is [`../scripts/check-compatibility-matrix.sh`](../scripts/check-compatibility-matrix.sh).
It fails on a drift between a source constant, `compatibility-matrix.md` and a checked-in sample
manifest, and it proves that failure with a temporary row and constant mutation before reporting
success.
