Implemented all client-review fixes in the Rook worktree.

## Fixes

1. **P1 eager `Completion` → lazy `WaitAsync` contract**
   - Replaced `OperationHandle<T>` record/eager `Task Completion` with sealed `OperationHandle<T>` (`OperationId`, `AlreadyRunning`, `WaitAsync(CancellationToken)`, `Watch(long, CancellationToken)`).
   - `OperationCoordinator` handles now decode on demand from the completion TCS; creates no eager tasks.
   - `DaemonClient` proxy handles issue zero calls at handle creation; `WaitAsync` issues one `GetOperationOutcomeCall` per invocation, honors cancellation, and is retryable.
   - Adapted `HostGeneration` lease wrapper and all test callers.
   - Added tests starting `DaemonLimits.MaxConcurrentCallsPerConnection + 1` operations without awaiting outcomes, then cancel/answer/query/watch successfully; explicit `WaitAsync` returns outcome; unused handles issue no outcome calls. Added cancellation-then-retry handle test.

2. **P2 watch reconnect backoff/unavailable**
   - `WatchOperationAsync`/`WatchStateAsync` now share one `ReconnectAttempts` loss budget across stream `daemon.connection-closed` and reopen `daemon.unavailable`, with bounded `ReconnectDelay` backoff per loss.
   - Removed manager's internal stream-open retry loop so watch loops own the budget consistently.
   - Added operation/state reopen recovery tests through `FailNextConnects`, plus bounded exhaustion test (~`ConnectAttempts == ReconnectAttempts + 1`).

3. **P2 stream slot leak**
   - `PendingCall` tracks `AttachedStreamId`; `Abandon(correlationId, pending)` now removes/cancels an attached stream when cancellation/timeout races `StreamOpenedReply`.
   - Made `DaemonStreamSlot.Attach` virtual for a deterministic race test that forces cancellation during attachment, verifies server `StreamCancel`, and proves the slot is freed via `MaxStreamsPerConnection = 1`.

4. **P2 cursor epoch reset**
   - `UpdateCursor` resets revision to `evt.Revision` when `DaemonEpoch` changes; `StateStreamSlot.Track` resets overflow tracking the same way.
   - Added multi-reconnect test proving cursor revision resets (10 → 2 → 3) without spurious resync.

5. **P3 outcome decode redaction**
   - `DaemonOperationResultCodec.Failure<T>` now redacts error and diagnostics consistently.
   - Added contract-mismatch and value-mismatch redaction tests.

6. **Client quality**
   - `ReloadReply` and `CatalogChangedEvent` update known catalog generation/digest/trust; state events update known epoch. Added reconnect expectation tests with `RequiresResync == false`.
   - Replaced `IsMutatingCall` hardcode with exhaustive `DaemonCallClassification` switch (default throws on unclassified call types) plus reflection guard over every `DaemonCall` type.
   - Added `ProxyMappingTests` covering all 60 methods on `IApplicationApi` (including watch/outcome methods) with request JSON equality and reply projection assertions, plus coverage guard against inherited interface methods.
   - Windows launcher now redirects `<NUL`; added internal launcher builders/tests for Unix quoting/detach/log dir and Windows `<NUL`/quoting.

## Files / LOC

- Core: `ApplicationApiContracts.cs` 548, `OperationCoordinator.cs` 1734, `HostGeneration.cs` 798.
- Client: `DaemonClient.cs` 1184, `DaemonConnection.cs` 926, `DaemonConnectionManager.cs` 543, `DaemonStreams.cs` 301, `DaemonOperationHandle.cs` 179, `DaemonProcessLauncher.cs` 173, `DaemonOperationResultCodec.cs` 127.
- Tests: new `ProxyMappingTests.cs` 826; updated `OperationHandleAndOutcomeTests.cs` 722, `StreamTests.cs` 742, `HandshakeTests.cs` 462, `ReconnectAndRetryTests.cs` 334, `LauncherAndStatusTests.cs` 357, `ErrorMappingAndGuardTests.cs` 273, `ClientTestHarness.cs` 803. Updated `tests/Re.Application.Tests/Api/**`, `tests/Re.Cli.Tests/LauncherGeneration*.cs`, `tests/Re.Module.Sdk.Tests/PublicApi.Re.Product.txt`.

## Contract / API changes

- Public `OperationHandle<T>` changed from sealed record with eager `Task<OperationOutcome<T>> Completion` to sealed class with lazy `WaitAsync(CancellationToken)` and `Watch(long, CancellationToken)`; public `PublicApi.Re.Product.txt` baseline regenerated.
- No Protocol, server, CLI/workspace/doc, or script files edited by this task.

## Verification (after last edit)

- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj --nologo -v:q` → succeeded, 0 warnings/errors.
- Explicit builds of `Re.Product`, `Re.Application`, `Re.Daemon.Client` (`--no-restore`) → each succeeded, 0 warnings/errors.
- `dotnet test tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj --no-build --nologo` → **134 passed**.
- `dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --nologo` → **464 passed**.
- `dotnet test tests/Re.Module.Sdk.Tests/Re.Module.Sdk.Tests.csproj --nologo --filter "FullyQualifiedName~PublicApiTests|FullyQualifiedName~BundledContractApiTests"` → **14 passed**.
- `dotnet test tests/Re.Cli.Tests/Re.Cli.Tests.csproj --nologo` → **758 passed**.
- `./scripts/check-architecture.sh` → **ARCHITECTURE GREEN**.
- All dotnet commands ran through `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh`.

## Blueprint deviations / remaining items

- `OperationHandle<T>` contract change is the deliberate deviation required by the review to remove eager per-handle outcome calls.
- `HostGeneration.TrackOperation` observes local `handle.WaitAsync(CancellationToken.None)` to release the generation lease on terminal state even if consumers never await the handle; wrapped `WaitAsync(ct)` observes that shared completion. This is local in-memory only; remote handle creation remains fully lazy.
- Windows launcher still uses a `cmd.exe` wrapper for the daemon lifetime (stdin is now `<NUL`); `/dev/null` detachment semantics remain Unix-only.
- Remaining gate/Slice 3 items not in this task's scope: `tests/test-baseline.txt` has no `Re.Daemon.Tests` entry yet; no AOT publish probe; `gate.sh` still runs old Rust daemon tests; host/CLI daemon cutover remains Slice 2/3 work. Residual review risks kept: status/start `RestartRequired` mapping on any connected handshake failure, tombstone retention until late reply/fault, Unix token read-before-connect rotation race, and no periodic client ping.