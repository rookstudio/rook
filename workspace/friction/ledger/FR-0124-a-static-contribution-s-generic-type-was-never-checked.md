# FR-0124: A static contribution's generic type was never checked

- **Status:** fixed
- **Severity:** p1
- **Area:** module/broker
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook/tests/Re.Host.Tests/ExtensionPointTypeTests.cs
- **Source:** `rook/src/Re.Host/PluginBuilder.cs`; `rook/src/Re.Host/PluginHost.cs`; `rook/src/Re.Host/Internal.cs`

## Symptom

A plugin could call `Contribute<T>` with a type that did not match the declared
`DefineExtensionPoint<T>` contract. The host accepted the declaration and only failed later while
boxing the value during reconciliation, after the activating plugin had already committed. A
wrong type could therefore roll back an otherwise healthy plugin and wipe the point's resolved
entries for the rest of the pass.

## Cause

`PluginBuilder.StaticContributions` stored only the value/factory and metadata; the generic
`TContribution` was erased. Reconciliation used the point's declared type to cast, so a mismatch
was discovered at the wrong layer and through an exception rather than a verdict.

## Resolution

Each static contribution now records its declared `Type`. The broker compares it with the point's
contribution type before enqueueing it, records a `Misconfigured` verdict with reason code
`type-mismatch`, and leaves the plugin active. The verdict is stored as a static point verdict and
replayed after each reconciliation instead of being cleared with the point's diagnostics.

## Prevention

`ExtensionPointTypeTests` contributes an `IBar` to an `IFoo` point and asserts that the valid
contribution remains visible, the plugin stays active and the wrong declaration is diagnosed. The
test also pins the `Many` point's honored contribution when another candidate is denied by trust.
