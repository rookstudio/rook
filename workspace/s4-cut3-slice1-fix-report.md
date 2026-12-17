## Status: all required fixes implemented for Cut 3 Slice 1 (no commits)

### Changes in `src/Re.Daemon.Protocol/**`

- **P2 shared-parent chmod — fixed**
  - `DaemonEndpointStore.cs` (`DaemonProtocolFiles.EnsurePrivateDirectory`): no longer chmods pre-existing directories. It validates the nearest existing ancestor / target directory (rejects group/other permission bits, non-writable-owner modes, and paths not accessible to the current user via libc `access(2)`), creates missing path segments one by one with mode `0700`, and only then tightens directories it created itself. Refuses shared parents with a clear `UnauthorizedAccessException` without mutation. `DaemonLockFile.TryAcquire` returns this clear refusal through its existing error path.
  - `DaemonLockFile.cs` needed no direct change; it delegates to `EnsurePrivateDirectory`.
- **P2 terminal outcome envelope headroom — fixed**
  - `DaemonLimits.cs`: added `MaxOutcomeEnvelopeBytes = 64 KiB` and `MaxOperationOutcomeReplyBytes = MaxCallFrameBytes + MaxOutcomeEnvelopeBytes` (`1 MiB + 64 KiB`). `MaxTerminalResultBytes` stays `1 MiB` matching Product's `OperationResultContracts.MaxTerminalResultBytes`; comments document the alignment and that outcome replies have a separate bounded ceiling while ordinary calls/replies stay `1 MiB` and control frames `64 KiB`.
  - `DaemonFrameCodec.cs`: Reply header coarse bound uses the outcome ceiling; write path chooses effective limit (control 64 KiB / outcome 1 MiB+64 KiB / ordinary reply 1 MiB / kind bound) before writing any bytes; read path tightens ordinary replies to 1 MiB post-decode and keeps control tightening. Writer XML docs now explicitly state the trusted-payload boundary, full serialization before bounding, no header bytes on refusal, and one-writer-per-stream requirement.
- **P3 required DTO members — fixed**
  - `DaemonProtocolJsonContext.cs`: enabled `RespectNullableAnnotations = true` (source-generated, AOT-safe) so explicit `null` for non-nullable members becomes `daemon.frame-malformed`.
  - Added `[property: JsonRequired]` to all non-nullable protocol DTO members: `DaemonCalls.cs`, `DaemonReplies.cs`, `DaemonControl.cs`, `DaemonHandshake.cs`, `DaemonEvents.cs`, `DaemonStreamControl.cs`, `OperationResultValue.cs`, `DaemonEndpointRecord.cs`. Intentionally optional: nullable fields, `HelloRequest` additive defaults, `DaemonEndpointRecord.WireVersion` (legacy records read as 0), and nullable pid identity fields.
  - `DaemonFrameCodec.cs`: post-decode validation for direct `ApiError` frames, `StreamError.Error`, and `OperationOutcomeReply.Error` so missing `code`/`message` on the reused Product `ApiError` returns `daemon.frame-malformed`.
- **Duplicate discriminator / required validation**
  - `DaemonFrameCodec.cs` `ValidateBodyShape` now rejects duplicate `"type"` properties at any object depth (not ordinary duplicate properties; existing last-wins test remains green).

### Tests in `tests/Re.Daemon.Tests/**`

- `MalformedFrameTests.cs`: missing/null required fields across call/reply/event/stream-control/error/ping/pong/hello, nested `StringValue`/`ApiError` required fields, duplicate `type` discriminators top-level and nested, wrong JSON field value types, and undefined numeric enum behavior (raw value preserved; flags future bits preserved).
- `EndpointPrimitivesTests.cs`: temp dirs created `0700`; added multi-level private creation test, shared/insecure parent refusal with no mode mutation or files created, socket-override layout under shared parent test, malformed/null endpoint/pid field tests; removed assertion that pinned chmodding a pre-existing temp directory.
- `FramingResilienceTests.cs` (new): deterministic seeded mutation fuzz (valid-frame mutations + random structured frames) asserting only typed `DaemonProtocolException` outcomes/valid decodes; exact-boundary writer tests for Event (8 MiB), control Error and control Reply (64 KiB), ordinary Reply (1 MiB), read-side oversized ordinary Reply refusal; near-bound Product-valid 1 MiB terminal result in `OperationOutcomeReply` roundtrip (crosses 1 MiB reply limit successfully) and over-bound outcome refusal.
- `DtoRoundTripTests.cs`: cross-context equivalence now covers every explicitly registered reused Product root (115 roots parsed from both context source files, recursively sampled from protocol test data plus explicit missing samples) rather than 3 roots.
- `HandshakeAndCodesTests.cs`: updated limit assertions for the outcome-reply ceiling.

### Verification (exact commands)

```
MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build src/Re.Daemon.Protocol/Re.Daemon.Protocol.csproj --nologo -v:minimal
```
Result: `Build succeeded. 0 Warning(s), 0 Error(s)`.

```
MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj --nologo -v:minimal
```
Result: `Passed! - Failed: 0, Passed: 48, Skipped: 0, Total: 48`.

### Files / LOC (current file totals; protocol/test dirs are untracked in git)

Source: `DaemonFrameCodec.cs` 487, `DaemonEndpointStore.cs` 316, `DaemonCalls.cs` 319, `DaemonProtocolJsonContext.cs` 274, `DaemonReplies.cs` 173, `DaemonHandshake.cs` 134, `DaemonLimits.cs` 92, `OperationResultValue.cs` 90, `DaemonControl.cs` 72, `DaemonStreamControl.cs` 22, `DaemonEndpointRecord.cs` 19, `DaemonEvents.cs` 18.
Tests: `MalformedFrameTests.cs` 710, `FramingResilienceTests.cs` 423 (new), `DtoRoundTripTests.cs` 458, `EndpointPrimitivesTests.cs` 362, `HandshakeAndCodesTests.cs` 205.

### Deferred / residual risks

- Did not add Product error codes (`ApiErrorCodes.DaemonBusy`/`ModuleContractMismatch`) or the `tools/Re.Daemon.AotProbe` gate/baseline; these remain Slice 2/3/Slice 4 prerequisites owned outside this scope.
- Missing non-nullable members *inside* reused Product records (e.g. a decoded `QueryTargetsCall.Query` object with missing Product fields) still default at Product's serializer level because Product records cannot be edited here; direct wrapper members are required and `ApiError` code/message is validated on protocol surfaces. Full nested Product enforcement needs Product-side `[JsonRequired]` or a shared validator.
- Existing-directory ownership validation uses private-mode checks plus `access(2)` (BCL exposes no Unix uid API); it effectively rejects other-user/non-private parents for non-root processes.
- Undefined numeric enum values are deliberately passed through as raw values (forward-compatible; string enum values/wrong types are rejected).
- Pre-existing Slice 2 obligations remain: delete-if-owned read-then-delete TOCTOU requires holding the startup lock, two-write framing requires one writer per connection, Windows `File.Replace`/ACL branches and AOT/macOS `libc` probing remain unverified, and fsync durability is not provided.