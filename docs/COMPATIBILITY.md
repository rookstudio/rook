# Compatibility

Status: current · Owner: rook · Read next: [`compatibility-matrix.md`](compatibility-matrix.md)

The launcher and a module agree on one explicit contract. Current numbers live only in
[`compatibility-matrix.md`](compatibility-matrix.md), which owns the matrix and checked-in manifest gate.

## Where a question is answered

| Question | Owner |
|---|---|
| Current host API, manifest schema, signature version, execution, distribution, platform or trust mode | [`compatibility-matrix.md`](compatibility-matrix.md) |
| Host API versioning; why `minHostApi` is not a negotiation | [`../../rook-core/docs/versioning.md`](../../rook-core/docs/versioning.md) |
| Manifest field meaning and schema acceptance | [`module-schema.md`](module-schema.md) |
| Game and surface coverage | [`support-matrix.md`](support-matrix.md) |
| Authoring selectors and SDK package line | [`../../rook-devkit/docs/COMPATIBILITY.md`](../../rook-devkit/docs/COMPATIBILITY.md) |

## Admission in one pass

1. **PE reference.** Before load, the `Re.Module.Contracts` reference must name the host contract major; mismatch is `MODULE_ABI_MISMATCH`.
2. **Assembly stamp.** `LauncherModuleContractAttribute` must equal `ModuleContract.Version`.
3. **Manifest.** `schemaVersion` must be in range and `minHostApi` at most the host contract, with only documented kinds, distributions, execution modes and platform tokens.

A manifest claim never overrides the PE reference or stamp. Rebuild against the shipped contract; do not hand-edit `minHostApi`.
[`../scripts/check-compatibility-matrix.sh`](../scripts/check-compatibility-matrix.sh) fails on drift among source constants, the matrix and checked-in manifests.
