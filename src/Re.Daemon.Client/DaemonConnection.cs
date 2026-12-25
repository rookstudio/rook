using System.Globalization;
using System.Net.Sockets;
using System.Threading.Channels;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>Typed refusal raised while opening a connection or performing the Hello handshake.
/// <see cref="Connected"/> distinguishes a transport connect failure (the endpoint did not
/// answer) from a handshake refusal or loss after the stream was established, so status probing
/// can report <c>Listening=true</c> with an incompatible reason.</summary>
internal sealed class DaemonConnectionException : Exception
{
    internal DaemonConnectionException(ApiException error, bool connected)
        : base(error.Message, error)
    {
        Error = error;
        Connected = connected;
    }

    internal ApiException Error { get; }

    internal bool Connected { get; }
}

/// <summary>Result of one successful typed connection open and handshake.</summary>
internal sealed record DaemonConnectionOpenResult(
    DaemonConnection Connection,
    HelloRequest Request,
    HelloResponse Response,
    bool CatalogMismatch,
    bool EpochMismatch);

/// <summary>Result of a temporary probe connection attempt; <see cref="Connection"/> is null when
/// the endpoint could not be opened and <see cref="Failure"/> explains why.</summary>
internal sealed record DaemonTemporaryOpenResult(
    DaemonConnection? Connection,
    bool Connected,
    DaemonConnectionException? Failure);

