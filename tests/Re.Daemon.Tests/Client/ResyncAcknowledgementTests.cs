using System.Collections.Concurrent;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class ResyncAcknowledgementTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Acknowledge_resync_sends_cursor_and_updates_reconnect_expectations()
    {
        await using var daemon = new TestDaemon();
        var acks = new ConcurrentQueue<AcknowledgeResyncCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case GetSettingsCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingsReply(), ct);
                    break;
                case SetSettingCall set:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingReply(set.Key, set.Value), ct);
                    break;
                case AcknowledgeResyncCall ack:
                    acks.Enqueue(ack);
                    await connection.SendReplyAsync(
                        correlation,
                        new AcknowledgeResyncReply(
                            new StateCursor(
                                daemon.StateRevision, daemon.CatalogGeneration, daemon.Epoch),
                            daemon.CatalogDigest,
                            daemon.TrustMode),
                        ct);
                    break;
            }
        };
        await using var client = new DaemonClient(daemon.CreateOptions() with
        {
            ExpectedCatalogGeneration = "stale-generation",
            ExpectedCatalogDigest = "stale-digest",
            ExpectedTrustMode = "pinned",
        });
        await client.GetSettingsAsync().WaitAsync(Timeout);
        client.RequiresResync.Should().BeTrue();

        var cursor = new StateCursor(
            daemon.StateRevision, daemon.CatalogGeneration, daemon.Epoch);
        var acknowledged = await client.AcknowledgeResyncAsync(cursor).WaitAsync(Timeout);

        acknowledged.Cursor.Should().Be(cursor);
        acknowledged.CatalogDigest.Should().Be(daemon.CatalogDigest);
        acknowledged.TrustMode.Should().Be(daemon.TrustMode);
        acks.Should().ContainSingle().Which.Cursor.Should().Be(cursor);
        client.RequiresResync.Should().BeFalse();
        var saved = await client.SetSettingAsync("theme", "light", WriteGrant).WaitAsync(Timeout);
        saved.Value.Should().Be("light");

        daemon.CloseAllConnections();
        await client.GetSettingsAsync().WaitAsync(Timeout);

        var hellos = daemon.Hellos;
        hellos.Should().HaveCount(2);
        hellos[1].ExpectedCatalogGeneration.Should().Be(daemon.CatalogGeneration);
        hellos[1].ExpectedCatalogDigest.Should().Be(daemon.CatalogDigest);
        hellos[1].ExpectedTrustMode.Should().Be(daemon.TrustMode);
        hellos[1].ResumeDaemonEpoch.Should().Be(daemon.Epoch);
        client.RequiresResync.Should().BeFalse();
    }

    [Fact]
    public async Task Epoch_only_reconnect_mismatch_requires_resync_and_no_arg_ack_clears_it()
    {
        await using var daemon = new TestDaemon();
        var acks = new ConcurrentQueue<AcknowledgeResyncCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case GetSettingsCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingsReply(), ct);
                    break;
                case AcknowledgeResyncCall ack:
                    acks.Enqueue(ack);
                    await connection.SendReplyAsync(
                        correlation,
                        new AcknowledgeResyncReply(
                            new StateCursor(
                                daemon.StateRevision, daemon.CatalogGeneration, daemon.Epoch),
                            daemon.CatalogDigest,
                            daemon.TrustMode),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();
        await client.GetSettingsAsync().WaitAsync(Timeout);
        client.RequiresResync.Should().BeFalse();

        daemon.Epoch = "epoch-2";
        daemon.StateRevision = 9;
        daemon.CloseAllConnections();
        await client.GetSettingsAsync().WaitAsync(Timeout);

        client.RequiresResync.Should().BeTrue(
            "an epoch change invalidates cached state even when the catalog identity matches");
        var acknowledged = await client.AcknowledgeResyncAsync().WaitAsync(Timeout);
        acknowledged.Cursor.Should().Be(new StateCursor(9, daemon.CatalogGeneration, "epoch-2"));
        acks.Should().ContainSingle().Which.Cursor
            .Should().Be(new StateCursor(9, daemon.CatalogGeneration, "epoch-2"));
        client.RequiresResync.Should().BeFalse();
    }

    [Fact]
    public async Task Acknowledge_resync_server_refusal_keeps_guard_and_maps_error()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case GetSettingsCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingsReply(), ct);
                    break;
                case SetSettingCall set:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingReply(set.Key, set.Value), ct);
                    break;
                case AcknowledgeResyncCall:
                    await connection.SendErrorAsync(
                        correlation,
                        new ApiError(
                            DaemonErrorCodes.ReloadRequired,
                            "The resync cursor is stale.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["reason"] = StateResyncReasons.CatalogChanged,
                                ["actualCatalogGeneration"] = daemon.CatalogGeneration,
                            }),
                        ct);
                    break;
            }
        };
        await using var client = new DaemonClient(daemon.CreateOptions() with
        {
            ExpectedCatalogGeneration = "catalog-old",
        });
        await client.GetSettingsAsync().WaitAsync(Timeout);
        client.RequiresResync.Should().BeTrue();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(
                new StateCursor(0, "catalog-old", daemon.Epoch)));
        error.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        error.Error.Details!["reason"].Should().Be(StateResyncReasons.CatalogChanged);
        client.RequiresResync.Should().BeTrue();

        var blocked = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SetSettingAsync("theme", "light", WriteGrant));
        blocked.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
    }

    [Fact]
    public async Task Acknowledge_resync_cancellation_does_not_clear_guard_and_can_be_retried()
    {
        await using var daemon = new TestDaemon();
        var firstStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var attempt = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case GetSettingsCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingsReply(), ct);
                    break;
                case AcknowledgeResyncCall:
                    if (Interlocked.Increment(ref attempt) == 1)
                    {
                        firstStarted.TrySetResult();
                        await gate.Task.WaitAsync(ct);
                    }
                    await connection.SendReplyAsync(
                        correlation,
                        new AcknowledgeResyncReply(
                            new StateCursor(
                                daemon.StateRevision, daemon.CatalogGeneration, daemon.Epoch),
                            daemon.CatalogDigest,
                            daemon.TrustMode),
                        ct);
                    break;
            }
        };
        await using var client = new DaemonClient(daemon.CreateOptions() with
        {
            ExpectedCatalogGeneration = "catalog-old",
        });
        await client.GetSettingsAsync().WaitAsync(Timeout);
        client.RequiresResync.Should().BeTrue();
        var cursor = new StateCursor(
            daemon.StateRevision, daemon.CatalogGeneration, daemon.Epoch);

        using var cts = new CancellationTokenSource();
        var canceled = client.AcknowledgeResyncAsync(cursor, cts.Token);
        await firstStarted.Task.WaitAsync(Timeout);
        cts.Cancel();
        try
        {
            await canceled.WaitAsync(Timeout);
            Assert.Fail("Cancelling the acknowledgement wait must cancel the call.");
        }
        catch (OperationCanceledException)
        {
        }
        client.RequiresResync.Should().BeTrue(
            "cancellation abandons only the wait and never acknowledges locally");

        gate.TrySetResult();
        var acknowledged = await client.AcknowledgeResyncAsync(cursor).WaitAsync(Timeout);
        acknowledged.Cursor.Should().Be(cursor);
        client.RequiresResync.Should().BeFalse();
    }
}
