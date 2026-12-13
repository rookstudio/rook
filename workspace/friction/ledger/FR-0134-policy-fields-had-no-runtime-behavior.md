# FR-0134: Wire and conflict policy fields had no runtime behavior

- **Status:** fixed
- **Severity:** p1
- **Area:** module/extension
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook/tests/Re.Host.Tests/BrokerTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/PromptConflictDemandTests.cs
- **Source:** `rook-core/src/Re.Abi/ExtensionPoints.cs`; `rook/src/Re.Host/PluginHost.cs`; `rook/src/Re.Cli/PromptConflictDemand.cs`

## Symptom

`ExtensionPointPolicy.Wire` was declared and documented but never read. A plugin could publish a
runtime contribution to a point marked `Serializable`, creating a value with no wire
representation after activation. `OnConflict.AskUser` was also declared, but the composition roots
never supplied `IConflictDemand`, so every interactive conflict silently degraded to `Fail` and the
operator could not choose.

## Cause

The policy record grew ahead of a consumer. Wire mode was treated as descriptive metadata, and the
test broker's demand channel was the only implementation of `IConflictDemand`.

## Resolution

`PluginHost.Contribute` now refuses a runtime contribution on a `Serializable` point with a
`Misconfigured` verdict and `wire-runtime` reason code; static `Configure` declarations remain the
only source for such points. Test-only dynamic points declare `InProcessOnly`.

`PromptConflictDemand` implements the demand channel over the active `IPrompt.SelectAsync` and is
passed by both the one-shot CLI host and the daemon generation host. A non-interactive run answers
nothing, so a contested slot yields no candidate rather than choosing on the operator's behalf.

## Prevention

`BrokerTests` pins the `wire-runtime` refusal. `PromptConflictDemandTests` pins interactive choice,
non-interactive silence and out-of-range answers. The extension model and module SDK document the
policy behavior.