/// <summary>One multiplexed typed connection: a single writer drains a bounded frame queue and a
/// single reader dispatches replies, errors, events and stream control to pending calls and
/// bounded per-stream queues. Frame serialization uses <see cref="DaemonFrameCodec"/> and the
/// source-generated context only.</summary>
internal sealed class DaemonConnection : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly HelloResponse _hello;
    private readonly int _maxInFlight;
    private readonly int _maxStreams;
    private readonly object _gate = new();
    private readonly Dictionary<uint, PendingCall> _pending = new();
    private readonly Dictionary<uint, DaemonStreamSlot> _streams = new();
    private readonly HashSet<uint> _tombstones = new();
    private readonly Channel<OutboundFrame> _outbound;
    private readonly CancellationTokenSource _connectionCts = new();
    private Task? _readerTask;
    private Task? _writerTask;
    private uint _nextCallId;
    private int _pendingCount;
    private int _queuedBytes;
    private int _faulted;
    private int _disposed;
    private ApiException? _fault;

    private DaemonConnection(Stream stream, HelloResponse hello)
    {
        _stream = stream;
        _hello = hello;
        _maxInFlight = hello.MaxInFlightCalls;
        _maxStreams = hello.MaxStreamsPerConnection;
        _outbound = Channel.CreateBounded<OutboundFrame>(
            new BoundedChannelOptions(DaemonLimits.MaxConnectionWriteQueueFrames)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false,
            });
    }

    internal HelloResponse Hello => _hello;

    internal bool IsAlive =>
        Volatile.Read(ref _faulted) == 0 && Volatile.Read(ref _disposed) == 0;

    /// <summary>Connects the transport, writes the first <see cref="HelloRequest"/>, validates the
    /// <see cref="HelloResponse"/> (wire version, API major, module contract, required capabilities
    /// and minor negotiation), and starts the reader/writer loops. Non-<c>RKD1</c> bytes, old JSON
    /// lines or EOF before a typed response map to <c>daemon.restart-required</c>.</summary>
    internal static async Task<DaemonConnectionOpenResult> OpenAsync(
        IDaemonTransport transport,
        DaemonClientOptions options,
        HelloRequest template,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(template);
        ct.ThrowIfCancellationRequested();

        var transportConnection = await ConnectTransportAsync(transport, options, ct)
            .ConfigureAwait(false);
        Stream? stream = transportConnection.Stream;
        var clientNonce = DaemonHandshake.NewNonce();
        var request = template with
        {
            Token = string.Empty,
            ClientNonce = clientNonce,
            ClientProof = DaemonHandshake.ComputeClientProof(
                transportConnection.Token,
                clientNonce),
        };
        try
        {
            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (IsFinite(options.HandshakeTimeout))
                handshakeCts.CancelAfter(options.HandshakeTimeout);
            var token = handshakeCts.Token;

            await DaemonFrameCodec.WriteFrameAsync(
                stream, DaemonFrameKind.Hello, 0, request, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
            var header = await DaemonFrameCodec.ReadHeaderAsync(stream, token).ConfigureAwait(false);
            if (header is null)
                throw new DaemonConnectionException(RestartRequiredError(), connected: true);

            HelloResponse response;
            switch (header.Value.Kind)
            {
                case DaemonFrameKind.Hello:
                    response = await DaemonFrameCodec.ReadBodyAsync(
                        stream,
                        header.Value,
                        DaemonProtocolJsonContext.Default.HelloResponse,
                        token).ConfigureAwait(false);
                    break;
                case DaemonFrameKind.Error:
                    var error = await DaemonFrameCodec.ReadBodyAsync(
                        stream,
                        header.Value,
                        DaemonProtocolJsonContext.Default.ApiError,
                        token).ConfigureAwait(false);
                    throw new DaemonConnectionException(DaemonErrors.From(error), connected: true);
                default:
                    throw new DaemonConnectionException(
                        DaemonErrors.ProtocolMismatch(
                            "The daemon's first frame was not a HelloResponse."),
                        connected: true);
            }

            ValidateHello(request, response, transportConnection.Token);
            var catalogMismatch = !DaemonHandshake.MatchesExpectedCatalog(request, response);
            var epochMismatch = !DaemonHandshake.MatchesResumeEpoch(request, response);
            var connection = new DaemonConnection(stream, response);
            stream = null;
            connection.Start();
            return new DaemonConnectionOpenResult(
                connection, request, response, catalogMismatch, epochMismatch);
        }
        catch (DaemonConnectionException)
        {
            throw;
        }
        catch (DaemonProtocolException exception)
        {
            throw MapHandshakeProtocolException(exception);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new DaemonConnectionException(
                DaemonErrors.Unavailable(
                    "The daemon did not complete the handshake in time.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["timeoutMs"] = ((long)options.HandshakeTimeout.TotalMilliseconds)
                            .ToString(CultureInfo.InvariantCulture),
                    }),
                connected: true);
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or EndOfStreamException or ObjectDisposedException)
        {
            throw new DaemonConnectionException(
                DaemonErrors.ConnectionClosed(
                    "The daemon closed the connection during the handshake."),
                connected: true);
        }
        finally
        {
            if (stream is not null)
                await DisposeStreamQuietlyAsync(stream).ConfigureAwait(false);
        }
    }

    internal async Task<DaemonReply> CallAsync(
        DaemonCall call, TimeSpan? timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        ct.ThrowIfCancellationRequested();
        EnsureCallSupported(call);
        var pending = new PendingCall();
        uint correlationId;
        lock (_gate)
        {
            ThrowIfFaultedLocked();
            if (_pendingCount >= _maxInFlight)
            {
                throw DaemonErrors.Overloaded(
                    "Too many in-flight daemon calls on this connection.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["maxInFlightCalls"] = _maxInFlight.ToString(CultureInfo.InvariantCulture),
                    });
            }
            correlationId = AllocateCorrelationLocked();
            _pending[correlationId] = pending;
            _pendingCount++;
        }
        if (!TryEnqueue(new OutboundFrame(
                DaemonFrameKind.Call, correlationId, call, EstimateFrameBytes(call))))
        {
            Abandon(correlationId, pending);
            throw DaemonErrors.Overloaded(
                "The daemon connection write queue is full.");
        }
        return await AwaitPendingAsync(pending, correlationId, timeout, ct).ConfigureAwait(false);
    }

    internal async Task<DaemonStreamHandle> OpenStreamAsync(
        DaemonCall call, DaemonStreamSlot slot, TimeSpan? timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(slot);
        ct.ThrowIfCancellationRequested();
        var pending = new PendingCall { StreamSlot = slot };
        uint correlationId;
        lock (_gate)
        {
            ThrowIfFaultedLocked();
            if (_pendingCount >= _maxInFlight)
            {
                throw DaemonErrors.Overloaded(
                    "Too many in-flight daemon calls on this connection.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["maxInFlightCalls"] = _maxInFlight.ToString(CultureInfo.InvariantCulture),
                    });
            }
            if (_streams.Count >= _maxStreams)
            {
                throw DaemonErrors.Overloaded(
                    "Too many active daemon streams on this connection.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["maxStreamsPerConnection"] = _maxStreams.ToString(CultureInfo.InvariantCulture),
                    });
            }
            correlationId = AllocateCorrelationLocked();
            _pending[correlationId] = pending;
            _pendingCount++;
        }
        if (!TryEnqueue(new OutboundFrame(
                DaemonFrameKind.Call, correlationId, call, EstimateFrameBytes(call))))
        {
            Abandon(correlationId, pending);
            throw DaemonErrors.Overloaded(
                "The daemon connection write queue is full.");
        }
        var reply = await AwaitPendingAsync(pending, correlationId, timeout, ct)
            .ConfigureAwait(false);
        if (reply is not StreamOpenedReply opened)
        {
            throw DaemonErrors.ProtocolMismatch(
                "The daemon replied to a stream-open call without a StreamOpenedReply.");
        }
        return new DaemonStreamHandle(this, opened.StreamId);
    }

    internal ValueTask CancelStreamAsync(uint streamId)
    {
        DaemonStreamSlot? slot;
        lock (_gate)
        {
            if (!_streams.Remove(streamId, out slot))
                return ValueTask.CompletedTask;
        }
        TrySendStreamCancel(streamId);
        slot.Complete();
        return ValueTask.CompletedTask;
    }

    internal void CancelStreamAfterOverflow(uint streamId)
    {
        bool removed;
        lock (_gate)
        {
            removed = _streams.Remove(streamId);
        }
        if (removed)
            TrySendStreamCancel(streamId);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Fault(DaemonErrors.ConnectionClosed("The daemon connection was closed by the client."));
        var completed = false;
        try
        {
            var tasks = new List<Task>(2);
            if (_readerTask is not null)
                tasks.Add(_readerTask);
            if (_writerTask is not null)
                tasks.Add(_writerTask);
            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks)
                    .WaitAsync(TimeSpan.FromSeconds(2))
                    .ConfigureAwait(false);
            }
            completed = true;
        }
        catch (Exception exception) when (
            exception is TimeoutException or OperationCanceledException or IOException)
        {
            // The stream is already closed; a stuck peer read is abandoned.
        }
        if (completed)
            _connectionCts.Dispose();
    }

    private void Start()
    {
        _readerTask = ReadLoopAsync();
        _writerTask = WriteLoopAsync();
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (Volatile.Read(ref _faulted) == 0 && !_connectionCts.IsCancellationRequested)
            {
                var header = await DaemonFrameCodec
                    .ReadHeaderAsync(_stream, _connectionCts.Token)
                    .ConfigureAwait(false);
                if (header is null)
                {
                    Fault(DaemonErrors.ConnectionClosed("The daemon closed the connection."));
                    return;
                }
                await DispatchFrameAsync(header.Value, _connectionCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_connectionCts.IsCancellationRequested)
        {
            Fault(DaemonErrors.ConnectionClosed("The daemon connection was closed."));
        }
        catch (DaemonProtocolException exception)
        {
            Fault(DaemonErrors.From(exception.Error));
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or ObjectDisposedException or EndOfStreamException)
        {
            Fault(DaemonErrors.ConnectionClosed("The daemon connection was lost."));
        }
        catch (Exception exception)
        {
            Fault(DaemonErrors.From(new ApiError(
                ApiErrorCodes.Failed,
                "The daemon connection failed.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                })));
        }
        finally
        {
            if (Volatile.Read(ref _faulted) == 0)
                Fault(DaemonErrors.ConnectionClosed("The daemon connection was closed."));
        }
    }

    private async Task DispatchFrameAsync(DaemonFrameHeader header, CancellationToken ct)
    {
        switch (header.Kind)
        {
            case DaemonFrameKind.Reply:
            {
                var reply = await DaemonFrameCodec.ReadBodyAsync(
                    _stream,
                    header,
                    DaemonProtocolJsonContext.Default.DaemonReply,
                    ct).ConfigureAwait(false);
                CompleteReply(header.CorrelationId, reply);
                break;
            }
            case DaemonFrameKind.Error:
            {
                var error = await DaemonFrameCodec.ReadBodyAsync(
                    _stream,
                    header,
                    DaemonProtocolJsonContext.Default.ApiError,
                    ct).ConfigureAwait(false);
                if (header.CorrelationId == 0)
                {
                    Fault(DaemonErrors.From(error));
                    return;
                }
                CompleteError(header.CorrelationId, error);
                break;
            }
            case DaemonFrameKind.Event:
            {
                var evt = await DaemonFrameCodec.ReadBodyAsync(
                    _stream,
                    header,
                    DaemonProtocolJsonContext.Default.DaemonStreamEvent,
                    ct).ConfigureAwait(false);
                DaemonStreamSlot? slot;
                lock (_gate)
                    _streams.TryGetValue(header.CorrelationId, out slot);
                slot?.Enqueue(evt, header.PayloadLength);
                break;
            }
            case DaemonFrameKind.StreamControl:
            {
                var control = await DaemonFrameCodec.ReadBodyAsync(
                    _stream,
                    header,
                    DaemonProtocolJsonContext.Default.DaemonStreamControl,
                    ct).ConfigureAwait(false);
                CompleteStream(header.CorrelationId, control);
                break;
            }
            case DaemonFrameKind.Ping:
            {
                var ping = await DaemonFrameCodec.ReadBodyAsync(
                    _stream,
                    header,
                    DaemonProtocolJsonContext.Default.PingCall,
                    ct).ConfigureAwait(false);
                TryEnqueue(new OutboundFrame(
                    DaemonFrameKind.Pong, 0, new PongReply(ping.Nonce), 64));
                break;
            }
            case DaemonFrameKind.Pong:
            {
                _ = await DaemonFrameCodec.ReadBodyAsync(
                    _stream,
                    header,
                    DaemonProtocolJsonContext.Default.PongReply,
                    ct).ConfigureAwait(false);
                break;
            }
            case DaemonFrameKind.Hello:
                Fault(DaemonErrors.ProtocolMismatch(
                    "The daemon sent an unexpected Hello frame after the handshake."));
                return;
            default:
                Fault(DaemonErrors.ProtocolMismatch("The daemon sent an unexpected frame kind."));
                return;
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var frame in _outbound.Reader
                               .ReadAllAsync(_connectionCts.Token)
                               .ConfigureAwait(false))
            {
                Interlocked.Add(ref _queuedBytes, -frame.ByteEstimate);
                using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(
                    _connectionCts.Token);
                if (IsFinite(DaemonLimits.WriteTimeout))
                    writeCts.CancelAfter(DaemonLimits.WriteTimeout);
                await DaemonFrameCodec.WriteFrameAsync(
                    _stream,
                    frame.Kind,
                    frame.CorrelationId,
                    frame.Payload,
                    writeCts.Token).ConfigureAwait(false);
                await _stream.FlushAsync(writeCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_connectionCts.IsCancellationRequested)
        {
            Fault(DaemonErrors.ConnectionClosed("The daemon connection was closed."));
        }
        catch (DaemonProtocolException exception)
        {
            Fault(DaemonErrors.From(exception.Error));
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or ObjectDisposedException
                or OperationCanceledException)
        {
            Fault(DaemonErrors.ConnectionClosed("The daemon connection was lost while writing."));
        }
    }

    private async Task<DaemonReply> AwaitPendingAsync(
        PendingCall pending, uint correlationId, TimeSpan? timeout, CancellationToken ct)
    {
        using var timeoutCts = timeout is { } limit && IsFinite(limit)
            ? new CancellationTokenSource(limit)
            : null;
        using var linked = timeoutCts is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var token = linked?.Token ?? ct;
        try
        {
            return await pending.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Abandon(correlationId, pending);
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException)
        {
            Abandon(correlationId, pending);
            var timeoutValue = timeout!.Value;
            throw DaemonErrors.Cancelled(
                $"The daemon call timed out after {timeoutValue.TotalMilliseconds:0} ms.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["timeoutMs"] = ((long)timeoutValue.TotalMilliseconds)
                        .ToString(CultureInfo.InvariantCulture),
                });
        }
    }

    private void Abandon(uint correlationId, PendingCall pending)
    {
        DaemonStreamSlot? detached = null;
        uint? streamToCancel = null;
        lock (_gate)
        {
            if (_pending.Remove(correlationId))
            {
                _pendingCount--;
                _tombstones.Add(correlationId);
            }
            else if (pending.AttachedStreamId is { } streamId
                && _streams.TryGetValue(streamId, out var slot)
                && ReferenceEquals(slot, pending.StreamSlot))
            {
                // The reply race attached the slot after the waiter stopped waiting; release the
                // registered slot and cancel the server tail so it cannot leak until connection close.
                _streams.Remove(streamId);
                pending.AttachedStreamId = null;
                detached = slot;
                streamToCancel = streamId;
            }
        }
        if (streamToCancel is { } id)
            TrySendStreamCancel(id);
        detached?.Complete();
    }

    private void CompleteReply(uint correlationId, DaemonReply reply)
    {
        PendingCall? pending = null;
        DaemonStreamSlot? slotToAttach = null;
        var duplicateStream = false;
        lock (_gate)
        {
            if (_pending.Remove(correlationId, out pending))
            {
                _pendingCount--;
                if (reply is StreamOpenedReply opened && pending.StreamSlot is { } slot)
                {
                    if (_streams.ContainsKey(opened.StreamId))
                    {
                        duplicateStream = true;
                    }
                    else
                    {
                        _streams[opened.StreamId] = slot;
                        pending.AttachedStreamId = opened.StreamId;
                        slotToAttach = slot;
                    }
                }
            }
            else
            {
                pending = null;
                _tombstones.Remove(correlationId);
            }
        }
        if (pending is null)
        {
            if (reply is StreamOpenedReply stale)
                TrySendStreamCancel(stale.StreamId);
            return;
        }
        if (duplicateStream)
        {
            pending.Fail(DaemonErrors.ProtocolMismatch(
                "The daemon reused an active stream id."));
            return;
        }
        if (slotToAttach is not null && reply is StreamOpenedReply openedReply)
            slotToAttach.Attach(this, openedReply.StreamId);
        pending.Complete(reply);
    }

    private void CompleteError(uint correlationId, ApiError error)
    {
        PendingCall? pending;
        lock (_gate)
        {
            if (!_pending.Remove(correlationId, out pending))
            {
                _tombstones.Remove(correlationId);
                return;
            }
            _pendingCount--;
        }
        pending.Fail(DaemonErrors.From(error));
    }

    private void CompleteStream(uint streamId, DaemonStreamControl control)
    {
        DaemonStreamSlot? slot;
        lock (_gate)
        {
            if (!_streams.Remove(streamId, out slot))
                return;
        }
        switch (control)
        {
            case StreamEnd:
            case StreamCancel:
                slot.Complete();
                break;
            case StreamError error:
                slot.Fail(DaemonErrors.From(error.Error));
                break;
        }
    }

    private void TrySendStreamCancel(uint streamId)
    {
        if (Volatile.Read(ref _faulted) != 0)
            return;
        TryEnqueue(new OutboundFrame(
            DaemonFrameKind.StreamControl, streamId, new StreamCancel(), 64));
    }

    private bool TryEnqueue(OutboundFrame frame)
    {
        if (Volatile.Read(ref _faulted) != 0)
            return false;
        var total = Interlocked.Add(ref _queuedBytes, frame.ByteEstimate);
        if (total > DaemonLimits.MaxConnectionWriteQueueBytes)
        {
            Interlocked.Add(ref _queuedBytes, -frame.ByteEstimate);
            return false;
        }
        if (!_outbound.Writer.TryWrite(frame))
        {
            Interlocked.Add(ref _queuedBytes, -frame.ByteEstimate);
            return false;
        }
        return true;
    }

    private void Fault(ApiException error)
    {
        List<PendingCall> pending;
        List<DaemonStreamSlot> streams;
        lock (_gate)
        {
            if (_faulted != 0)
                return;
            _faulted = 1;
            _fault = error;
            pending = new List<PendingCall>(_pending.Values);
            _pending.Clear();
            _pendingCount = 0;
            streams = new List<DaemonStreamSlot>(_streams.Values);
            _streams.Clear();
            _tombstones.Clear();
        }
        try
        {
            _connectionCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        try
        {
            _stream.Dispose();
        }
        catch (Exception exception) when (
            exception is IOException or ObjectDisposedException or SocketException)
        {
        }
        _outbound.Writer.TryComplete();
        foreach (var call in pending)
            call.Fail(error);
        foreach (var slot in streams)
            slot.Fail(error);
    }

    private void EnsureCallSupported(DaemonCall call)
    {
        if (call is ExchangeSurfaceCall or PlanSurfaceExchangeCall or SubmitSurfaceExchangeCall)
        {
            var exchangeRequest = call switch
            {
                ExchangeSurfaceCall exchange => exchange.Request,
                PlanSurfaceExchangeCall plan => plan.Request,
                _ => ((SubmitSurfaceExchangeCall)call).Request,
            };
            EnsureSurfaceFeature(
                DaemonCapabilities.SurfaceExchange,
                DaemonHandshake.SurfaceExchangeApiMinor,
                "private surface exchange");
            SurfaceExchangeRequestGuard.EnsureValid(exchangeRequest);
            return;
        }
        if (call is PlanSurfaceFormCall or SubmitSurfaceFormCall)
        {
            var formRequest = call is PlanSurfaceFormCall formPlan
                ? formPlan.Request
                : ((SubmitSurfaceFormCall)call).Request;
            EnsureSurfaceFeature(
                DaemonCapabilities.SurfaceForm,
                DaemonHandshake.SurfaceFormApiMinor,
                "surface form submission");
            SurfaceFormRequestGuard.EnsureValid(formRequest);
            return;
        }
        if (call is not (PlanSurfaceInstallCall or InstallSurfacePackageCall))
            return;
        var request = call is PlanSurfaceInstallCall planCall
            ? planCall.Request
            : ((InstallSurfacePackageCall)call).Request;
        EnsureSurfaceFeature(
            DaemonCapabilities.SurfaceInstall,
            DaemonHandshake.SurfaceInstallApiMinor,
            "surface package installation");
        if (request.Remove)
        {
            EnsureSurfaceFeature(
                DaemonCapabilities.SurfaceRemove,
                DaemonHandshake.SurfaceRemovalApiMinor,
                "explicit surface package removal");
        }
    }

    private void EnsureSurfaceFeature(
        DaemonCapabilities feature,
        int introducedApiMinor,
        string description)
    {
        if (DaemonHandshake.OffersFeature(_hello, feature, introducedApiMinor))
            return;
        throw DaemonErrors.CapabilityUnsupported(
            $"The daemon did not negotiate {description}.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = feature.ToString(),
                ["negotiatedApiMinor"] =
                    _hello.NegotiatedApiMinor.ToString(CultureInfo.InvariantCulture),
            });
    }

    private void ThrowIfFaultedLocked()
    {
        if (_faulted == 0)
            return;
        var fault = _fault;
        throw fault is null
            ? DaemonErrors.ConnectionClosed("The daemon connection is closed.")
            : DaemonErrors.From(fault.Error);
    }

    private uint AllocateCorrelationLocked()
    {
        for (var attempt = 0; ; attempt++)
        {
            _nextCallId++;
            if (_nextCallId == 0)
                _nextCallId = 1;
            if (!_pending.ContainsKey(_nextCallId) && !_tombstones.Contains(_nextCallId))
                return _nextCallId;
            if (attempt == int.MaxValue)
                throw DaemonErrors.Overloaded("No correlation id is available on this connection.");
        }
    }

    private static int EstimateFrameBytes(DaemonCall call) =>
        call is AcknowledgeResyncCall or StatusCall or StopCall or DrainCall or CancelDrainCall
            or ReloadCall
            ? 1024
            : call is ExchangeSurfaceCall or PlanSurfaceExchangeCall
                or SubmitSurfaceExchangeCall
                ? 512 * 1024
                : call is PlanSurfaceFormCall or SubmitSurfaceFormCall
                    ? 48 * 1024
                    : 16 * 1024;

    private static bool IsFinite(TimeSpan timeout) =>
        timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan;

    private static async Task<DaemonTransportConnection> ConnectTransportAsync(
        IDaemonTransport transport, DaemonClientOptions options, CancellationToken ct)
    {
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (IsFinite(options.ConnectTimeout))
            connectCts.CancelAfter(options.ConnectTimeout);
        try
        {
            return await transport.ConnectAsync(options.Paths, connectCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DaemonConnectionException(
                DaemonErrors.Unavailable(
                    $"The daemon at '{options.Paths.Endpoint}' did not accept a connection in time."),
                connected: false);
        }
        catch (ApiException exception)
        {
            throw new DaemonConnectionException(DaemonErrors.From(exception.Error), connected: true);
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or UnauthorizedAccessException)
        {
            throw new DaemonConnectionException(
                DaemonErrors.Unavailable(
                    $"The daemon at '{options.Paths.Endpoint}' is not available."),
                connected: false);
        }
    }

    private static void ValidateHello(
        HelloRequest request,
        HelloResponse response,
        string token)
    {
        if (!DaemonHandshake.VerifyServerProof(
                token,
                request.ClientNonce,
                response.ServerNonce,
                response.ServerProof))
        {
            throw new DaemonConnectionException(
                DaemonErrors.Unauthorized(
                    "The daemon endpoint did not prove possession of the run token."),
                connected: true);
        }
        if (response.WireVersion != DaemonWire.WireVersion)
        {
            throw new DaemonConnectionException(
                DaemonErrors.ProtocolMismatch(
                    "The daemon wire version is not supported by this client.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["expected"] = DaemonWire.WireVersion.ToString(CultureInfo.InvariantCulture),
                        ["actual"] = response.WireVersion.ToString(CultureInfo.InvariantCulture),
                    }),
                connected: true);
        }
        if (response.ApiMajor != ApplicationApiVersion.Major)
        {
            throw new DaemonConnectionException(
                DaemonErrors.From(new ApiError(
                    DaemonErrorCodes.ApiIncompatible,
                    "The daemon application API major version is incompatible.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["expected"] = ApplicationApiVersion.Major.ToString(CultureInfo.InvariantCulture),
                        ["actual"] = response.ApiMajor.ToString(CultureInfo.InvariantCulture),
                    })),
                connected: true);
        }
        if (!string.Equals(
                response.ModuleContractVersion,
                request.ModuleContractVersion,
                StringComparison.Ordinal))
        {
            throw new DaemonConnectionException(
                DaemonErrors.From(new ApiError(
                    DaemonErrorCodes.ModuleContractMismatch,
                    "The daemon module contract version does not match this client.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["expected"] = request.ModuleContractVersion,
                        ["actual"] = response.ModuleContractVersion,
                    })),
                connected: true);
        }
        var unsupported = DaemonHandshake.UnsupportedCapabilities(
            response.Capabilities, request.RequiredCapabilities);
        if (unsupported != DaemonCapabilities.None)
        {
            throw new DaemonConnectionException(
                DaemonErrors.From(new ApiError(
                    DaemonErrorCodes.CapabilityUnsupported,
                    "The daemon does not advertise the capabilities this client requires.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["required"] = request.RequiredCapabilities.ToString(),
                        ["server"] = response.Capabilities.ToString(),
                        ["unsupported"] = unsupported.ToString(),
                    })),
                connected: true);
        }
        if (response.ApiMinor < 0)
        {
            throw new DaemonConnectionException(
                DaemonErrors.ProtocolMismatch("The daemon advertised a negative API minor version."),
                connected: true);
        }
        var expectedMinor = DaemonHandshake.NegotiateApiMinor(
            request.ApiMinor, response.ApiMinor);
        if (response.NegotiatedApiMinor != expectedMinor)
        {
            throw new DaemonConnectionException(
                DaemonErrors.ProtocolMismatch(
                    "The daemon negotiated an unexpected API minor version.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["expected"] = expectedMinor.ToString(CultureInfo.InvariantCulture),
                        ["actual"] = response.NegotiatedApiMinor.ToString(CultureInfo.InvariantCulture),
                    }),
                connected: true);
        }
        if (response.MaxInFlightCalls <= 0
            || response.MaxStreamsPerConnection <= 0
            || response.MaxFrameBytes <= 0)
        {
            throw new DaemonConnectionException(
                DaemonErrors.ProtocolMismatch(
                    "The daemon advertised invalid connection limits."),
                connected: true);
        }
    }

    private static DaemonConnectionException MapHandshakeProtocolException(
        DaemonProtocolException exception)
    {
        if (exception.Code == DaemonErrorCodes.FrameTooLarge)
            return new DaemonConnectionException(DaemonErrors.From(exception.Error), connected: true);
        if (exception.Code == DaemonErrorCodes.ProtocolMismatch
            && exception.Error.Details is { } details
            && details.ContainsKey("actual")
            && details.ContainsKey("expected"))
        {
            return new DaemonConnectionException(DaemonErrors.From(exception.Error), connected: true);
        }
        // Non-RKD1 magic, old JSON-lines bytes, truncated headers or malformed bodies before a
        // typed reply mean the endpoint is a pre-typed daemon; never fall back to old framing.
        return new DaemonConnectionException(
            RestartRequiredError(exception.Error.Message),
            connected: true);
    }

    private static ApiException RestartRequiredError(string? reason = null) =>
        DaemonErrors.RestartRequired(
            "The running daemon speaks a pre-typed protocol; stop/restart it.",
            reason is null
                ? null
                : new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = ApiRedaction.RedactText(reason),
                });

    private static async Task DisposeStreamQuietlyAsync(Stream stream)
    {
        try
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or ObjectDisposedException or SocketException)
        {
        }
    }

    private sealed class PendingCall
    {
        private readonly TaskCompletionSource<DaemonReply> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal DaemonStreamSlot? StreamSlot { get; init; }

        // Set under the connection gate when a StreamOpenedReply registers the slot; read by
        // Abandon to cancel/remove a stream whose open waiter lost the cancellation race.
        internal uint? AttachedStreamId { get; set; }

        internal Task<DaemonReply> Task => _completion.Task;

        internal void Complete(DaemonReply reply) => _completion.TrySetResult(reply);

        internal void Fail(ApiException error) => _completion.TrySetException(error);
    }

    private readonly record struct OutboundFrame(
        DaemonFrameKind Kind,
        uint CorrelationId,
        object Payload,
        int ByteEstimate);
}
