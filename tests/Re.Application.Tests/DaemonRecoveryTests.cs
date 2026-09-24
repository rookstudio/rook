using FluentAssertions;
using Re.Application.Operations;

namespace Re.Application.Tests;

public sealed class DaemonRecoveryTests
{
    [Fact]
    public async Task An_interrupted_operation_is_recovered_surfaced_and_dropped_from_the_ledger()
    {
        var ledger = new FakeLedger(
            new OperationLedgerEntry("op-1", "Install play", DateTimeOffset.UtcNow.AddMinutes(-3)));
        var host = new OperationSessionHost();
        var recovered = 0;

        await DaemonRecovery.RunAsync(
            ledger, host,
            _ => { recovered++; return Task.FromResult<string?>("recovered 2 step(s)"); },
            CancellationToken.None);

        recovered.Should().Be(1);
        var listed = host.List();
        listed.Should().ContainSingle();
        listed[0].OperationId.Should().Be("op-1");
        listed[0].Status.Should().Be(OperationStatus.RecoveryRequired);
        listed[0].Stage.Should().Contain("interrupted").And.Contain("recovered 2 step(s)");
        (await ledger.LoadInflightAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_empty_ledger_skips_recovery_entirely()
    {
        var ledger = new FakeLedger();
        var host = new OperationSessionHost();
        var recovered = 0;

        await DaemonRecovery.RunAsync(
            ledger, host,
            _ => { recovered++; return Task.FromResult<string?>(null); },
            CancellationToken.None);

        recovered.Should().Be(0);
        host.List().Should().BeEmpty();
    }

    [Fact]
    public async Task A_recovery_that_throws_still_surfaces_the_operation_as_needing_attention()
    {
        var ledger = new FakeLedger(
            new OperationLedgerEntry("op-1", "Install play", DateTimeOffset.UtcNow));
        var host = new OperationSessionHost();

        await DaemonRecovery.RunAsync(
            ledger, host,
            _ => throw new InvalidOperationException("journal unreadable"),
            CancellationToken.None);

        var listed = host.List();
        listed.Should().ContainSingle();
        listed[0].Status.Should().Be(OperationStatus.RecoveryRequired);
        (await ledger.LoadInflightAsync(CancellationToken.None)).Should().BeEmpty();
    }

    private sealed class FakeLedger(params OperationLedgerEntry[] entries) : IOperationLedger
    {
        private readonly Dictionary<string, OperationLedgerEntry> _inflight =
            entries.ToDictionary(entry => entry.OperationId, StringComparer.Ordinal);

        public Task RecordStartedAsync(
            string operationId, string title, DateTimeOffset startedAt, CancellationToken ct)
        {
            _inflight[operationId] = new OperationLedgerEntry(operationId, title, startedAt);
            return Task.CompletedTask;
        }

        public Task RecordEndedAsync(string operationId, CancellationToken ct)
        {
            _inflight.Remove(operationId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OperationLedgerEntry>> LoadInflightAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OperationLedgerEntry>>(_inflight.Values.ToArray());
    }
}
