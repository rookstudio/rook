using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>Owns the single multiplexed connection of one <see cref="DaemonClient"/>: lazy
/// single-flight connect, bounded backoff reconnect, replay/resync state, and the request/stream
/// entry points used by the public proxy. Domain refusals pass through unchanged; transport loss
/// is retried only for safe reads, stream opens and idempotent operation starts.</summary>
internal sealed class DaemonConnectionManager : IAsyncDisposable
{
    private readonly DaemonClientOptions _options;
    private readonly IDaemonTransport _transport;
    private readonly Func<CancellationToken, Task<DaemonLifecycle>>? _ensureRunning;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly object _gate = new();
    private readonly List<Action<ResyncRequiredEvent>> _stateWatchers = new();
    private DaemonConnection? _connection;
    private string? _knownEpoch;
    private string? _knownCatalogGeneration;
    private string? _knownCatalogDigest;
    private string? _knownTrustMode;
    private long _knownStateRevision;
    private int _needsResync;
    private IReadOnlyDictionary<string, string>? _resyncDetails;
    private int _autoStartAttempted;
    private int _disposed;

    internal DaemonConnectionManager(
        DaemonClientOptions options,
        IDaemonTransport transport,
        Func<CancellationToken, Task<DaemonLifecycle>>? ensureRunning)
    {
        _options = options;
        _transport = transport;
        _ensureRunning = ensureRunning;
    }

    internal bool RequiresResync => Volatile.Read(ref _needsResync) != 0;

    internal void AcknowledgeResync()
    {
        lock (_gate)
        {
            _needsResync = 0;
            _resyncDetails = null;
        }
    }

    // A client-initiated reload or an observed catalog event updates the expectations a later
    // reconnect Hello carries, so the client's own reconnection is not reported as a mismatch.
    internal void ObserveReload(ReloadReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        lock (_gate)
        {
            _knownCatalogGeneration = reply.CatalogGeneration;
            _knownCatalogDigest = reply.CatalogDigest;
            _knownTrustMode = reply.TrustMode;
        }
    }

    internal void ObserveStateEvent(StateEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        lock (_gate)
        {
            if (evt is CatalogChangedEvent catalog)
            {
                _knownCatalogGeneration = catalog.CatalogGeneration;
                _knownCatalogDigest = catalog.CatalogDigest;
                _knownTrustMode = catalog.TrustMode;
            }
            else if (evt is ResyncRequiredEvent { CatalogGeneration: { } generation })
            {
                _knownCatalogGeneration = generation;
            }
            if (evt.DaemonEpoch is { } epoch)
            {
                if (_knownEpoch is null
                    || !string.Equals(_knownEpoch, epoch, StringComparison.Ordinal))
                {
                    _knownStateRevision = evt.Revision;
                }
                else if (evt.Revision > _knownStateRevision)
                {
                    _knownStateRevision = evt.Revision;
                }
                _knownEpoch = epoch;
            }
            else if (evt.Revision > _knownStateRevision)
            {
                _knownStateRevision = evt.Revision;
            }
        }
    }

