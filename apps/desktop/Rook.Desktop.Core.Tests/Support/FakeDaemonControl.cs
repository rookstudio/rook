using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Tests.Support;

internal sealed class FakeDaemonControl : IDaemonControl
{
    public Func<CancellationToken, Task<DaemonClientStatus>>? GetStatus { get; set; }
    public Func<CancellationToken, Task<DaemonLifecycle>>? Start { get; set; }
    public Func<CancellationToken, Task<DaemonLifecycle>>? EnsureRunning { get; set; }
    public Func<int, bool, CancellationToken, Task<DaemonLifecycle>>? Stop { get; set; }
    public Func<TimeSpan, CancellationToken, Task<bool>>? Drain { get; set; }
    public Func<CancellationToken, Task>? CancelDrain { get; set; }
    public Func<CancellationToken, Task<ReloadReply>>? Reload { get; set; }
    public int StatusCalls { get; private set; }
    public int StartCalls { get; private set; }
    public int EnsureCalls { get; private set; }

    public Task<DaemonClientStatus> GetStatusAsync(CancellationToken ct = default)
    {
        StatusCalls++;
        return GetStatus?.Invoke(ct)
            ?? Task.FromResult(new DaemonClientStatus(false, null, false, "unused"));
    }

    public Task<DaemonLifecycle> StartAsync(CancellationToken ct = default)
    {
        StartCalls++;
        return Start?.Invoke(ct) ?? Task.FromResult(DaemonLifecycle.NotRunning);
    }

    public Task<DaemonLifecycle> EnsureRunningAsync(CancellationToken ct = default)
    {
        EnsureCalls++;
        return EnsureRunning?.Invoke(ct) ?? Task.FromResult(DaemonLifecycle.NotRunning);
    }

    public Task<DaemonLifecycle> StopAsync(int graceSeconds = 10, bool cancelActive = false, CancellationToken ct = default) =>
        Stop?.Invoke(graceSeconds, cancelActive, ct) ?? Task.FromResult(DaemonLifecycle.NotRunning);

    public Task<bool> DrainForUpdateAsync(TimeSpan timeout, CancellationToken ct = default) =>
        Drain?.Invoke(timeout, ct) ?? Task.FromResult(false);

    public Task CancelDrainAsync(CancellationToken ct = default) =>
        CancelDrain?.Invoke(ct) ?? Task.CompletedTask;

    public Task<ReloadReply> ReloadAsync(CancellationToken ct = default) =>
        Reload?.Invoke(ct) ?? throw new NotSupportedException();
}

internal sealed class FakeResyncControl : IDesktopResyncControl
{
    public bool RequiresResync { get; set; }
    public int Acknowledged { get; private set; }

    public void AcknowledgeResync()
    {
        Acknowledged++;
        RequiresResync = false;
    }
}

internal static class TestStatus
{
    public static DaemonClientStatus Running(
        string epoch = "epoch-1",
        string generation = "gen-1",
        long revision = 0,
        bool draining = false,
        string moduleContractVersion = "4") =>
        new(
            true,
            123,
            true,
            "/tmp/rook-test.sock",
            new DaemonStatusSnapshot(
                "test",
                DaemonWire.WireVersion,
                ApplicationApiVersion.Major,
                ApplicationApiVersion.Minor,
                epoch,
                123,
                moduleContractVersion,
                generation,
                "digest-1",
                "permissive",
                revision,
                DateTimeOffset.UnixEpoch,
                0,
                1,
                0,
                draining,
                DaemonCapabilities.Queries,
                1024 * 1024,
                256,
                64,
                32,
                16));
}

internal static class TestCursor
{
    public static StateCursor From(FakeDaemonControl control, string epoch = "epoch-1") =>
        new(0, "gen-1", epoch);
}
