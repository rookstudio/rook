using System.Runtime.CompilerServices;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

internal static class ActionTestSupport
{
    public static readonly DateTimeOffset At = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    public static OperationBoardOptions BoardOptions(int maxLive = 32) => new()
    {
        MaxLiveSessions = maxLive,
        MaxRetainedSessions = 64,
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = 2,
        OutcomeReadTimeout = TimeSpan.FromSeconds(2),
    };

    public static OperationSummary Summary(
        string id,
        string title = "Action",
        string kind = "action",
        OperationStatus status = OperationStatus.Running,
        long lastSequence = 0) =>
        new(id, title, kind, status, 0d, null, At, null, lastSequence);

    public static OperationHandle<T> Handle<T>(
        string id,
        Func<long, CancellationToken, IAsyncEnumerable<OperationEvent>> watch,
        bool alreadyRunning = false) =>
        new(
            id,
            alreadyRunning,
            _ => throw new InvalidOperationException("WaitAsync must stay lazy."),
            watch);

    public static async IAsyncEnumerable<OperationEvent> IdleEvents(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        yield break;
    }

    public static void ConfigureIdleOperation(ScriptedApplicationApi api)
    {
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id));
        api.WatchOperation = (_, _, ct) => IdleEvents(ct);
    }
}