    internal IDisposable RegisterStateWatcher(Action<ResyncRequiredEvent> watcher)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        lock (_gate)
            _stateWatchers.Add(watcher);
        return new WatcherRegistration(this, watcher);
    }

    internal async Task<DaemonTemporaryOpenResult> TryOpenTemporaryAsync(
        CancellationToken ct)
    {
        ThrowIfDisposed();
        var template = BuildHelloRequest(includeExpectations: false);
        try
        {
            var opened = await DaemonConnection.OpenAsync(_transport, _options, template, ct)
                .ConfigureAwait(false);
            return new DaemonTemporaryOpenResult(opened.Connection, true, null);
        }
        catch (DaemonConnectionException exception)
        {
            return new DaemonTemporaryOpenResult(null, exception.Connected, exception);
        }
    }

    internal async Task<DaemonReply> CallAsync(
        DaemonCall call,
        bool retryable,
        TimeSpan? timeout,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        EnsureNotBlockedByResync(call);
        var retries = retryable ? Math.Max(0, _options.ReconnectAttempts) : 0;
        for (var attempt = 0; ; attempt++)
        {
            var connection = await EnsureConnectedAsync(ct).ConfigureAwait(false);
            EnsureNotBlockedByResync(call);
            try
            {
                return await connection.CallAsync(call, timeout, ct).ConfigureAwait(false);
            }
            catch (ApiException exception) when (
                retryable
                && exception.Error.Code == DaemonErrorCodes.ConnectionClosed
                && attempt < retries
                && !ct.IsCancellationRequested)
            {
                await ReconnectAsync(connection, ct).ConfigureAwait(false);
            }
        }
    }

    internal async Task<DaemonStreamHandle> OpenOperationStreamAsync(
        string operationId,
        long afterSequence,
        OperationStreamSlot slot,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(slot);
        return await OpenStreamAsync(
            new WatchOperationCall(operationId, afterSequence),
            slot,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
    }

    internal async Task<DaemonStreamHandle> OpenStateStreamAsync(
        StateCursor cursor,
        StateQuery? filter,
        StateStreamSlot slot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(slot);
        var handle = await OpenStreamAsync(
            new WatchStateCall(cursor, filter),
            slot,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        ClearResyncForCursor(cursor);
        return handle;
    }

    public async ValueTask DisposeAsync()
    {
        DaemonConnection? connection;
        lock (_gate)
        {
            if (_disposed != 0)
                return;
            _disposed = 1;
            connection = _connection;
            _connection = null;
            _stateWatchers.Clear();
        }
        if (connection is not null)
            await connection.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<DaemonStreamHandle> OpenStreamAsync(
        DaemonCall call,
        DaemonStreamSlot slot,
        TimeSpan? timeout,
        CancellationToken ct)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        var connection = await EnsureConnectedAsync(ct).ConfigureAwait(false);
        return await connection.OpenStreamAsync(call, slot, timeout, ct)
            .ConfigureAwait(false);
    }

    // Watch loops own the loss budget across stream drops and reopen failures; this mirrors the
    // bounded backoff used by ReconnectAsync (first reconnect is immediate, later ones double).
    internal TimeSpan ReconnectDelay(int consecutiveLosses)
    {
        if (consecutiveLosses <= 1)
            return TimeSpan.Zero;
        return BackoffDelay(consecutiveLosses - 1);
    }

    private async Task<DaemonConnection> EnsureConnectedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var existing = Volatile.Read(ref _connection);
        if (existing is { IsAlive: true })
            return existing;
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            existing = Volatile.Read(ref _connection);
            if (existing is { IsAlive: true })
                return existing;
            try
            {
                return await OpenAndSetAsync(ct).ConfigureAwait(false);
            }
            catch (ApiException exception) when (
                exception.Error.Code == DaemonErrorCodes.Unavailable && CanAutoStart)
            {
                var lifecycle = await TryAutoStartAsync(ct).ConfigureAwait(false);
                if (lifecycle == DaemonLifecycle.RestartRequired)
                {
                    throw DaemonErrors.RestartRequired(
                        "The daemon speaks an incompatible protocol; stop/restart it.");
                }
                if (lifecycle is DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning)
                    return await OpenAndSetAsync(ct).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<DaemonConnection> ReconnectAsync(
        DaemonConnection failed, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var current = Volatile.Read(ref _connection);
        if (current is not null && !ReferenceEquals(current, failed) && current.IsAlive)
            return current;
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            current = Volatile.Read(ref _connection);
            if (current is not null && !ReferenceEquals(current, failed) && current.IsAlive)
                return current;
            ApiException? last = null;
            var attempts = Math.Max(1, _options.ReconnectAttempts);
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt > 0)
                {
                    var delay = BackoffDelay(attempt);
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                try
                {
                    return await OpenAndSetAsync(ct).ConfigureAwait(false);
                }
                catch (ApiException exception) when (
                    exception.Error.Code is DaemonErrorCodes.Unavailable
                        or DaemonErrorCodes.ConnectionClosed)
                {
                    last = exception;
                    if (exception.Error.Code == DaemonErrorCodes.Unavailable && CanAutoStart)
                    {
                        var lifecycle = await TryAutoStartAsync(ct).ConfigureAwait(false);
                        if (lifecycle == DaemonLifecycle.RestartRequired)
                        {
                            throw DaemonErrors.RestartRequired(
                                "The daemon speaks an incompatible protocol; stop/restart it.");
                        }
                        if (lifecycle is DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning)
                        {
                            try
                            {
                                return await OpenAndSetAsync(ct).ConfigureAwait(false);
                            }
                            catch (ApiException retryException) when (
                                retryException.Error.Code is DaemonErrorCodes.Unavailable
                                    or DaemonErrorCodes.ConnectionClosed)
                            {
                                last = retryException;
                            }
                        }
                    }
                }
            }
            throw last ?? DaemonErrors.ConnectionClosed(
                "The daemon connection could not be re-established.");
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<DaemonConnection> OpenAndSetAsync(CancellationToken ct)
    {
        var template = BuildHelloRequest(includeExpectations: true);
        DaemonConnectionOpenResult opened;
        try
        {
            opened = await DaemonConnection.OpenAsync(_transport, _options, template, ct)
                .ConfigureAwait(false);
        }
        catch (DaemonConnectionException exception)
        {
            throw exception.Error;
        }
        Volatile.Write(ref _connection, opened.Connection);
        ApplyHello(
            opened.Request, opened.Response, opened.CatalogMismatch, opened.EpochMismatch);
        return opened.Connection;
    }

    private void ApplyHello(
        HelloRequest request,
        HelloResponse response,
        bool catalogMismatch,
        bool epochMismatch)
    {
        List<Action<ResyncRequiredEvent>>? watchers = null;
        ResyncRequiredEvent? resyncEvent = null;
        lock (_gate)
        {
            if (catalogMismatch || epochMismatch)
            {
                _needsResync = 1;
                _resyncDetails = BuildResyncDetails(request, response);
                resyncEvent = BuildMismatchResync(request, response, epochMismatch);
                watchers = new List<Action<ResyncRequiredEvent>>(_stateWatchers);
            }
            _knownEpoch = response.DaemonEpoch;
            _knownCatalogGeneration = response.CatalogGeneration;
            _knownCatalogDigest = response.CatalogDigest;
            _knownTrustMode = response.TrustMode;
            _knownStateRevision = response.StateRevision;
        }
        if (watchers is null || resyncEvent is null)
            return;
        foreach (var watcher in watchers)
            watcher(resyncEvent);
    }

    internal async Task<AcknowledgeResyncReply> AcknowledgeResyncAsync(
        StateCursor? cursor, CancellationToken ct)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        StateCursor target;
        if (cursor is null)
        {
            var connection = await EnsureConnectedAsync(ct).ConfigureAwait(false);
            StateCursor? known;
            lock (_gate)
            {
                known = !string.IsNullOrWhiteSpace(_knownEpoch)
                    && !string.IsNullOrWhiteSpace(_knownCatalogGeneration)
                    ? new StateCursor(
                        _knownStateRevision, _knownCatalogGeneration, _knownEpoch)
                    : null;
            }
            target = known ?? new StateCursor(
                connection.Hello.StateRevision,
                connection.Hello.CatalogGeneration,
                connection.Hello.DaemonEpoch);
        }
        else
        {
            target = cursor;
        }
        DaemonReply raw;
        try
        {
            raw = await CallAsync(
                new AcknowledgeResyncCall(target),
                retryable: true,
                _options.CallTimeout,
                ct).ConfigureAwait(false);
        }
        catch (ApiException exception) when (
            exception.Error.Code == DaemonErrorCodes.ReloadRequired)
        {
            lock (_gate)
            {
                _needsResync = 1;
                _resyncDetails = exception.Error.Details;
            }
            throw;
        }
        if (raw is not AcknowledgeResyncReply reply)
        {
            throw DaemonErrors.ProtocolMismatch(
                "The daemon replied to a resync acknowledgement with an unexpected reply type.");
        }
        lock (_gate)
        {
            var generationChanged = !string.Equals(
                reply.Cursor.CatalogGeneration,
                target.CatalogGeneration,
                StringComparison.Ordinal);
            _knownEpoch = reply.Cursor.DaemonEpoch;
            _knownCatalogGeneration = reply.Cursor.CatalogGeneration;
            _knownStateRevision = reply.Cursor.Revision;
            if (reply.CatalogDigest is not null)
                _knownCatalogDigest = reply.CatalogDigest;
            else if (generationChanged)
                _knownCatalogDigest = null;
            if (reply.TrustMode is not null)
                _knownTrustMode = reply.TrustMode;
            else if (generationChanged)
                _knownTrustMode = null;
            _needsResync = 0;
            _resyncDetails = null;
        }
        return reply;
    }

    private HelloRequest BuildHelloRequest(bool includeExpectations)
    {
        string? expectedGeneration = null;
        string? expectedDigest = null;
        string? expectedTrust = null;
        string? resumeEpoch = null;
        if (includeExpectations)
        {
            lock (_gate)
            {
                expectedGeneration = _knownCatalogGeneration ?? _options.ExpectedCatalogGeneration;
                expectedDigest = _knownCatalogDigest ?? _options.ExpectedCatalogDigest;
                expectedTrust = _knownTrustMode ?? _options.ExpectedTrustMode;
                resumeEpoch = _knownEpoch;
            }
        }
        return new HelloRequest(
            Token: string.Empty,
            WireVersion: DaemonWire.WireVersion,
            ApiMajor: ApplicationApiVersion.Major,
            ApiMinor: ApplicationApiVersion.Minor,
            ClientId: _options.ClientId,
            ClientVersion: _options.ClientVersion,
            ModuleContractVersion: _options.ModuleContractVersion,
            RequiredCapabilities: _options.RequiredCapabilities,
            ExpectedCatalogGeneration: expectedGeneration,
            ExpectedCatalogDigest: expectedDigest,
            ExpectedTrustMode: expectedTrust,
            ResumeDaemonEpoch: resumeEpoch);
    }

    private static ResyncRequiredEvent BuildMismatchResync(
        HelloRequest request, HelloResponse response, bool epochMismatch)
    {
        var epochChanged = epochMismatch
            || (request.ResumeDaemonEpoch is { } expectedEpoch
                && !string.Equals(expectedEpoch, response.DaemonEpoch, StringComparison.Ordinal));
        return new ResyncRequiredEvent(
            response.StateRevision,
            DateTimeOffset.UtcNow,
            epochChanged ? StateResyncReasons.EpochChanged : StateResyncReasons.CatalogChanged)
        {
            CatalogGeneration = response.CatalogGeneration,
            DaemonEpoch = response.DaemonEpoch,
        };
    }

    private static IReadOnlyDictionary<string, string> BuildResyncDetails(
        HelloRequest request, HelloResponse response)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["actualCatalogGeneration"] = response.CatalogGeneration,
            ["actualCatalogDigest"] = response.CatalogDigest,
            ["actualTrustMode"] = response.TrustMode,
            ["actualDaemonEpoch"] = response.DaemonEpoch,
        };
        if (request.ExpectedCatalogGeneration is { } expectedGeneration)
            details["expectedCatalogGeneration"] = expectedGeneration;
        if (request.ExpectedCatalogDigest is { } expectedDigest)
            details["expectedCatalogDigest"] = expectedDigest;
        if (request.ExpectedTrustMode is { } expectedTrust)
            details["expectedTrustMode"] = expectedTrust;
        if (request.ResumeDaemonEpoch is { } expectedEpoch)
            details["expectedDaemonEpoch"] = expectedEpoch;
        return details;
    }

    private void ClearResyncForCursor(StateCursor cursor)
    {
        lock (_gate)
        {
            if (_needsResync == 0
                || _knownEpoch is null
                || _knownCatalogGeneration is null)
            {
                return;
            }
            if (string.Equals(cursor.DaemonEpoch, _knownEpoch, StringComparison.Ordinal)
                && string.Equals(
                    cursor.CatalogGeneration, _knownCatalogGeneration, StringComparison.Ordinal))
            {
                _needsResync = 0;
                _resyncDetails = null;
            }
        }
    }

    private void EnsureNotBlockedByResync(DaemonCall call)
    {
        if (!DaemonCallClassification.IsMutating(call) || Volatile.Read(ref _needsResync) == 0)
            return;
        IReadOnlyDictionary<string, string>? details;
        lock (_gate)
            details = _resyncDetails;
        throw DaemonErrors.ReloadRequired(
            "The daemon catalog changed; refresh client state before mutating.",
            details is null ? null : ApiRedaction.Redact(details));
    }

    private bool CanAutoStart =>
        _options.AutoStart && _options.Launcher is not null && _ensureRunning is not null;

    private async Task<DaemonLifecycle> TryAutoStartAsync(CancellationToken ct)
    {
        if (!CanAutoStart || Interlocked.Exchange(ref _autoStartAttempted, 1) != 0)
            return DaemonLifecycle.NotRunning;
        return await _ensureRunning!(ct).ConfigureAwait(false);
    }

    private TimeSpan BackoffDelay(int attempt)
    {
        var baseMs = _options.ReconnectBaseDelay.TotalMilliseconds;
        var maxMs = _options.ReconnectMaxDelay.TotalMilliseconds;
        var factor = Math.Pow(2, Math.Max(0, attempt - 1));
        return TimeSpan.FromMilliseconds(Math.Min(baseMs * factor, maxMs));
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(DaemonClient));
    }

    private sealed class WatcherRegistration : IDisposable
    {
        private readonly DaemonConnectionManager _owner;
        private readonly Action<ResyncRequiredEvent> _watcher;
        private int _disposed;

        internal WatcherRegistration(
            DaemonConnectionManager owner, Action<ResyncRequiredEvent> watcher)
        {
            _owner = owner;
            _watcher = watcher;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            lock (_owner._gate)
                _owner._stateWatchers.Remove(_watcher);
        }
    }
}

