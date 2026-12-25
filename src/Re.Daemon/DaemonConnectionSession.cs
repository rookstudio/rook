using System.Globalization;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Re.Application.Api;
using Re.Daemon.Protocol;
using Re.Module.Sdk;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>One accepted client connection: handshake (token, wire/API/module-contract versions,
/// capabilities and minor negotiation), bounded call admission, multiplexed unary dispatch over
/// one writer and one reader, server-assigned streams with bounded per-stream and per-connection
/// outbound queues, ping/pong, protocol-error close-after-reply and bounded shutdown finishing.
/// All frames are typed through the source-generated protocol context; secrets are never logged.</summary>
internal sealed class DaemonConnectionSession
{
    private readonly DaemonProcess _server;
    private readonly Socket _socket;
    private readonly Stream _stream;
    private readonly DaemonProcessOptions _options;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<OutboundFrame> _outbound;
    private readonly object _gate = new();
    private readonly Dictionary<uint, PendingCall> _pending = new();
    private readonly Dictionary<uint, ServerStream> _streams = new();
    private readonly List<TaskCompletionSource<bool>> _writeWaiters = [];
    private Task? _writeTask;
    private HelloRequest? _hello;
    private HelloResponse? _helloResponse;
    private long _queuedFrames;
    private long _queuedBytes;
    private uint _nextStreamId;
    private int _inFlight;
    private int _faulted;
    private int _closingAfterError;
    private int _shuttingDown;
    private int _beginShutdown;
    private int _closedReported;
    private DateTimeOffset _resyncAckWindowStart;
    private int _resyncAckWindowCount;
    private StateCursor? _lastResyncAcknowledgement;
    private long _resyncAccepted;

    internal DaemonConnectionSession(
        DaemonProcess server, Socket socket, DaemonProcessOptions options)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _stream = new NetworkStream(socket, ownsSocket: true);
        _outbound = Channel.CreateBounded<OutboundFrame>(
            new BoundedChannelOptions(Math.Max(1, options.MaxConnectionWriteQueueFrames))
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false,
            });
    }

    internal HelloRequest? Hello => _hello;

    internal bool AuthenticatedConnectionAdmitted { get; private set; }

    internal HelloResponse? HelloResponse => _helloResponse;

    internal int StreamCount
    {
        get
        {
            lock (_gate)
                return _streams.Count;
        }
    }

    internal Task Completion => _completion.Task;

    /// <summary>The most recent accepted resync acknowledgement on this connection, if any.</summary>
    internal StateCursor? LastResyncAcknowledgement
    {
        get
        {
            lock (_gate)
                return _lastResyncAcknowledgement;
        }
    }

    /// <summary>Number of accepted resync acknowledgements on this connection.</summary>
    internal long ResyncAcknowledgementsAccepted => Interlocked.Read(ref _resyncAccepted);

    internal async Task RunAsync()
    {
        try
        {
            var request = await PerformHandshakeAsync().ConfigureAwait(false);
            if (request is null)
                return;
            _writeTask = Task.Run(WriteLoopAsync);
            await ReadLoopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (Volatile.Read(ref _closingAfterError) == 0
                || Volatile.Read(ref _faulted) != 0)
            {
                Teardown();
            }
        }
    }

    internal void BeginShutdown()
    {
        if (Interlocked.Exchange(ref _beginShutdown, 1) != 0)
            return;
        Volatile.Write(ref _shuttingDown, 1);
        ServerStream[] streams;
        lock (_gate)
            streams = _streams.Values.ToArray();
        foreach (var stream in streams)
            EndStream(stream, sendEnd: true, error: null);
    }

    internal async Task FinishShutdownAsync(TimeSpan wait)
    {
        List<PendingCall> pending;
        lock (_gate)
            pending = _pending.Values.ToList();
        foreach (var call in pending)
        {
            if (!call.TryMarkAnswered())
                continue;
            EnqueueErrorFrame(
                call.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.ShuttingDown,
                    "The daemon is shutting down and did not complete this call."));
            try
            {
                call.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        var deadline = wait > TimeSpan.Zero ? DateTime.UtcNow + wait : DateTime.UtcNow;
        while (Volatile.Read(ref _faulted) == 0
            && QueuedFrameCount > 0
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5).ConfigureAwait(false);
        }
        Teardown();
        var remaining = deadline - DateTime.UtcNow;
        if (remaining > TimeSpan.Zero)
            _ = await Task.WhenAny(_completion.Task, Task.Delay(remaining)).ConfigureAwait(false);
    }

    private async Task<HelloRequest?> PerformHandshakeAsync()
    {
        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        if (_options.HandshakeTimeout > TimeSpan.Zero
            && _options.HandshakeTimeout != Timeout.InfiniteTimeSpan)
        {
            handshakeCts.CancelAfter(_options.HandshakeTimeout);
        }
        var token = handshakeCts.Token;
        try
        {
            var header = await DaemonFrameCodec.ReadHeaderAsync(_stream, token)
                .ConfigureAwait(false);
            if (header is null)
                return null;
            var value = header.Value;
            if (value.Kind != DaemonFrameKind.Hello)
            {
                await TryWriteHandshakeErrorAsync(
                    0,
                    new ApiError(
                        DaemonErrorCodes.ProtocolMismatch,
                        "The first frame on a daemon connection must be a Hello frame."))
                    .ConfigureAwait(false);
                return null;
            }
            HelloRequest request;
            try
            {
                request = await DaemonFrameCodec.ReadBodyAsync(
                    _stream,
                    value,
                    DaemonProtocolJsonContext.Default.HelloRequest,
                    token).ConfigureAwait(false);
            }
            catch (DaemonProtocolException exception)
            {
                await TryWriteHandshakeErrorAsync(0, exception.Error).ConfigureAwait(false);
                return null;
            }
            if (!string.IsNullOrEmpty(request.Token)
                || !DaemonHandshake.VerifyClientProof(
                    _server.Token,
                    request.ClientNonce,
                    request.ClientProof))
            {
                await TryWriteHandshakeErrorAsync(
                    0,
                    new ApiError(DaemonErrorCodes.Unauthorized, "The daemon token was rejected."))
                    .ConfigureAwait(false);
                return null;
            }
            var failure = ValidateHelloRequest(request, out var negotiatedMinor);
            if (failure is not null)
            {
                await TryWriteHandshakeErrorAsync(0, failure).ConfigureAwait(false);
                return null;
            }
            if (_server.IsShuttingDown)
            {
                await TryWriteHandshakeErrorAsync(
                    0,
                    new ApiError(
                        DaemonErrorCodes.ShuttingDown,
                        "The daemon is shutting down and rejects new connections."))
                    .ConfigureAwait(false);
                return null;
            }
            if (!_server.TryAdmitAuthenticatedConnection())
            {
                await TryWriteHandshakeErrorAsync(
                    0,
                    new ApiError(
                        DaemonErrorCodes.Overloaded,
                        "The daemon has reached its connection limit.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["maxConnections"] = _options.MaxConnections.ToString(
                                CultureInfo.InvariantCulture),
                        }))
                    .ConfigureAwait(false);
                return null;
            }
            AuthenticatedConnectionAdmitted = true;
            var response = _server.BuildHelloResponse(request, negotiatedMinor);
            await DaemonWireWriter.WriteFlushAsync(
                _stream, DaemonFrameKind.Hello, 0, response, token).ConfigureAwait(false);
            _hello = request;
            _helloResponse = response;
            return request;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        catch (DaemonProtocolException exception)
        {
            await TryWriteHandshakeErrorAsync(0, exception.Error).ConfigureAwait(false);
            return null;
        }
    }

    private ApiError? ValidateHelloRequest(HelloRequest request, out int negotiatedMinor)
    {
        negotiatedMinor = 0;
        if (request.WireVersion != DaemonWire.WireVersion)
        {
            return new ApiError(
                DaemonErrorCodes.ProtocolMismatch,
                "The hello wire version is not supported.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expected"] = DaemonWire.WireVersion.ToString(CultureInfo.InvariantCulture),
                    ["actual"] = request.WireVersion.ToString(CultureInfo.InvariantCulture),
                });
        }
        if (request.ApiMajor != ApplicationApiVersion.Major)
        {
            return new ApiError(
                DaemonErrorCodes.ApiIncompatible,
                "The application API major version is incompatible.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expected"] = ApplicationApiVersion.Major.ToString(CultureInfo.InvariantCulture),
                    ["actual"] = request.ApiMajor.ToString(CultureInfo.InvariantCulture),
                });
        }
        var serverContract = ModuleContract.Version.ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(
                request.ModuleContractVersion,
                serverContract,
                StringComparison.Ordinal))
        {
            return new ApiError(
                DaemonErrorCodes.ModuleContractMismatch,
                "The module contract version does not match the daemon.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expected"] = serverContract,
                    ["actual"] = request.ModuleContractVersion ?? string.Empty,
                });
        }
        var advertised = _server.AdvertisedCapabilities;
        var unsupported = DaemonHandshake.UnsupportedCapabilities(
            advertised, request.RequiredCapabilities);
        if (unsupported != DaemonCapabilities.None)
        {
            return new ApiError(
                DaemonErrorCodes.CapabilityUnsupported,
                "The daemon does not advertise the capabilities this client requires.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["required"] = request.RequiredCapabilities.ToString(),
                    ["server"] = advertised.ToString(),
                    ["unsupported"] = unsupported.ToString(),
                });
        }
        if (request.ApiMinor < 0)
        {
            return new ApiError(
                DaemonErrorCodes.ProtocolMismatch,
                "The hello API minor version must not be negative.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["actual"] = request.ApiMinor.ToString(CultureInfo.InvariantCulture),
                });
        }
        negotiatedMinor = DaemonHandshake.NegotiateApiMinor(
            request.ApiMinor, ApplicationApiVersion.Minor);
        return null;
    }

    private async Task TryWriteHandshakeErrorAsync(uint correlationId, ApiError error)
    {
        var timeout = _options.ReplyFlushTimeout > TimeSpan.Zero
            ? _options.ReplyFlushTimeout
            : TimeSpan.FromSeconds(1);
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await DaemonWireWriter.WriteFlushAsync(
                _stream,
                DaemonFrameKind.Error,
                correlationId,
                DaemonServerErrors.Bound(error),
                cts.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or OperationCanceledException
                or ObjectDisposedException
                or DaemonProtocolException
                or InvalidOperationException)
        {
        }
    }

    private async Task ReadLoopAsync()
    {
        var token = _lifetime.Token;
        while (!token.IsCancellationRequested && Volatile.Read(ref _faulted) == 0)
        {
            uint correlationId = 0;
            try
            {
                var header = await DaemonFrameCodec.ReadHeaderAsync(_stream, token)
                    .ConfigureAwait(false);
                if (header is null)
                    return;
                var value = header.Value;
                correlationId = value.CorrelationId;
                switch (value.Kind)
                {
                    case DaemonFrameKind.Call:
                        await HandleCallFrameAsync(value, token).ConfigureAwait(false);
                        if (Volatile.Read(ref _closingAfterError) != 0)
                            return;
                        break;
                    case DaemonFrameKind.StreamControl:
                    {
                        var control = await DaemonFrameCodec.ReadBodyAsync(
                            _stream,
                            value,
                            DaemonProtocolJsonContext.Default.DaemonStreamControl,
                            token).ConfigureAwait(false);
                        if (control is StreamCancel)
                        {
                            CancelStream(value.CorrelationId);
                        }
                        else
                        {
                            CloseAfterError(
                                value.CorrelationId,
                                new ApiError(
                                    DaemonErrorCodes.ProtocolMismatch,
                                    "The daemon only accepts StreamCancel stream control frames."));
                            return;
                        }
                        break;
                    }
                    case DaemonFrameKind.Ping:
                    {
                        var ping = await DaemonFrameCodec.ReadBodyAsync(
                            _stream,
                            value,
                            DaemonProtocolJsonContext.Default.PingCall,
                            token).ConfigureAwait(false);
                        var pong = DaemonWireWriter.Prepare(
                            DaemonFrameKind.Pong, 0, new PongReply(ping.Nonce));
                        if (!TryEnqueueFrame(pong))
                        {
                            Teardown();
                            return;
                        }
                        break;
                    }
                    case DaemonFrameKind.Pong:
                    {
                        _ = await DaemonFrameCodec.ReadBodyAsync(
                            _stream,
                            value,
                            DaemonProtocolJsonContext.Default.PongReply,
                            token).ConfigureAwait(false);
                        break;
                    }
                    default:
                        CloseAfterError(
                            0,
                            new ApiError(
                                DaemonErrorCodes.ProtocolMismatch,
                                "The daemon received an unexpected frame kind from the client."));
                        return;
                }
            }
            catch (DaemonProtocolException exception)
            {
                CloseAfterError(correlationId, exception.Error);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (
                exception is IOException
                    or SocketException
                    or ObjectDisposedException
                    or EndOfStreamException)
            {
                return;
            }
        }
    }

    private async Task HandleCallFrameAsync(DaemonFrameHeader header, CancellationToken token)
    {
        DaemonCallBody body;
        try
        {
            body = await DaemonCallFrameReader.ReadBodyAsync(_stream, header, token)
                .ConfigureAwait(false);
        }
        catch (DaemonProtocolException exception)
        {
            CloseAfterError(header.CorrelationId, exception.Error);
            return;
        }
        if (body is UnsupportedDaemonCall unsupported)
        {
            EnqueueErrorFrame(
                header.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.UnsupportedMethod,
                    "The call discriminator is not supported by this daemon protocol version.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["method"] = DaemonServerErrors.BoundText(unsupported.Method, 128),
                    }));
            return;
        }
        var call = ((ParsedDaemonCall)body).Call;
        if (call is PlanSurfaceInstallCall or InstallSurfacePackageCall)
        {
            var surfaceRequest = call is PlanSurfaceInstallCall planCall
                ? planCall.Request
                : ((InstallSurfacePackageCall)call).Request;
            if (_helloResponse is null
                || !DaemonHandshake.OffersFeature(
                    _helloResponse,
                    DaemonCapabilities.SurfaceInstall,
                    DaemonHandshake.SurfaceInstallApiMinor))
            {
                EnqueueErrorFrame(
                    header.CorrelationId,
                    new ApiError(
                        DaemonErrorCodes.CapabilityUnsupported,
                        "The connection did not negotiate surface package installation.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["capability"] = DaemonCapabilities.SurfaceInstall.ToString(),
                        }));
                return;
            }
            if (surfaceRequest.Remove
                && !DaemonHandshake.OffersFeature(
                    _helloResponse,
                    DaemonCapabilities.SurfaceRemove,
                    DaemonHandshake.SurfaceRemovalApiMinor))
            {
                EnqueueErrorFrame(
                    header.CorrelationId,
                    new ApiError(
                        DaemonErrorCodes.CapabilityUnsupported,
                        "The connection did not negotiate explicit surface package removal.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["capability"] = DaemonCapabilities.SurfaceRemove.ToString(),
                            ["negotiatedApiMinor"] = _helloResponse.NegotiatedApiMinor
                                .ToString(CultureInfo.InvariantCulture),
                        }));
                return;
            }
        }
        if (call is PlanSurfaceFormCall or SubmitSurfaceFormCall)
        {
            if (_helloResponse is null
                || !DaemonHandshake.OffersFeature(
                    _helloResponse,
                    DaemonCapabilities.SurfaceForm,
                    DaemonHandshake.SurfaceFormApiMinor))
            {
                EnqueueErrorFrame(
                    header.CorrelationId,
                    new ApiError(
                        DaemonErrorCodes.CapabilityUnsupported,
                        "The connection did not negotiate surface form submission.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["capability"] = DaemonCapabilities.SurfaceForm.ToString(),
                            ["negotiatedApiMinor"] = _helloResponse?.NegotiatedApiMinor
                                .ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        }));
                return;
            }
        }
        if (call is PlanSurfaceExchangeCall or ExchangeSurfaceCall or SubmitSurfaceExchangeCall)
        {
            if (_helloResponse is null
                || !DaemonHandshake.OffersFeature(
                    _helloResponse,
                    DaemonCapabilities.SurfaceExchange,
                    DaemonHandshake.SurfaceExchangeApiMinor))
            {
                EnqueueErrorFrame(
                    header.CorrelationId,
                    new ApiError(
                        DaemonErrorCodes.CapabilityUnsupported,
                        "The connection did not negotiate private surface exchange.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["capability"] = DaemonCapabilities.SurfaceExchange.ToString(),
                            ["negotiatedApiMinor"] = _helloResponse?.NegotiatedApiMinor
                                .ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        }));
                return;
            }
        }
        if (IsSessionShuttingDown)
        {
            EnqueueErrorFrame(
                header.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.ShuttingDown,
                    "The daemon is shutting down; new calls are refused."));
            return;
        }
        if (call is AcknowledgeResyncCall && !TryAdmitResyncAcknowledgement(out var retryAfterMs))
        {
            EnqueueErrorFrame(
                header.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.Overloaded,
                    "Too many resync acknowledgements on this connection.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["maxAcknowledgementsPerWindow"] =
                            Math.Max(1, _options.MaxResyncAcknowledgementsPerWindow)
                                .ToString(CultureInfo.InvariantCulture),
                        ["retryAfterMs"] = retryAfterMs.ToString(CultureInfo.InvariantCulture),
                    }));
            return;
        }
        PendingCall? pending = null;
        var overloaded = false;
        var duplicate = false;
        lock (_gate)
        {
            if (Volatile.Read(ref _faulted) != 0)
                return;
            if (_pending.ContainsKey(header.CorrelationId))
            {
                duplicate = true;
            }
            else if (_inFlight >= _options.MaxConcurrentCallsPerConnection)
            {
                overloaded = true;
            }
            else
            {
                var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                pending = new PendingCall(header.CorrelationId, cts);
                _pending[header.CorrelationId] = pending;
                _inFlight++;
            }
        }
        if (duplicate)
        {
            CloseAfterError(
                header.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.ProtocolMismatch,
                    "The correlation id is already in flight on this connection."));
            return;
        }
        if (overloaded || pending is null)
        {
            EnqueueErrorFrame(
                header.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.Overloaded,
                    "Too many in-flight calls on this connection.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["maxInFlightCalls"] = _options.MaxConcurrentCallsPerConnection.ToString(
                            CultureInfo.InvariantCulture),
                    }));
            return;
        }
        _ = RunCallAsync(pending, call);
    }

    private async Task RunCallAsync(PendingCall pending, DaemonCall call)
    {
        try
        {
            var token = pending.Cts.Token;
            DaemonDispatchResult result;
            try
            {
                result = await _server.Dispatcher.DispatchAsync(call, token).ConfigureAwait(false);
            }
            catch (ApiException exception)
            {
                SendError(pending, exception.Error);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                SendError(
                    pending,
                    new ApiError(
                        DaemonErrorCodes.ShuttingDown,
                        "The daemon stopped waiting for this call."));
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                SendError(pending, ApiErrorMapper.Map(exception));
                return;
            }
            switch (result)
            {
                case DaemonReplyResult reply:
                    if (call is AcknowledgeResyncCall
                        && reply.Reply is AcknowledgeResyncReply acknowledged)
                    {
                        ObserveResyncAcknowledgement(acknowledged.Cursor);
                    }
                    SendReply(pending, reply.Reply);
                    break;
                case DaemonOperationStreamResult stream:
                    await OpenOperationStreamAsync(pending, stream.Events).ConfigureAwait(false);
                    break;
                case DaemonStateStreamResult state:
                    await OpenStateStreamAsync(pending, state.Cursor, state.Filter)
                        .ConfigureAwait(false);
                    break;
                case DaemonStopResult stop:
                    await SendReplyAndAwaitWriteAsync(pending, new StopReply(true))
                        .ConfigureAwait(false);
                    _server.RequestShutdown(stop.GraceSeconds, stop.CancelActive);
                    break;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (_pending.TryGetValue(pending.CorrelationId, out var current)
                    && ReferenceEquals(current, pending))
                {
                    _pending.Remove(pending.CorrelationId);
                }
                if (_inFlight > 0)
                    _inFlight--;
            }
            pending.Dispose();
        }
    }

    private bool TryAdmitResyncAcknowledgement(out long retryAfterMs)
    {
        retryAfterMs = 0;
        var now = (_options.TimeProvider ?? TimeProvider.System).GetUtcNow();
        var window = _options.ResyncAcknowledgementWindow > TimeSpan.Zero
            ? _options.ResyncAcknowledgementWindow
            : DaemonLimits.ResyncAcknowledgementWindow;
        var limit = Math.Max(1, _options.MaxResyncAcknowledgementsPerWindow);
        lock (_gate)
        {
            if (_resyncAckWindowStart == default
                || now - _resyncAckWindowStart >= window)
            {
                _resyncAckWindowStart = now;
                _resyncAckWindowCount = 0;
            }
            if (_resyncAckWindowCount >= limit)
            {
                var remaining = window - (now - _resyncAckWindowStart);
                retryAfterMs = Math.Max(
                    1, (long)Math.Ceiling(Math.Max(0, remaining.TotalMilliseconds)));
                return false;
            }
            _resyncAckWindowCount++;
            return true;
        }
    }

    private void ObserveResyncAcknowledgement(StateCursor cursor)
    {
        lock (_gate)
            _lastResyncAcknowledgement = cursor;
        Interlocked.Increment(ref _resyncAccepted);
    }

    private void SendReply(PendingCall pending, DaemonReply reply)
    {
        if (!pending.TryMarkAnswered())
            return;
        PreparedDaemonFrame frame;
        try
        {
            frame = DaemonWireWriter.Prepare(DaemonFrameKind.Reply, pending.CorrelationId, reply);
        }
        catch (DaemonProtocolException exception)
        {
            EnqueueErrorFrame(pending.CorrelationId, exception.Error);
            return;
        }
        catch (InvalidOperationException exception)
        {
            EnqueueErrorFrame(
                pending.CorrelationId,
                new ApiError(
                    ApiErrorCodes.Failed,
                    "The reply could not be serialized.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["reason"] = ApiRedaction.RedactText(exception.Message),
                    }));
            return;
        }
        if (!TryEnqueueFrame(frame)
            && Volatile.Read(ref _closingAfterError) == 0
            && Volatile.Read(ref _faulted) == 0)
        {
            Teardown();
        }
    }

    private async Task SendReplyAndAwaitWriteAsync(PendingCall pending, DaemonReply reply)
    {
        if (!pending.TryMarkAnswered())
            return;
        PreparedDaemonFrame frame;
        try
        {
            frame = DaemonWireWriter.Prepare(DaemonFrameKind.Reply, pending.CorrelationId, reply);
        }
        catch (Exception exception) when (
            exception is DaemonProtocolException or InvalidOperationException)
        {
            return;
        }
        var written = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryEnqueueFrame(frame, written))
        {
            Teardown();
            return;
        }
        var timeout = _options.ReplyFlushTimeout > TimeSpan.Zero
            ? _options.ReplyFlushTimeout
            : TimeSpan.FromSeconds(1);
        _ = await Task.WhenAny(written.Task, Task.Delay(timeout)).ConfigureAwait(false);
    }

    private void SendError(PendingCall pending, ApiError error)
    {
        if (!pending.TryMarkAnswered())
            return;
        EnqueueErrorFrame(pending.CorrelationId, error);
    }

    private void EnqueueErrorFrame(uint correlationId, ApiError error)
    {
        PreparedDaemonFrame frame;
        try
        {
            frame = DaemonWireWriter.Prepare(
                DaemonFrameKind.Error, correlationId, DaemonServerErrors.Bound(error));
        }
        catch (Exception exception) when (
            exception is DaemonProtocolException or InvalidOperationException)
        {
            Teardown();
            return;
        }
        if (!TryEnqueueFrame(frame)
            && Volatile.Read(ref _closingAfterError) == 0
            && Volatile.Read(ref _faulted) == 0)
        {
            Teardown();
        }
    }

    private async Task OpenOperationStreamAsync(
        PendingCall pending, IAsyncEnumerable<OperationEvent> events)
    {
        if (!pending.TryMarkAnswered())
            return;
        if (IsSessionShuttingDown)
        {
            EnqueueErrorFrame(
                pending.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.ShuttingDown,
                    "The daemon is shutting down; no stream was opened."));
            return;
        }
        var stream = ReserveStream(isOperation: true);
        if (stream is null)
        {
            EnqueueErrorFrame(pending.CorrelationId, StreamLimitError());
            return;
        }
        PreparedDaemonFrame reply;
        try
        {
            reply = DaemonWireWriter.Prepare(
                DaemonFrameKind.Reply,
                pending.CorrelationId,
                new StreamOpenedReply(stream.Id));
        }
        catch (Exception exception) when (
            exception is DaemonProtocolException or InvalidOperationException)
        {
            EndStream(stream, sendEnd: false, error: null);
            return;
        }
        if (!TryEnqueueFrame(reply))
        {
            EndStream(stream, sendEnd: false, error: null);
            return;
        }
        _ = PumpOperationStreamAsync(stream, events);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task OpenStateStreamAsync(
        PendingCall pending, StateCursor cursor, StateQuery? filter)
    {
        if (!pending.TryMarkAnswered())
            return;
        if (IsSessionShuttingDown)
        {
            EnqueueErrorFrame(
                pending.CorrelationId,
                new ApiError(
                    DaemonErrorCodes.ShuttingDown,
                    "The daemon is shutting down; no stream was opened."));
            return;
        }
        var stream = ReserveStream(isOperation: false);
        if (stream is null)
        {
            EnqueueErrorFrame(pending.CorrelationId, StreamLimitError());
            return;
        }
        PreparedDaemonFrame reply;
        try
        {
            reply = DaemonWireWriter.Prepare(
                DaemonFrameKind.Reply,
                pending.CorrelationId,
                new StreamOpenedReply(stream.Id));
        }
        catch (Exception exception) when (
            exception is DaemonProtocolException or InvalidOperationException)
        {
            EndStream(stream, sendEnd: false, error: null);
            return;
        }
        if (!TryEnqueueFrame(reply))
        {
            EndStream(stream, sendEnd: false, error: null);
            return;
        }
        _ = PumpStateStreamAsync(stream, cursor, filter);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private ServerStream? ReserveStream(bool isOperation)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _faulted) != 0)
                return null;
            if (_streams.Count >= _options.MaxStreamsPerConnection)
                return null;
            var streamId = AllocateStreamIdLocked();
            var stream = new ServerStream(this, streamId, isOperation);
            _streams[streamId] = stream;
            return stream;
        }
    }

    private ApiError StreamLimitError() =>
        new(
            DaemonErrorCodes.Overloaded,
            "Too many active streams on this connection.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["maxStreamsPerConnection"] = _options.MaxStreamsPerConnection.ToString(
                    CultureInfo.InvariantCulture),
            });

    private async Task PumpOperationStreamAsync(
        ServerStream stream, IAsyncEnumerable<OperationEvent> events)
    {
        var token = stream.Token;
        try
        {
            await foreach (var evt in events.WithCancellation(token).ConfigureAwait(false))
            {
                var outcome = TryQueueStreamPayload(stream, new OperationStreamEvent(evt));
                if (outcome == QueueOutcome.Queued || outcome == QueueOutcome.Ignored)
                    continue;
                if (outcome == QueueOutcome.StreamOverflow)
                {
                    EndStream(
                        stream,
                        sendEnd: true,
                        error: new ApiError(
                            ApiErrorCodes.OperationResyncRequired,
                            "The operation stream fell behind and ended; reopen from the last "
                            + "retained sequence.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["streamId"] = stream.Id.ToString(CultureInfo.InvariantCulture),
                            }));
                    return;
                }
                if (outcome == QueueOutcome.FrameTooLarge)
                {
                    EndStream(
                        stream,
                        sendEnd: true,
                        error: new ApiError(
                            DaemonErrorCodes.FrameTooLarge,
                            "An operation stream event exceeds the protocol frame bound."));
                    return;
                }
                if (Volatile.Read(ref _closingAfterError) == 0
                    && Volatile.Read(ref _faulted) == 0)
                {
                    Teardown();
                }
                return;
            }
            EndStream(stream, sendEnd: true, error: null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            EndStream(stream, sendEnd: false, error: null);
        }
        catch (ApiException exception)
        {
            EndStream(stream, sendEnd: true, error: exception.Error);
        }
        catch (DaemonProtocolException exception)
        {
            EndStream(stream, sendEnd: true, error: exception.Error);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            EndStream(stream, sendEnd: true, error: ApiErrorMapper.Map(exception));
        }
    }

    private async Task PumpStateStreamAsync(
        ServerStream stream, StateCursor cursor, StateQuery? filter)
    {
        var token = stream.Token;
        try
        {
            var events = _server.Launcher.Core.State.WatchAsync(cursor, filter, token);
            await foreach (var evt in events.WithCancellation(token).ConfigureAwait(false))
            {
                var outcome = TryQueueStreamPayload(stream, new StateStreamEvent(evt));
                if (outcome == QueueOutcome.Queued || outcome == QueueOutcome.Ignored)
                    continue;
                if (outcome == QueueOutcome.StreamOverflow)
                {
                    EndStream(
                        stream,
                        sendEnd: true,
                        error: new ApiError(
                            DaemonErrorCodes.Overloaded,
                            "The state stream fell behind and its bounded queue overflowed.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["streamId"] = stream.Id.ToString(CultureInfo.InvariantCulture),
                            }));
                    return;
                }
                if (outcome == QueueOutcome.FrameTooLarge)
                {
                    EndStream(
                        stream,
                        sendEnd: true,
                        error: new ApiError(
                            DaemonErrorCodes.FrameTooLarge,
                            "A state stream event exceeds the protocol frame bound."));
                    return;
                }
                if (Volatile.Read(ref _closingAfterError) == 0
                    && Volatile.Read(ref _faulted) == 0)
                {
                    Teardown();
                }
                return;
            }
            EndStream(stream, sendEnd: true, error: null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            EndStream(stream, sendEnd: false, error: null);
        }
        catch (ApiException exception)
        {
            EndStream(stream, sendEnd: true, error: exception.Error);
        }
        catch (DaemonProtocolException exception)
        {
            EndStream(stream, sendEnd: true, error: exception.Error);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            EndStream(stream, sendEnd: true, error: ApiErrorMapper.Map(exception));
        }
    }

    private QueueOutcome TryQueueStreamPayload(ServerStream stream, DaemonStreamEvent payload)
    {
        if (Volatile.Read(ref stream.Ended) != 0)
            return QueueOutcome.Ignored;
        PreparedDaemonFrame frame;
        try
        {
            frame = DaemonWireWriter.Prepare(DaemonFrameKind.Event, stream.Id, payload);
        }
        catch (DaemonProtocolException exception) when (
            exception.Code == DaemonErrorCodes.FrameTooLarge)
        {
            return QueueOutcome.FrameTooLarge;
        }
        lock (_gate)
        {
            if (Volatile.Read(ref _faulted) != 0
                || Volatile.Read(ref _closingAfterError) != 0)
            {
                return QueueOutcome.ConnectionFull;
            }
            if (Volatile.Read(ref stream.Ended) != 0)
                return QueueOutcome.Ignored;
            if (stream.QueuedFrames + 1 > _options.MaxStreamQueueFrames
                || stream.QueuedBytes + frame.TotalBytes > _options.MaxStreamQueueBytes)
            {
                return QueueOutcome.StreamOverflow;
            }
            if (!TryReserveLocked(frame.TotalBytes))
                return QueueOutcome.ConnectionFull;
            if (!_outbound.Writer.TryWrite(
                    new OutboundFrame(frame, stream, null, false)))
            {
                ReleaseReservationLocked(frame.TotalBytes);
                return QueueOutcome.ConnectionFull;
            }
            stream.QueuedFrames++;
            stream.QueuedBytes += frame.TotalBytes;
            return QueueOutcome.Queued;
        }
    }

    private bool TryEnqueueFrame(
        PreparedDaemonFrame frame,
        TaskCompletionSource<bool>? written = null,
        bool closeAfterWrite = false,
        bool allowClosing = false)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _faulted) != 0)
                return false;
            if (!allowClosing && Volatile.Read(ref _closingAfterError) != 0)
                return false;
            if (!TryReserveLocked(frame.TotalBytes))
                return false;
            if (!_outbound.Writer.TryWrite(
                    new OutboundFrame(frame, null, written, closeAfterWrite)))
            {
                ReleaseReservationLocked(frame.TotalBytes);
                return false;
            }
            if (written is not null)
                _writeWaiters.Add(written);
            return true;
        }
    }

    private bool TryReserveLocked(int bytes)
    {
        if (_queuedFrames + 1 > _options.MaxConnectionWriteQueueFrames)
            return false;
        if (_queuedBytes + bytes > _options.MaxConnectionWriteQueueBytes)
            return false;
        _queuedFrames++;
        _queuedBytes += bytes;
        return true;
    }

    private void ReleaseReservationLocked(int bytes)
    {
        if (_queuedFrames > 0)
            _queuedFrames--;
        _queuedBytes -= bytes;
        if (_queuedBytes < 0)
            _queuedBytes = 0;
    }

    private long QueuedFrameCount
    {
        get
        {
            lock (_gate)
                return _queuedFrames;
        }
    }

    private void OnFrameWritten(OutboundFrame item)
    {
        lock (_gate)
        {
            if (_queuedFrames > 0)
                _queuedFrames--;
            _queuedBytes -= item.Frame.TotalBytes;
            if (_queuedBytes < 0)
                _queuedBytes = 0;
            if (item.Owner is { } owner)
            {
                if (owner.QueuedFrames > 0)
                    owner.QueuedFrames--;
                owner.QueuedBytes -= item.Frame.TotalBytes;
                if (owner.QueuedBytes < 0)
                    owner.QueuedBytes = 0;
            }
            if (item.Written is { } written)
            {
                _writeWaiters.Remove(written);
                written.TrySetResult(true);
            }
        }
    }

    private void CancelStream(uint streamId)
    {
        ServerStream? stream;
        lock (_gate)
            _streams.TryGetValue(streamId, out stream);
        if (stream is not null)
            EndStream(stream, sendEnd: false, error: null);
    }

    private void EndStream(ServerStream stream, bool sendEnd, ApiError? error)
    {
        if (Interlocked.Exchange(ref stream.Ended, 1) != 0)
            return;
        lock (_gate)
            _streams.Remove(stream.Id);
        if (sendEnd)
        {
            DaemonStreamControl control = error is null
                ? new StreamEnd()
                : new StreamError(DaemonServerErrors.Bound(error));
            try
            {
                var frame = DaemonWireWriter.Prepare(
                    DaemonFrameKind.StreamControl, stream.Id, control);
                if (!TryEnqueueFrame(frame)
                    && Volatile.Read(ref _faulted) == 0
                    && Volatile.Read(ref _closingAfterError) == 0)
                {
                    Teardown();
                }
            }
            catch (Exception exception) when (
                exception is DaemonProtocolException or InvalidOperationException)
            {
            }
        }
        try
        {
            stream.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void CloseAfterError(uint correlationId, ApiError error)
    {
        if (Interlocked.Exchange(ref _closingAfterError, 1) != 0)
            return;
        ServerStream[] streams;
        lock (_gate)
            streams = _streams.Values.ToArray();
        foreach (var stream in streams)
        {
            if (Interlocked.Exchange(ref stream.Ended, 1) != 0)
                continue;
            lock (_gate)
                _streams.Remove(stream.Id);
            try
            {
                stream.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        PreparedDaemonFrame frame;
        try
        {
            frame = DaemonWireWriter.Prepare(
                DaemonFrameKind.Error, correlationId, DaemonServerErrors.Bound(error));
        }
        catch (Exception exception) when (
            exception is DaemonProtocolException or InvalidOperationException)
        {
            Teardown();
            return;
        }
        if (!TryEnqueueFrame(frame, closeAfterWrite: true, allowClosing: true))
            Teardown();
    }

    private async Task WriteLoopAsync()
    {
        var reader = _outbound.Reader;
        try
        {
            while (await reader.WaitToReadAsync(_lifetime.Token).ConfigureAwait(false))
            {
                var batch = new List<OutboundFrame>(16);
                while (batch.Count < 32 && reader.TryRead(out var item))
                    batch.Add(item);
                if (batch.Count == 0)
                    continue;
                using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(
                    _lifetime.Token);
                if (_options.WriteTimeout > TimeSpan.Zero
                    && _options.WriteTimeout != Timeout.InfiniteTimeSpan)
                {
                    batchCts.CancelAfter(_options.WriteTimeout);
                }
                var token = batchCts.Token;
                var closeAfterBatch = false;
                foreach (var item in batch)
                {
                    await _stream.WriteAsync(item.Frame.Header, token).ConfigureAwait(false);
                    await _stream.WriteAsync(item.Frame.Body, token).ConfigureAwait(false);
                    OnFrameWritten(item);
                    if (item.CloseAfterWrite)
                    {
                        closeAfterBatch = true;
                        break;
                    }
                }
                await _stream.FlushAsync(token).ConfigureAwait(false);
                if (closeAfterBatch)
                {
                    Teardown();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (Volatile.Read(ref _faulted) == 0)
                Teardown();
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or ObjectDisposedException
                or NotSupportedException)
        {
            Teardown();
        }
    }

    private void Teardown()
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0)
            return;
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        ServerStream[] streams;
        List<PendingCall> pending;
        List<TaskCompletionSource<bool>> waiters;
        lock (_gate)
        {
            streams = _streams.Values.ToArray();
            _streams.Clear();
            pending = _pending.Values.ToList();
            _pending.Clear();
            waiters = _writeWaiters.ToList();
            _writeWaiters.Clear();
            _queuedFrames = 0;
            _queuedBytes = 0;
        }
        foreach (var stream in streams)
        {
            Interlocked.Exchange(ref stream.Ended, 1);
            try
            {
                stream.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        foreach (var call in pending)
        {
            try
            {
                call.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        foreach (var waiter in waiters)
            waiter.TrySetResult(false);
        _outbound.Writer.TryComplete();
        try
        {
            _stream.Dispose();
        }
        catch (Exception exception) when (
            exception is IOException or ObjectDisposedException or SocketException)
        {
        }
        try
        {
            _socket.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        _completion.TrySetResult();
        if (Interlocked.Exchange(ref _closedReported, 1) == 0)
            _server.OnSessionClosed(this);
    }

    private uint AllocateStreamIdLocked()
    {
        for (var attempt = 0; ; attempt++)
        {
            _nextStreamId++;
            if (_nextStreamId == 0)
                _nextStreamId = 1;
            if (!_streams.ContainsKey(_nextStreamId))
                return _nextStreamId;
            if (attempt == int.MaxValue)
                throw new InvalidOperationException("No stream id is available.");
        }
    }

    private bool IsSessionShuttingDown =>
        Volatile.Read(ref _shuttingDown) != 0 || _server.IsShuttingDown;

    private enum QueueOutcome
    {
        Queued,
        Ignored,
        StreamOverflow,
        FrameTooLarge,
        ConnectionFull,
    }

    private sealed class PendingCall
    {
        private int _answered;

        internal PendingCall(uint correlationId, CancellationTokenSource cts)
        {
            CorrelationId = correlationId;
            Cts = cts;
        }

        internal uint CorrelationId { get; }

        internal CancellationTokenSource Cts { get; }

        internal bool TryMarkAnswered() => Interlocked.Exchange(ref _answered, 1) == 0;

        internal void Dispose() => Cts.Dispose();
    }

    private sealed class ServerStream
    {
        private readonly CancellationTokenSource _cts;

        internal ServerStream(DaemonConnectionSession session, uint id, bool isOperation)
        {
            Id = id;
            IsOperation = isOperation;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(session._lifetime.Token);
        }

        internal uint Id { get; }

        internal bool IsOperation { get; }

        internal CancellationToken Token => _cts.Token;

        internal int Ended;

        internal long QueuedFrames;

        internal long QueuedBytes;

        internal void Cancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private sealed record OutboundFrame(
        PreparedDaemonFrame Frame,
        ServerStream? Owner,
        TaskCompletionSource<bool>? Written,
        bool CloseAfterWrite);
}
