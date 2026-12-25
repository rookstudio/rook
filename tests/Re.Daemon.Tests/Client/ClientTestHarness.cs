using System.Collections.Concurrent;
using System.Threading.Channels;
using Re.Accounts;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

/// <summary>Deterministic in-memory duplex stream pair. One side writes into the other side's
/// read channel; closing either side completes both directions so reader loops observe EOF.</summary>
internal sealed class DuplexPipePair
{
    private readonly Channel<byte[]> _clientToServer = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Channel<byte[]> _serverToClient = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private EndpointStream? _client;
    private EndpointStream? _server;
    private int _closed;

    internal Stream ClientStream => _client ??= new EndpointStream(
        _serverToClient, _clientToServer, Close);

    internal Stream ServerStream => _server ??= new EndpointStream(
        _clientToServer, _serverToClient, Close);

    internal void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        _clientToServer.Writer.TryComplete();
        _serverToClient.Writer.TryComplete();
    }

    private sealed class EndpointStream : Stream
    {
        private readonly Channel<byte[]> _read;
        private readonly Channel<byte[]> _write;
        private readonly Action _onDispose;
        private byte[]? _current;
        private int _offset;
        private int _disposed;

        internal EndpointStream(
            Channel<byte[]> read, Channel<byte[]> write, Action onDispose)
        {
            _read = read;
            _write = write;
            _onDispose = onDispose;
        }

        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public override void Flush()
        {
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
                return 0;
            while (true)
            {
                if (_current is not null && _offset < _current.Length)
                {
                    var count = Math.Min(buffer.Length, _current.Length - _offset);
                    _current.AsSpan(_offset, count).CopyTo(buffer.Span);
                    _offset += count;
                    if (_offset == _current.Length)
                    {
                        _current = null;
                        _offset = 0;
                    }
                    return count;
                }
                if (!await _read.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                    return 0;
                if (_read.Reader.TryRead(out var chunk))
                {
                    _current = chunk;
                    _offset = 0;
                }
            }
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_write.Writer.TryWrite(buffer.ToArray()))
                throw new IOException("The in-memory connection is closed.");
            return ValueTask.CompletedTask;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
                _onDispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class TestDaemon : IDaemonTransport, IAsyncDisposable
{
    internal const string TestToken =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly ConcurrentQueue<DaemonCall> _calls = new();
    private readonly ConcurrentQueue<HelloRequest> _hellos = new();
    private readonly object _gate = new();
    private readonly List<TestDaemonConnection> _connections = new();
    private int _connectCount;
    private int _connectAttempts;
    private int _failNextConnects;
    private int _nextStreamId = 100;
    private int _nextConnectionId;
    private volatile bool _accepting = true;

    internal TestDaemon()
    {
        Paths = CreatePaths();
    }

    internal DaemonEndpointPathInfo Paths { get; }

    internal string Token { get; set; } = TestToken;

    internal string? ExpectedToken { get; set; }

    internal string Epoch { get; set; } = "epoch-1";

    internal string CatalogGeneration { get; set; } = "catalog-1";

    internal string CatalogDigest { get; set; } = "digest-1";

    internal string TrustMode { get; set; } = "permissive";

    internal long StateRevision { get; set; } = 1;

    internal string DaemonVersion { get; set; } = "daemon-test";

    internal int Pid { get; set; } = 4242;

    internal string ModuleContractVersion { get; set; } = "4";

    internal int WireVersion { get; set; } = DaemonWire.WireVersion;

    internal int ApiMajor { get; set; } = ApplicationApiVersion.Major;

    internal int ApiMinor { get; set; } = ApplicationApiVersion.Minor;

    internal int? NegotiatedApiMinor { get; set; }

    internal DaemonCapabilities Capabilities { get; set; } =
        DaemonCapabilities.Queries
        | DaemonCapabilities.Plans
        | DaemonCapabilities.Operations
        | DaemonCapabilities.Prompts
        | DaemonCapabilities.Cancel
        | DaemonCapabilities.StateWatch
        | DaemonCapabilities.OperationWatch
        | DaemonCapabilities.DaemonControl
        | DaemonCapabilities.Reload
        | DaemonCapabilities.Drain
        | DaemonCapabilities.Diagnostics
        | DaemonCapabilities.Surfaces
        | DaemonCapabilities.SurfaceInstall
        | DaemonCapabilities.SurfaceRemove
        | DaemonCapabilities.SurfaceForm
        | DaemonCapabilities.SurfaceExchange;

    internal int MaxInFlightCalls { get; set; } = DaemonLimits.MaxConcurrentCallsPerConnection;

    internal int MaxStreamsPerConnection { get; set; } = DaemonLimits.MaxStreamsPerConnection;

    internal bool Draining { get; set; }

    internal Func<HelloRequest, HelloResponse>? HelloResponseFactory { get; set; }

    internal Func<TestDaemonConnection, HelloRequest, CancellationToken, Task>? HelloInterceptor
    {
        get;
        set;
    }

    internal Func<TestDaemonConnection, DaemonCall, uint, CancellationToken, Task>? CallHandler
    {
        get;
        set;
    }

    internal int ConnectCount => Volatile.Read(ref _connectCount);

    internal int ConnectAttempts => Volatile.Read(ref _connectAttempts);

    // Simulates a daemon restart window: that many transport connects are refused with an
    // unavailable-style IOException before accepting again.
    internal int FailNextConnects
    {
        get => Volatile.Read(ref _failNextConnects);
        set => Volatile.Write(ref _failNextConnects, value);
    }

    internal bool Accepting
    {
        get => _accepting;
        set => _accepting = value;
    }

    internal IReadOnlyList<DaemonCall> Calls => _calls.ToArray();

    internal IReadOnlyList<HelloRequest> Hellos => _hellos.ToArray();

    internal IReadOnlyList<TestDaemonConnection> Connections
    {
        get
        {
            lock (_gate)
                return _connections.ToArray();
        }
    }

    public ValueTask<DaemonTransportConnection> ConnectAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _connectAttempts);
        while (true)
        {
            var remaining = Volatile.Read(ref _failNextConnects);
            if (remaining <= 0)
                break;
            if (Interlocked.CompareExchange(ref _failNextConnects, remaining - 1, remaining)
                == remaining)
            {
                throw new IOException("The test daemon is temporarily unavailable.");
            }
        }
        if (!_accepting)
            throw new IOException("The test daemon is not listening.");
        Interlocked.Increment(ref _connectCount);
        var pair = new DuplexPipePair();
        var connection = new TestDaemonConnection(
            this, pair, NextStreamId, Interlocked.Increment(ref _nextConnectionId));
        lock (_gate)
            _connections.Add(connection);
        connection.Start();
        return ValueTask.FromResult(
            new DaemonTransportConnection(pair.ClientStream, Token));
    }

    public async ValueTask DisposeAsync()
    {
        _accepting = false;
        TestDaemonConnection[] connections;
        lock (_gate)
            connections = _connections.ToArray();
        foreach (var connection in connections)
            connection.Close();
        await Task.CompletedTask;
        TryDeleteDirectory(Paths.RuntimeRoot);
    }

    internal DaemonClientOptions CreateOptions() => new()
    {
        Paths = Paths,
        ModuleContractVersion = "4",
        Transport = this,
        ConnectTimeout = TimeSpan.FromSeconds(2),
        HandshakeTimeout = TimeSpan.FromSeconds(2),
        CallTimeout = TimeSpan.FromSeconds(5),
        AutoStartTimeout = TimeSpan.FromSeconds(2),
        ReconnectAttempts = 3,
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
    };

    internal DaemonClient CreateClient() => new(CreateOptions());

    internal uint NextStreamId() =>
        (uint)Interlocked.Increment(ref _nextStreamId);

    internal HelloResponse BuildHelloResponse(HelloRequest request)
    {
        var negotiated = NegotiatedApiMinor
            ?? DaemonHandshake.NegotiateApiMinor(request.ApiMinor, ApiMinor);
        var token = ExpectedToken ?? Token;
        var serverNonce = DaemonHandshake.NewNonce();
        return new HelloResponse(
            WireVersion,
            ApiMajor,
            ApiMinor,
            negotiated,
            DaemonVersion,
            Pid,
            Epoch,
            ModuleContractVersion,
            CatalogGeneration,
            CatalogDigest,
            TrustMode,
            StateRevision,
            Capabilities,
            DaemonLimits.MaxFrameBytes,
            DaemonLimits.MaxEventHistory,
            DaemonLimits.MaxRetainedOperations,
            MaxInFlightCalls,
            MaxStreamsPerConnection,
            Draining)
        {
            ServerNonce = serverNonce,
            ServerProof = DaemonHandshake.ComputeServerProof(
                token,
                request.ClientNonce,
                serverNonce),
        };
    }

    internal void RecordHello(HelloRequest hello) => _hellos.Enqueue(hello);

    internal void RecordCall(TestDaemonConnection connection, DaemonCall call)
    {
        _calls.Enqueue(call);
        connection.RecordCall(call);
    }

    internal void OnConnectionClosed(TestDaemonConnection connection)
    {
        lock (_gate)
            _connections.Remove(connection);
    }

    internal void CloseAllConnections()
    {
        TestDaemonConnection[] connections;
        lock (_gate)
            connections = _connections.ToArray();
        foreach (var connection in connections)
            connection.Close();
    }

    private static DaemonEndpointPathInfo CreatePaths()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-daemon-client-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(root);
        }
        else
        {
            Directory.CreateDirectory(
                root,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(
                root,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return new DaemonEndpointPathInfo(
            root,
            Path.Combine(root, "daemon.sock"),
            OperatingSystem.IsWindows() ? null : Path.Combine(root, "daemon.token"),
            Path.Combine(root, "daemon.pid"),
            Path.Combine(root, "daemon.sock.lock"),
            OperatingSystem.IsWindows());
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class TestDaemonConnection
{
    private readonly TestDaemon _owner;
    private readonly DuplexPipePair _pair;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _gate = new();
    private readonly List<DaemonCall> _calls = new();
    private readonly List<(uint StreamId, DaemonStreamControl Control)> _controls = new();
    private readonly TaskCompletionSource<uint> _firstStreamCancel =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<long> _firstPong =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private HelloRequest? _hello;

    internal TestDaemonConnection(
        TestDaemon owner, DuplexPipePair pair, Func<uint> nextStreamId, int id)
    {
        _owner = owner;
        _pair = pair;
        NextStreamId = nextStreamId;
        Id = id;
    }

    internal int Id { get; }

    internal Func<uint> NextStreamId { get; }

    internal HelloRequest? Hello => Volatile.Read(ref _hello);

    internal IReadOnlyList<DaemonCall> Calls
    {
        get
        {
            lock (_gate)
                return _calls.ToArray();
        }
    }

    internal IReadOnlyList<(uint StreamId, DaemonStreamControl Control)> StreamControls
    {
        get
        {
            lock (_gate)
                return _controls.ToArray();
        }
    }

    internal Task<uint> FirstStreamCancel => _firstStreamCancel.Task;

    internal Task<long> FirstPong => _firstPong.Task;

    internal CancellationToken Cancellation => _cts.Token;

    internal void Start() => _ = Task.Run(RunLoopAsync);

    internal void RecordCall(DaemonCall call)
    {
        lock (_gate)
            _calls.Add(call);
    }

    internal void Close()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _pair.Close();
    }

    internal async Task WriteFrameAsync(
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        await _writeGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await DaemonFrameCodec.WriteFrameAsync(
                _pair.ServerStream, kind, correlationId, payload, linked.Token)
                .ConfigureAwait(false);
            await _pair.ServerStream.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    internal async Task WriteRawAsync(byte[] bytes, CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        await _writeGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await _pair.ServerStream.WriteAsync(bytes, linked.Token).ConfigureAwait(false);
            await _pair.ServerStream.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    internal Task SendReplyAsync(
        uint correlationId, DaemonReply reply, CancellationToken ct = default) =>
        WriteFrameAsync(DaemonFrameKind.Reply, correlationId, reply, ct);

    internal Task SendErrorAsync(
        uint correlationId, ApiError error, CancellationToken ct = default) =>
        WriteFrameAsync(DaemonFrameKind.Error, correlationId, error, ct);

    internal async Task SendErrorAndCloseAsync(
        uint correlationId, ApiError error, CancellationToken ct = default)
    {
        await SendErrorAsync(correlationId, error, ct).ConfigureAwait(false);
        Close();
    }

    internal Task OpenStreamAsync(
        uint correlationId, uint streamId, CancellationToken ct = default) =>
        SendReplyAsync(correlationId, new StreamOpenedReply(streamId), ct);

    internal Task SendEventAsync(
        uint streamId, DaemonStreamEvent evt, CancellationToken ct = default) =>
        WriteFrameAsync(DaemonFrameKind.Event, streamId, evt, ct);

    internal Task SendOperationEventAsync(
        uint streamId, OperationEvent evt, CancellationToken ct = default) =>
        SendEventAsync(streamId, new OperationStreamEvent(evt), ct);

    internal Task SendStateEventAsync(
        uint streamId, StateEvent evt, CancellationToken ct = default) =>
        SendEventAsync(streamId, new StateStreamEvent(evt), ct);

    internal Task SendStreamEndAsync(uint streamId, CancellationToken ct = default) =>
        WriteFrameAsync(DaemonFrameKind.StreamControl, streamId, new StreamEnd(), ct);

    internal Task SendStreamErrorAsync(
        uint streamId, ApiError error, CancellationToken ct = default) =>
        WriteFrameAsync(
            DaemonFrameKind.StreamControl, streamId, new StreamError(error), ct);

    internal Task SendPingAsync(long nonce, CancellationToken ct = default) =>
        WriteFrameAsync(DaemonFrameKind.Ping, 0, new PingCall(nonce), ct);

    private async Task RunLoopAsync()
    {
        try
        {
            var header = await DaemonFrameCodec
                .ReadHeaderAsync(_pair.ServerStream, _cts.Token)
                .ConfigureAwait(false);
            if (header is null || header.Value.Kind != DaemonFrameKind.Hello)
                return;
            var hello = await DaemonFrameCodec.ReadBodyAsync(
                _pair.ServerStream,
                header.Value,
                DaemonProtocolJsonContext.Default.HelloRequest,
                _cts.Token).ConfigureAwait(false);
            Volatile.Write(ref _hello, hello);
            _owner.RecordHello(hello);
            if (_owner.HelloInterceptor is { } interceptor)
            {
                await interceptor(this, hello, _cts.Token).ConfigureAwait(false);
            }
            else if (!string.IsNullOrEmpty(hello.Token)
                || !DaemonHandshake.VerifyClientProof(
                    _owner.ExpectedToken ?? _owner.Token,
                    hello.ClientNonce,
                    hello.ClientProof))
            {
                await SendErrorAsync(
                    0,
                    new ApiError(
                        DaemonErrorCodes.Unauthorized,
                        "The daemon token was rejected.")).ConfigureAwait(false);
                return;
            }
            else
            {
                var response = _owner.HelloResponseFactory is { } factory
                    ? factory(hello)
                    : _owner.BuildHelloResponse(hello);
                await WriteFrameAsync(DaemonFrameKind.Hello, 0, response)
                    .ConfigureAwait(false);
            }

            while (!_cts.IsCancellationRequested)
            {
                var next = await DaemonFrameCodec
                    .ReadHeaderAsync(_pair.ServerStream, _cts.Token)
                    .ConfigureAwait(false);
                if (next is null)
                    break;
                switch (next.Value.Kind)
                {
                    case DaemonFrameKind.Call:
                    {
                        var call = await DaemonFrameCodec.ReadBodyAsync(
                            _pair.ServerStream,
                            next.Value,
                            DaemonProtocolJsonContext.Default.DaemonCall,
                            _cts.Token).ConfigureAwait(false);
                        _owner.RecordCall(this, call);
                        var handler = _owner.CallHandler;
                        if (handler is null)
                        {
                            await SendErrorAsync(
                                next.Value.CorrelationId,
                                new ApiError(
                                    DaemonErrorCodes.UnsupportedMethod,
                                    "No test call handler is registered.")).ConfigureAwait(false);
                        }
                        else
                        {
                            var correlation = next.Value.CorrelationId;
                            _ = Task.Run(
                                () => InvokeCallHandlerAsync(handler, this, call, correlation),
                                CancellationToken.None);
                        }
                        break;
                    }
                    case DaemonFrameKind.StreamControl:
                    {
                        var control = await DaemonFrameCodec.ReadBodyAsync(
                            _pair.ServerStream,
                            next.Value,
                            DaemonProtocolJsonContext.Default.DaemonStreamControl,
                            _cts.Token).ConfigureAwait(false);
                        RecordStreamControl(next.Value.CorrelationId, control);
                        break;
                    }
                    case DaemonFrameKind.Ping:
                    {
                        var ping = await DaemonFrameCodec.ReadBodyAsync(
                            _pair.ServerStream,
                            next.Value,
                            DaemonProtocolJsonContext.Default.PingCall,
                            _cts.Token).ConfigureAwait(false);
                        await WriteFrameAsync(
                            DaemonFrameKind.Pong, 0, new PongReply(ping.Nonce))
                            .ConfigureAwait(false);
                        break;
                    }
                    case DaemonFrameKind.Pong:
                    {
                        var pong = await DaemonFrameCodec.ReadBodyAsync(
                            _pair.ServerStream,
                            next.Value,
                            DaemonProtocolJsonContext.Default.PongReply,
                            _cts.Token).ConfigureAwait(false);
                        _firstPong.TrySetResult(pong.Nonce);
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (DaemonProtocolException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _owner.OnConnectionClosed(this);
            Close();
        }
    }

    private static async Task InvokeCallHandlerAsync(
        Func<TestDaemonConnection, DaemonCall, uint, CancellationToken, Task> handler,
        TestDaemonConnection connection,
        DaemonCall call,
        uint correlationId)
    {
        try
        {
            await handler(connection, call, correlationId, connection.Cancellation)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RecordStreamControl(uint streamId, DaemonStreamControl control)
    {
        lock (_gate)
            _controls.Add((streamId, control));
        if (control is StreamCancel)
            _firstStreamCancel.TrySetResult(streamId);
    }
}

internal static class ClientTestData
{
    internal static readonly DateTimeOffset At = new(2026, 12, 17, 1, 2, 3, TimeSpan.Zero);

    internal static SettingView Setting(string key, string value) =>
        new(key, value, "test", string.Empty, null, [], "string");

    internal static SettingsReply SettingsReply(string key = "theme", string value = "dark") =>
        new(new SettingsSnapshot([Setting(key, value)], "catalog-1", 1));

    internal static SettingReply SettingReply(string key, string value) =>
        new(Setting(key, value));

    internal static OperationSummary Summary(
        string operationId,
        OperationStatus status = OperationStatus.Running,
        OperationResultContract? contract = null,
        string? errorCode = null) =>
        new(
            operationId,
            "Test operation",
            "test.operation",
            status,
            0.5,
            "stage",
            At,
            status is OperationStatus.Running or OperationStatus.Pending ? null : At,
            1,
            ResultContract: contract,
            ErrorCode: errorCode);

    internal static OperationStartedReply Started(
        string operationId, bool alreadyRunning = false, OperationStatus status = OperationStatus.Running) =>
        new(operationId, alreadyRunning, Summary(operationId, status));

    internal static GameTarget Target(string id = "target-1") =>
        new(
            "game-1",
            "Game One",
            id,
            "Target One",
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            "1.0",
            1,
            true);

    internal static GameTargetCheckpoint Checkpoint(string id = "checkpoint-1") =>
        new(id, "game-1", "Game One", "target-1", "Target One", At, "reason", 1, 10, []);

    internal static GameTargetCheckpointRestore CheckpointRestore(string id = "checkpoint-1") =>
        new(id, 1, 10, [], []);

    internal static ModuleInfo ModuleInfo(
        string id = "external-sample",
        string version = "1.0.0",
        ModuleHealthState? health = null) =>
        new(
            id,
            version,
            ModuleKinds.Extension,
            "bundled",
            "in-process",
            "user",
            "/modules",
            "/modules/" + id,
            "Re.Sample.ExternalModule.ExternalModule",
            "Re.Sample.ExternalModule.dll",
            Signed: false,
            Verification: "unsigned",
            Permissions: ["filesystem:read"],
            Settings: ["sample-setting"],
            Capabilities: ["example:hello"],
            Games:
            [
                new ModuleGameContribution(
                    "eco:fixture",
                    "Fixture Game",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["local"] = "fixture" },
                    "game.exe",
                    ["fixture"],
                    ["java"]),
            ],
            Health: health ?? new ModuleHealthState(
                id,
                "loaded",
                [],
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["re.sample.external"] = "active",
                }));

    internal static ModuleAuditSummary ModuleAudit() =>
        new(
            Healthy: true,
            Errors: [],
            Notes: ["trust store note"],
            Revocation: "not-configured",
            TrustStore: "absent",
            TrustStorePath: "/modules/.trust/modules.json",
            TrustRecords: 0);

    internal static ModulesPage ModulesPage(
        string id = "external-sample",
        string catalogGeneration = "catalog-1",
        long stateRevision = 17,
        bool includeHealth = true,
        string? nextCursor = null) =>
        new(
            [
                ModuleInfo(
                    id,
                    health: includeHealth
                        ? new ModuleHealthState(
                            id,
                            "loaded",
                            [],
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["re.sample.external"] = "active",
                            })
                        : null),
            ],
            NextCursor: nextCursor,
            Generation: catalogGeneration,
            StateRevision: stateRevision,
            DaemonEpoch: "epoch-1",
            TrustMode: "permissive",
            Root: "/modules",
            BundledRoots: ["/bundle/modules"],
            Audit: ModuleAudit(),
            Warnings: ["Modules run as trusted code."],
            DuplicateIds: [],
            HealthAvailable: includeHealth,
            ObservedAt: At);

    internal static ModuleDetail ModuleDetail(
        string id = "external-sample",
        string catalogGeneration = "catalog-1",
        long stateRevision = 17) =>
        new(
            ModuleInfo(id),
            "permissive",
            ModuleAudit(),
            ["Modules run as trusted code."],
            HealthAvailable: true,
            catalogGeneration,
            stateRevision)
        {
            DaemonEpoch = "epoch-1",
        };

    internal static ModuleRegistryPage ModuleRegistryPage(
        string catalogGeneration = "catalog-1",
        long stateRevision = 17,
        string? nextCursor = null) =>
        new(
            Items:
            [
                new ModuleOffer(
                    "external-sample",
                    "2.0.0",
                    ModuleKinds.Extension,
                    "External Sample",
                    "A fixture registry offer.",
                    Optional: false,
                    Default: true,
                    Group: "Samples",
                    Tags: ["sample"],
                    Platforms: ["linux"],
                    Dependencies: [new ModuleOfferDependency("re.base", "^1.0.0")],
                    PackageUrl: "https://example.invalid/packages/external-sample-2.0.0.tar.gz",
                    Sha256: new string('a', 64),
                    License: "MIT",
                    Homepage: "https://example.invalid/external-sample",
                    Source: "registry",
                    Installed: true,
                    InstalledVersion: "1.0.0",
                    UpdateAvailable: true)
                {
                    Triggers = ["app-installed:discord", "app-installed:steam"],
                },
            ],
            NextCursor: nextCursor,
            Generation: catalogGeneration,
            StateRevision: stateRevision,
            DaemonEpoch: "epoch-1",
            Source: "https://example.invalid/registry.json",
            Name: "Test Registry",
            IssuedAt: At,
            ExpiresAt: At.AddDays(30),
            Stale: false,
            Warning: "unsigned registry accepted under permissive trust",
            Sources:
            [
                new ModuleRegistrySourceInfo(
                    "Test Registry",
                    "https://example.invalid/registry.json",
                    Stale: false,
                    Warning: null),
            ],
            HiddenForPlatform: 1);

    internal static ApplicationInstallTriggerSnapshot ApplicationInstallTriggers(
        bool fromCache = false) =>
        new(
            ["app-installed:discord", "app-installed:steam"],
            At,
            fromCache);

    internal static LaunchOutcome Launch() =>
        new(true, true, true, 0, null, "consent", null, [], null, false, [], "session-1", false);

    internal static async Task<ApiException> CaptureApiExceptionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ApiException exception)
        {
            return exception;
        }
        throw new Xunit.Sdk.XunitException("Expected an ApiException.");
    }

    internal static OperationOutcomeReply OutcomeReply<TValue>(
        string operationId,
        OperationStatus status,
        OperationResultValue? value,
        OperationResultContract? contract,
        ApiError? error = null)
        where TValue : notnull
    {
        var expected = OperationResultContracts.TryGet(typeof(TValue), out var known)
            ? known
            : null;
        return new OperationOutcomeReply(
            true,
            operationId,
            status,
            contract ?? expected,
            value,
            error,
            []);
    }
}