/// <summary>Exhaustive mutating-call classification for the catalog-mismatch resync guard.
/// Every closed-union <see cref="DaemonCall"/> must be listed explicitly; an unclassified new
/// call fails closed instead of slipping past the guard, and the client guard test covers every
/// derived call type.</summary>
internal static class DaemonCallClassification
{
    internal static bool IsMutating(DaemonCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call switch
        {
            // Mutations blocked until a catalog mismatch resync is acknowledged.
            InstallModuleCall or GrantModuleUnsandboxedCall or RevokeModuleUnsandboxedCall
                or SelectTargetCall or CreateTargetCall or DeleteTargetCall
                or CreateCheckpointCall or RestoreCheckpointCall or LaunchCall
                or ApplyContentCall or ApplyDeploymentCall or IngestDeploymentCall
                or PurgeDeploymentCall or ApplyPackCall or PinPackCall or RollbackPackCall
                or CheckContentUpdateCall or ApplyContentUpdateCall or StartLoginCall
                or RefreshAccountCall or RemoveAccountCall
                or SetContentEnabledCall or ReorderContentCall or SortContentCall
                or SetContentUpdatePolicyCall or SetAccountBindingCall or SetSettingCall
                or RenameLocalIdentityCall or EditSurfaceCall or InstallSurfacePackageCall
                or SubmitSurfaceFormCall or SubmitSurfaceExchangeCall => true,
            // Reads, plans, checks, stream opens, outcome reads and daemon control calls are
            // governed by their own contracts and are not blocked by the catalog resync guard.
            GetOverviewCall or GetGameCall or GetDoctorReportCall or QueryTargetsCall
                or GetTargetCall or PlanTargetSwitchCall or QueryCheckpointsCall
                or PreviewLaunchCall or QueryContentProfilesCall or GetContentProfileCall
                or SearchContentCall or PlanContentCall or GetDeploymentStateCall
                or PlanDeploymentCall or VerifyDeploymentCall or PlanDeploymentPurgeCall
                or QueryPackGenerationsCall or CheckPackCall or PlanPackApplyCall
                or PlanPackRollbackCall or QueryContentUpdatesCall
                or PlanContentUpdateCheckCall or PlanContentUpdateCall
                or QueryAccountsCall or QueryAccountBindingsCall or QueryOperationsCall
                or GetOperationCall or CancelOperationCall or AnswerPromptCall
                or GetSettingsCall or GetSettingCall or GetLocalIdentityCall
                or GetOperationOutcomeCall or WatchOperationCall or WatchStateCall
                or QueryModulesCall or GetModuleCall or QueryModuleRegistryCall
                or QueryApplicationInstallTriggersCall
                or PlanModuleInstallCall or PlanSurfaceInstallCall
                or PlanSurfaceFormCall or PlanSurfaceExchangeCall or ExchangeSurfaceCall
                or PlanModuleUnsandboxedGrantCall or PlanModuleUnsandboxedRevokeCall
                or QueryInstanceDiagnosticsCall or GetLastInstanceDiagnosticsCall
                or ReadInstanceLogCall
                or AcknowledgeResyncCall or StatusCall or StopCall or DrainCall
                or CancelDrainCall or ReloadCall => false,
            _ => throw new InvalidOperationException(
                $"Daemon call '{call.GetType().Name}' is not classified as mutating or read-only."),
        };
    }
}
