using System.Globalization;
using System.Runtime.CompilerServices;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

public sealed partial class DaemonClient
{
    /// <inheritdoc />
    public async Task<OperationOutcome<T>?> GetOperationOutcomeAsync<T>(
        string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        return await GetOperationOutcomeCoreAsync<T>(operationId, throwWhenMissing: false, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<OperationEvent> WatchOperationAsync(
        string operationId,
        long afterSequence,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ThrowIfDisposed();
        if (afterSequence < 0)
        {
            throw DaemonErrors.From(new ApiError(
                ApiErrorCodes.ArgumentInvalid,
                "The replay sequence must not be negative."));
        }
        var lastGood = afterSequence;
        var gapReopened = false;
        var consecutiveLosses = 0;
        var terminalDelivered = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var slot = new OperationStreamSlot();
            DaemonStreamHandle handle;
            try
            {
                handle = await _manager
                    .OpenOperationStreamAsync(operationId, lastGood, slot, ct)
                    .ConfigureAwait(false);
            }
            catch (ApiException exception) when (
                IsWatchReconnectError(exception) && !ct.IsCancellationRequested)
            {
                consecutiveLosses++;
                if (consecutiveLosses > _options.ReconnectAttempts)
                    throw;
                await DelayReconnectAsync(consecutiveLosses, ct).ConfigureAwait(false);
                continue;
            }
            var reopen = false;
            var enumerator = slot.ReadAllAsync(ct).GetAsyncEnumerator(ct);
            try
            {
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (ApiException exception) when (
                        IsWatchReconnectError(exception) && !ct.IsCancellationRequested)
                    {
                        if (terminalDelivered)
                        {
                            reopen = false;
                            break;
                        }
                        consecutiveLosses++;
                        if (consecutiveLosses > _options.ReconnectAttempts)
                            throw;
                        reopen = true;
                        break;
                    }
                    if (!moved)
                        yield break;
                    var evt = enumerator.Current;
                    if (evt.Sequence <= lastGood)
                        continue;
                    if (evt.Sequence != lastGood + 1)
                    {
                        if (gapReopened)
                        {
                            throw DaemonErrors.From(new ApiError(
                                ApiErrorCodes.OperationResyncRequired,
                                "The operation stream reported a sequence gap that persisted after replay.",
                                new Dictionary<string, string>(StringComparer.Ordinal)
                                {
                                    ["expectedSequence"] = (lastGood + 1).ToString(
                                        CultureInfo.InvariantCulture),
                                    ["receivedSequence"] = evt.Sequence.ToString(
                                        CultureInfo.InvariantCulture),
                                }));
                        }
                        gapReopened = true;
                        reopen = true;
                        break;
                    }
                    gapReopened = false;
                    consecutiveLosses = 0;
                    lastGood = evt.Sequence;
                    yield return evt;
                    if (evt is OperationFinishedEvent)
                        terminalDelivered = true;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
                await handle.DisposeAsync().ConfigureAwait(false);
            }
            if (!reopen)
                yield break;
            await DelayReconnectAsync(consecutiveLosses, ct).ConfigureAwait(false);
        }
    }

    private async Task<OperationOutcome<T>?> GetOperationOutcomeCoreAsync<T>(
        string operationId, bool throwWhenMissing, CancellationToken ct)
    {
        var expected = OperationResultContracts.TryGet(typeof(T), out var contract)
            ? contract
            : new OperationResultContract(string.Empty);
        var reply = await CallAsync<OperationOutcomeReply>(
            new GetOperationOutcomeCall(operationId, expected),
            retryable: true,
            timeout: null,
            ct).ConfigureAwait(false);
        if (!reply.Found)
        {
            if (throwWhenMissing)
            {
                throw DaemonErrors.From(new ApiError(
                    ApiErrorCodes.OperationNotFound,
                    $"Operation '{operationId}' is not hosted by this daemon."));
            }
            return null;
        }
        return DaemonOperationResultCodec.Decode<T>(operationId, reply);
    }

    private OperationHandle<T> CreateHandle<T>(string operationId, bool alreadyRunning)
    {
        return new OperationHandle<T>(
            operationId,
            alreadyRunning,
            ct => GetStartedOutcomeAsync<T>(operationId, ct),
            (afterSequence, watchCt) => WatchOperationAsync(operationId, afterSequence, watchCt));
    }

    private async Task<OperationOutcome<T>> GetStartedOutcomeAsync<T>(
        string operationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var outcome = await GetOperationOutcomeCoreAsync<T>(
            operationId, throwWhenMissing: true, ct).ConfigureAwait(false);
        return outcome!;
    }

    private static bool IsWatchReconnectError(ApiException exception) =>
        exception.Error.Code is DaemonErrorCodes.ConnectionClosed or DaemonErrorCodes.Unavailable;

    private async Task DelayReconnectAsync(int consecutiveLosses, CancellationToken ct)
    {
        var delay = _manager.ReconnectDelay(consecutiveLosses);
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, ct).ConfigureAwait(false);
    }
}
