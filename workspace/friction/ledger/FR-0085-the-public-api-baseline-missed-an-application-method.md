# FR-0085: The public API baseline missed an application method

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/contracts
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/BundledContractApiTests.cs
- **Commit:** rook@2da8caf
- **Source:** `rook/tests/Re.Module.Sdk.Tests/PublicApi.Re.Application.txt`; `rook/src/Re.Application/PlayStatsService.cs`

## Symptom

`BundledContractApiTests.BundledContractSurfaceMatchesBaseline` failed for `Re.Application` after
`PlayStatsService.RunningForAsync` was added. The approved baseline did not list the new public
method, so the SDK package's shipped surface and its approval file disagreed.

## Cause

The method was part of the instance activity work and compiled and tested normally. The approval
baseline is a separate artifact under `tests/Re.Module.Sdk.Tests`; the change did not regenerate it.
The SDK gate caught the omission only when it compared the loaded assembly against the baseline.

## Resolution

Commit `2da8caf` regenerated `PublicApi.Re.Application.txt` from the built assembly. The method is
now part of the recorded, reviewed surface. No baseline was hand-edited.

## Prevention

`BundledContractApiTests` keeps every SDK-packaged assembly under an approval baseline and runs in
the SDK gate. Regeneration stays deliberate through `RL_UPDATE_SDK_API_BASELINE=1`; normal gate
runs must not set it. A public addition or removal without a regenerated baseline fails before the
package is published.
