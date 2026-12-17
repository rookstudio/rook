Implemented **Cut 3 Slice 1 (Protocol assembly + protocol tests)** in `/home/hoshi/Projects/_NEW_NEW_NEW_/dev/_rookstudio/rook`. No commits; only new `src/Re.Daemon.Protocol/**`, new `tests/Re.Daemon.Tests/**`, and two `rook.slnx` entries were touched.

## What landed

- **`src/Re.Daemon.Protocol/`** (17 `.cs` + csproj, 2,269 lines incl. csproj):
  - `DaemonWire`, `DaemonLimits`, `DaemonFrameHeader`: 16-byte little-endian header (`RKD1` magic, wire version 1, closed 8-value frame kind, flags/reserved zero, correlation/stream id, payload length), per-kind payload ceilings.
  - `DaemonFrameCodec`: binary header + single UTF-8 JSON object body, strict validation before body allocation (pooled header/body buffers), clean EOF handling, malformed/truncated/oversize/trailing/unknown-kind/unknown-flag/correlation diagnostics via `DaemonProtocolException` (`ApiError` + bounded redacted details). No checksum (per blueprint); no reflection serializer paths; control calls/replies enforce the 64 KiB limit after discriminator decoding.
  - Complete typed unions: **60 API calls + 5 control calls** (`DaemonCall`), **37 replies**, **17 `OperationResultValue`** members whose discriminators match `OperationResultContracts` id suffixes, operation/state stream events, stream controls, handshake, status snapshot, ping/pong, endpoint/pid records. No argv/`RunCommand`/`StartCommand`/stringified payload/`JsonElement`.
  - `DaemonProtocolJsonContext`: source-generated camelCase/ignore-null metadata with all protocol DTOs and reused Product roots.
  - `DaemonHandshake` capabilities/version/catalog-expectation helpers and `DaemonErrorCodes` (blueprint literals + `module.contract-mismatch` defined in Protocol to avoid Product edits).
  - Endpoint primitives: `DaemonEndpointStore` (atomic private token/endpoint write, read/delete-if-owned, legacy endpoint record without `wireVersion` reads as 0 for skew probing), `DaemonPidFile` (`startedAtUnixMs`/uid identity match, verified SIGTERM/SIGKILL/Process.Kill), `DaemonLockFile` (`FileShare.None` startup lease). Paths are supplied by callers; no env resolution duplication of `DaemonEndpointPaths`.
  - `<IsAotCompatible>true</IsAotCompatible>`, `InternalsVisibleTo` for `Re.Daemon`, `Re.Daemon.Client`, `Re.Daemon.Tests`, only `Re.Product` project reference, no packages.

- **`tests/Re.Daemon.Tests/`** (7 files incl. csproj, 2,017 lines):
  - `Protocol/FrameCodecTests.cs`: golden 16-byte header, exact golden call body JSON, every frame-kind dispatch, clean EOF, header/body reader parity.
  - `Protocol/DtoRoundTripTests.cs`: all 65 calls, 37 replies, 17 result values, stream events/controls, handshake/status/private/ping records (canonical JSON equality); cross-context JSON-shape equivalence with `ApplicationApiJsonContext`; null/ignore-null/default checks; duplicate/unknown/defaulted properties.
  - `Protocol/MalformedFrameTests.cs`: 1–15 byte truncated headers/bodies, 64 KiB/1 MiB/8 MiB boundaries + `uint.MaxValue`, rejection before body read, control post-decode limit, trailing tokens/bytes/whitespace, BOM/non-object/null/unknown discriminator/wrong kind, flags/reserved/version/magic/kind/correlation matrix, wrong payload types.
  - `Protocol/EndpointPrimitivesTests.cs`: endpoint/token roundtrip + permissions, legacy/skew records, atomic delete-if-owned, pid identity/reuse/stale start safety, startup lock contention.
  - `Protocol/HandshakeAndCodesTests.cs`: capability bit values/subset rules, minor negotiation, catalog mismatch resync signal, exact error-code literals/uniqueness, limit constants.
  - `Protocol/AotGuardTests.cs`: source scan for `JsonElement`, reflection `JsonSerializer` overloads/options, `*Json` properties, argv/old daemon names, project reference/AOT settings, source-gen context assertions.

- **`rook.slnx`** entries added under `/Launcher/` and `/Tests/`.

## Verification (after last edit)

All invariant commands used `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh`:

- `dotnet build src/Re.Daemon.Protocol/Re.Daemon.Protocol.csproj --nologo -v:minimal` — **Build succeeded, 0 warnings, 0 errors**.
- `dotnet test tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj --nologo -v:minimal` — **39 passed, 0 failed**.
- `dotnet test tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj --nologo -v:minimal --no-build --filter "FullyQualifiedName~AotGuardTests"` — **3 passed, 0 failed**.
- `dotnet sln rook.slnx list` — includes `src/Re.Daemon.Protocol/Re.Daemon.Protocol.csproj` and `tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj`.

## Deferred prerequisites / handoff notes

- **Product API additions still needed for Slice 2/3:** `ApiErrorCodes.DaemonBusy = "daemon.busy"` and `ApiErrorCodes.ModuleContractMismatch = "module.contract-mismatch"` plus deliberate `PublicApi.Re.Product.txt` update. Protocol exposes `DaemonErrorCodes.Busy` and `DaemonErrorCodes.ModuleContractMismatch` with the same literals so Slice 1 compiles without Product edits; consolidate when Product lands.
- **`Re.Platform.Local/ProductPaths.cs`:** `DaemonEndpointInfo`/`DaemonToken`/`DaemonLock` alignment with `DaemonEndpointPaths` (XDG/portable-root drift) remains unmodified; Protocol consumes caller-supplied paths only.
- **Core/host alignment:** Protocol advertises `MaxEventHistory=512`, `MaxRetainedOperations=256`, log/result bounds per blueprint; `LauncherRuntime` core construction and `OperationCoordinator`/`OperationResultContracts` bounds, non-generic outcome record accessor, and host `"daemon.busy"` literal migration remain Slice 2/3 work.
- **AOT probe/gate:** `tools/Re.Daemon.AotProbe` publish probe was not added (outside Slice 1 ownership); `IsAotCompatible` build + AOT analyzers are clean, source guard passes.
- **Gate/test baseline:** adding `Re.Daemon.Tests` to `gate.sh` test list and regenerating `tests/test-baseline.txt` deferred to Slice 4/owner (scripts untouched).
- **Server/client/CLI/old-stack cutover** was not started (Slice 2/3).

## Residual risks

- Full NativeAOT publish was not exercised; defer to the probe gate (especially `libc` P/Invoke in `DaemonPidFile` and source-gen metadata).
- Pre-S4 Windows endpoint records now read with `wireVersion=0` so Slice 2 can probe/refuse `daemon.restart-required`; Slice 2 must not delete a live pre-typed daemon during stale-endpoint cleanup.
- Duplicate JSON properties follow System.Text.Json last-wins (tested for non-discriminator keys); duplicate `type` keys are not explicitly rejected.
- `WriteFrameAsync` serializes before checking size (trusted local callers only); read-side bounds are enforced before allocation.
- Endpoint/pid file durability relies on temp + `File.Move`/`File.Replace` (no `fsync` guarantee tested).