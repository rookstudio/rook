using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class ContinuityTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Snapshot_queries_expose_the_live_daemon_epoch()
    {
        await using var fixture = await ServerFixture.CreateAsync(seedModule: true);
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var snapshot = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        var epoch = snapshot.DaemonEpoch;

        var overview = await client.GetOverviewAsync().WaitAsync(Timeout);
        overview.DaemonEpoch.Should().Be(epoch);
        overview.Games.Should().OnlyContain(card => card.DaemonEpoch == epoch);
        (await client.GetGameAsync(ServerFixtureGame.GameIdValue).WaitAsync(Timeout))
            .DaemonEpoch.Should().Be(epoch);
        (await client.GetSettingsAsync().WaitAsync(Timeout)).DaemonEpoch.Should().Be(epoch);
        var detail = await client.GetModuleAsync("external-sample").WaitAsync(Timeout);
        detail.DaemonEpoch.Should().Be(epoch);
        var operations = await client.QueryOperationsAsync(new OperationsQuery())
            .WaitAsync(Timeout);
        operations.DaemonEpoch.Should().Be(epoch);
    }

    [Fact]
    public async Task Pending_prompt_summary_survives_history_trim_and_clears_after_answer_and_cancel()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            EventHistoryLimit = 4,
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        await using var client = fixture.CreateClient();
        var registered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await fixture.Server!.Launcher.Generations.Current
            .StartOperationAsync<string>(
                "prompt-summary-server",
                "prompt-summary-server",
                "Prompt summary server",
                "test.prompt-summary",
                async (context, ct) =>
                {
                    var prompt = context.PromptAsync(
                        new OperationPrompt(
                            string.Empty,
                            PromptKind.Secret,
                            "Enter secret",
                            DefaultText: "default-secret-leak"), ct);
                    for (var index = 1; index <= 12; index++)
                        context.Log("info", $"line-{index}");
                    registered.TrySetResult();
                    var answer = await prompt.WaitAsync(ct);
                    return HostedOperationOutcome<string>.Success(
                        answer.Text is { Length: > 0 } ? "ok" : "empty");
                });
        await registered.Task.WaitAsync(Timeout);

        var summary = await WaitForSummaryAsync(
            client,
            handle.OperationId,
            item => item.PendingPrompts is { Count: > 0 });
        var prompt = summary.PendingPrompts!.Should().ContainSingle().Subject;
        prompt.Kind.Should().Be(PromptKind.Secret);
        prompt.DefaultText.Should().BeNull();
        var summaryJson = JsonSerializer.Serialize(
            summary, DaemonProtocolJsonContext.Default.OperationSummary);
        summaryJson.Should().NotContain("default-secret-leak");
        var page = await client.QueryOperationsAsync(new OperationsQuery()).WaitAsync(Timeout);
        page.Items.Should().ContainSingle(item =>
            item.OperationId == handle.OperationId
            && item.PendingPrompts != null
            && item.PendingPrompts.Count == 1
            && item.PendingPrompts[0].PromptId == prompt.PromptId);

        // The prompt event has been trimmed from the retained journal, so replay from zero must
        // report resync while the summary still carries the live pending prompt.
        var replay = async () =>
        {
            await foreach (var _ in client.WatchOperationAsync(
                               handle.OperationId, 0, CancellationToken.None))
            {
            }
        };
        var replayError = await ClientTestData.CaptureApiExceptionAsync(replay);
        replayError.Error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);

        var answer = await client.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompt.PromptId, Text: "server-secret-answer")).WaitAsync(Timeout);
        answer.Accepted.Should().BeTrue();
        var afterAnswer = await WaitForSummaryAsync(
            client,
            handle.OperationId,
            item => item.PendingPrompts is { Count: 0 });
        afterAnswer.PendingPrompts.Should().NotBeNull().And.BeEmpty();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be("ok");
        var stored = await fixture.Server.Launcher.OperationStore
            .LoadAsync(handle.OperationId, CancellationToken.None);
        stored!.ResultPayload.Should().NotContain("server-secret-answer");

        // A canceled operation's pending prompt disappears with its terminal state.
        var cancelRegistered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelHandle = await fixture.Server!.Launcher.Generations.Current
            .StartOperationAsync<string>(
                "prompt-summary-cancel",
                "prompt-summary-cancel",
                "Prompt summary cancel",
                "test.prompt-cancel",
                async (context, ct) =>
                {
                    cancelRegistered.TrySetResult();
                    var promptTask = context.PromptAsync(
                        new OperationPrompt(
                            string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true),
                        ct);
                    for (var index = 1; index <= 12; index++)
                        context.Log("info", $"cancel-line-{index}");
                    _ = await promptTask.WaitAsync(ct);
                    return HostedOperationOutcome<string>.Success("answered");
                });
        await cancelRegistered.Task.WaitAsync(Timeout);
        await WaitForSummaryAsync(
            client,
            cancelHandle.OperationId,
            item => item.PendingPrompts is { Count: 1 });
        (await client.CancelOperationAsync(cancelHandle.OperationId).WaitAsync(Timeout))
            .Accepted.Should().BeTrue();
        (await cancelHandle.WaitAsync().WaitAsync(Timeout)).Status
            .Should().Be(OperationStatus.Canceled);
        var canceledSummary = await client.GetOperationAsync(cancelHandle.OperationId)
            .WaitAsync(Timeout);
        canceledSummary!.PendingPrompts.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task Restart_seals_pending_prompts_and_rejects_stale_answers()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var registered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await fixture.Server!.Launcher.Generations.Current
            .StartOperationAsync<string>(
                "prompt-summary-restart",
                "prompt-summary-restart",
                "Prompt summary restart",
                "test.prompt-restart",
                async (context, ct) =>
                {
                    registered.TrySetResult();
                    var answer = await context.PromptAsync(
                        new OperationPrompt(
                            string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true), ct);
                    return HostedOperationOutcome<string>.Success(
                        answer.Confirmed == true ? "yes" : "no");
                });
        await registered.Task.WaitAsync(Timeout);
        await using (var client = fixture.CreateClient())
        {
            var summary = await WaitForSummaryAsync(
                client,
                handle.OperationId,
                item => item.PendingPrompts is { Count: 1 });
            summary.PendingPrompts.Should().ContainSingle();
        }
        (await fixture.StopServerAsync(graceSeconds: 0, cancelActive: true)).Should().Be(0);

        await fixture.StartServerAsync();
        await using var restarted = fixture.CreateClient();
        var recovered = await restarted.GetOperationAsync(handle.OperationId).WaitAsync(Timeout);
        recovered.Should().NotBeNull();
        recovered!.Status.Should().BeOneOf(
            OperationStatus.RecoveryRequired, OperationStatus.Canceled);
        recovered.PendingPrompts.Should().NotBeNull().And.BeEmpty();
        var late = await ClientTestData.CaptureApiExceptionAsync(
            () => restarted.AnswerPromptAsync(
                handle.OperationId,
                new PromptAnswer(handle.OperationId + ":p1", Confirmed: true)));
        late.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);
    }

    [Fact]
    public async Task Acknowledge_resync_validates_cursor_epoch_and_catalog_and_clears_guard()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var transport = new FaultingDaemonTransport();
        await using var client = fixture.CreateClient(options => options with
        {
            Transport = transport,
            ExpectedCatalogGeneration = "stale-generation",
            ExpectedCatalogDigest = "stale-digest",
            ExpectedTrustMode = "pinned",
        });
        await client.GetSettingsAsync().WaitAsync(Timeout);
        client.RequiresResync.Should().BeTrue();
        var snapshot = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        var valid = new StateCursor(
            snapshot.StateRevision, snapshot.CatalogGeneration, snapshot.DaemonEpoch);

        var staleEpoch = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(
                valid with { DaemonEpoch = "old-epoch" }));
        staleEpoch.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        staleEpoch.Error.Details!["reason"].Should().Be(StateResyncReasons.EpochChanged);
        staleEpoch.Error.Details!["actualDaemonEpoch"].Should().Be(snapshot.DaemonEpoch);
        client.RequiresResync.Should().BeTrue();

        var staleCatalog = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(
                valid with { CatalogGeneration = "stale-generation" }));
        staleCatalog.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        staleCatalog.Error.Details!["reason"].Should().Be(StateResyncReasons.CatalogChanged);
        staleCatalog.Error.Details!["actualCatalogGeneration"]
            .Should().Be(snapshot.CatalogGeneration);

        var negative = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(valid with { Revision = -1 }));
        negative.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

        var overlong = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(
                valid with { DaemonEpoch = new string('e', DaemonLimits.MaxResyncCursorTokenChars + 1) }));
        overlong.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

        var ahead = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(valid with { Revision = valid.Revision + 100 }));
        ahead.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        ahead.Error.Details!["reason"].Should().Be(StateResyncReasons.CursorOutOfRange);

        var acknowledged = await client.AcknowledgeResyncAsync(valid).WaitAsync(Timeout);
        acknowledged.Cursor.Should().Be(valid);
        acknowledged.CatalogDigest.Should().Be(snapshot.CatalogDigest);
        acknowledged.TrustMode.Should().Be(snapshot.TrustMode);
        client.RequiresResync.Should().BeFalse();

        // A retained stale cursor (behind a normal domain event but still replayable) remains a
        // valid resume point and receives the authoritative current cursor.
        fixture.Server!.Launcher.Core.State.PublishDomain("test.retained");
        var retainedAck = await client.AcknowledgeResyncAsync(valid).WaitAsync(Timeout);
        retainedAck.Cursor.Revision.Should().BeGreaterThan(valid.Revision);
        retainedAck.Cursor.CatalogGeneration.Should().Be(valid.CatalogGeneration);
        retainedAck.Cursor.DaemonEpoch.Should().Be(valid.DaemonEpoch);
        client.RequiresResync.Should().BeFalse();

        var updated = await client.SetSettingAsync(
                ProductSettingKeys.UpdateChannel, "beta", WriteGrant)
            .WaitAsync(Timeout);
        updated.Value.Should().Be("beta");

        // Reconnecting after a server-validated acknowledgement must not report a spurious resync.
        transport.KillCurrent();
        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.Settings.Should().NotBeEmpty();
        client.RequiresResync.Should().BeFalse();
        var afterReconnect = await client.SetSettingAsync(
                ProductSettingKeys.UpdateChannel, "stable", WriteGrant)
            .WaitAsync(Timeout);
        afterReconnect.Value.Should().Be("stable");

        var currentSnapshot = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        var currentCursor = new StateCursor(
            currentSnapshot.StateRevision,
            currentSnapshot.CatalogGeneration,
            currentSnapshot.DaemonEpoch);
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        var rawReply = await raw.CallAsync(
            501, new AcknowledgeResyncCall(currentCursor)).WaitAsync(Timeout);
        var decoded = rawReply.Should().BeOfType<AcknowledgeResyncReply>().Subject;
        decoded.Cursor.Should().Be(currentCursor);
        decoded.CatalogDigest.Should().Be(currentSnapshot.CatalogDigest);
        decoded.TrustMode.Should().Be(currentSnapshot.TrustMode);

        var currentAck = await client.AcknowledgeResyncAsync(currentCursor).WaitAsync(Timeout);
        currentAck.Cursor.Should().Be(currentCursor);
        client.RequiresResync.Should().BeFalse();
    }

    [Fact]
    public async Task Acknowledge_resync_rejects_cursor_predating_observed_external_write()
    {
        long durableRevision = 1;
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            ExternalRevision = () => Volatile.Read(ref durableRevision),
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        await using var client = fixture.CreateClient();
        var initial = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        var initialCursor = new StateCursor(
            initial.StateRevision, initial.CatalogGeneration, initial.DaemonEpoch);

        Volatile.Write(ref durableRevision, 2);
        var stale = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(initialCursor));
        stale.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        stale.Error.Details!["reason"].Should().Be(StateResyncReasons.ExternalWrite);
        stale.Error.Details!["actualRevision"].Should().Be(
            (initial.StateRevision + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        client.RequiresResync.Should().BeTrue();

        var refreshed = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        refreshed.StateRevision.Should().Be(initial.StateRevision + 1);
        var current = new StateCursor(
            refreshed.StateRevision, refreshed.CatalogGeneration, refreshed.DaemonEpoch);
        var acknowledged = await client.AcknowledgeResyncAsync(current).WaitAsync(Timeout);
        acknowledged.Cursor.Should().Be(current);
        client.RequiresResync.Should().BeFalse();
    }

    [Fact]
    public async Task Acknowledge_resync_reply_identity_is_consistent_under_concurrent_catalog_changes()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            MaxResyncAcknowledgementsPerWindow = 100_000,
            ResyncAcknowledgementWindow = TimeSpan.FromMinutes(1),
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        var state = fixture.Server!.Launcher.Core.State;
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = 0;
        var writer = Task.Run(() =>
        {
            for (var index = 1; Volatile.Read(ref stop) == 0 && index <= 20_000; index++)
            {
                var trust = index % 2 == 0 ? "permissive" : "pinned";
                state.PublishCatalog(
                    $"gen-race-{index}", $"digest-race-{index}", trust, "4");
                started.TrySetResult();
            }
        });
        await started.Task.WaitAsync(Timeout);
        var failures = new List<string>();
        uint correlation = 1000;
        try
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var snapshot = state.Snapshot();
                var cursor = new StateCursor(
                    snapshot.Revision, snapshot.CatalogGeneration, snapshot.DaemonEpoch);
                DaemonReply reply;
                try
                {
                    reply = await raw.CallAsync(
                        ++correlation, new AcknowledgeResyncCall(cursor)).WaitAsync(Timeout);
                }
                catch (ApiException exception) when (
                    exception.Error.Code == DaemonErrorCodes.ReloadRequired)
                {
                    continue;
                }
                var acknowledged = reply.Should().BeOfType<AcknowledgeResyncReply>().Subject;
                const string Prefix = "gen-race-";
                var generation = acknowledged.Cursor.CatalogGeneration;
                if (!generation.StartsWith(Prefix, StringComparison.Ordinal)
                    || !int.TryParse(
                        generation[Prefix.Length..],
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var index))
                {
                    failures.Add($"unexpected identity generation {generation}");
                    continue;
                }
                var expectedDigest = $"digest-race-{index}";
                var expectedTrust = index % 2 == 0 ? "permissive" : "pinned";
                if (!string.Equals(
                        acknowledged.CatalogDigest, expectedDigest, StringComparison.Ordinal)
                    || !string.Equals(
                        acknowledged.TrustMode, expectedTrust, StringComparison.Ordinal))
                {
                    failures.Add(
                        $"inconsistent reply identity for {generation}: "
                        + $"{acknowledged.CatalogDigest}/{acknowledged.TrustMode}");
                }
            }
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            await writer.WaitAsync(Timeout);
        }
        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Pending_prompt_pages_and_summaries_stay_within_call_frame_limit()
    {
        const int OperationCount = 6;
        const int PromptsPerOperation = 8;
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        await using var client = fixture.CreateClient();
        var reserved = new string('\u0001', 1024);
        const string Unicode = "\"é中😀\u0002";
        var ready = new TaskCompletionSource[OperationCount];
        var handles = new List<OperationHandle<string>>(OperationCount);
        for (var operation = 0; operation < OperationCount; operation++)
        {
            var current = operation;
            ready[current] = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var handle = await fixture.Server!.Launcher.Generations.Current
                .StartOperationAsync<string>(
                    $"prompt-frame-{current:D2}",
                    $"prompt-frame-{current:D2}",
                    $"Prompt frame {current:D2}",
                    "test.prompt-frame",
                    async (context, ct) =>
                    {
                        var options = Enumerable.Range(0, 40)
                            .Select(index => new PromptOption(
                                reserved + Unicode + index, reserved + Unicode))
                            .ToArray();
                        var lines = Enumerable.Range(0, 24)
                            .Select(index => reserved + Unicode + index)
                            .ToArray();
                        var prompts = Enumerable.Range(0, PromptsPerOperation)
                            .Select(index => context.PromptAsync(
                                new OperationPrompt(
                                    string.Empty,
                                    PromptKind.Select,
                                    reserved + Unicode,
                                    DefaultText: reserved + Unicode,
                                    Options: options,
                                    DefaultIndex: 30,
                                    Lines: lines,
                                    RequiresAnswer: true), ct))
                            .ToArray();
                        ready[current].TrySetResult();
                        _ = await Task.WhenAll(prompts);
                        return HostedOperationOutcome<string>.Success("ok");
                    });
            handles.Add(handle);
        }
        await Task.WhenAll(ready.Select(item => item.Task))
            .WaitAsync(TimeSpan.FromSeconds(10));

        var page = await client.QueryOperationsAsync(
            new OperationsQuery(Page: new PageRequest(OperationCount)))
            .WaitAsync(Timeout);
        page.Items.Should().HaveCount(OperationCount);
        page.Items.Should().OnlyContain(item =>
            item.PendingPrompts != null && item.PendingPrompts.Count > 0);
        page.Items.Should().Contain(item => item.PendingPromptsTruncated);
        var pageReply = new OperationsPageReply(page);
        var pageJson = JsonSerializer.SerializeToUtf8Bytes(
            pageReply, DaemonProtocolJsonContext.Default.DaemonReply);
        pageJson.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);
        var pageFrame = DaemonWireWriter.Prepare(DaemonFrameKind.Reply, 1, pageReply);
        pageFrame.Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);

        var one = page.Items[0];
        var summaryReply = new OperationSummaryReply(one);
        var summaryJson = JsonSerializer.SerializeToUtf8Bytes(
            summaryReply, DaemonProtocolJsonContext.Default.DaemonReply);
        summaryJson.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);
        DaemonWireWriter.Prepare(DaemonFrameKind.Reply, 2, summaryReply)
            .Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);
        var startedReply = new OperationStartedReply(one.OperationId, false, one);
        var startedJson = JsonSerializer.SerializeToUtf8Bytes(
            startedReply, DaemonProtocolJsonContext.Default.DaemonReply);
        startedJson.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);
        var single = await client.GetOperationAsync(handles[0].OperationId).WaitAsync(Timeout);
        single.Should().NotBeNull();
        JsonSerializer.SerializeToUtf8Bytes(
                new OperationSummaryReply(single), DaemonProtocolJsonContext.Default.DaemonReply)
            .Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);

        foreach (var handle in handles)
            (await client.CancelOperationAsync(handle.OperationId).WaitAsync(Timeout))
                .Accepted.Should().BeTrue();
        await Task.WhenAll(handles.Select(handle =>
            handle.WaitAsync().WaitAsync(Timeout)));
    }

    [Fact]
    public async Task Acknowledge_resync_is_rate_limited_per_connection()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            MaxResyncAcknowledgementsPerWindow = 2,
            ResyncAcknowledgementWindow = TimeSpan.FromSeconds(10),
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        await using var client = fixture.CreateClient();
        var snapshot = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        var cursor = new StateCursor(
            snapshot.StateRevision, snapshot.CatalogGeneration, snapshot.DaemonEpoch);

        (await client.AcknowledgeResyncAsync(cursor).WaitAsync(Timeout)).Cursor
            .Should().Be(cursor);
        (await client.AcknowledgeResyncAsync(cursor).WaitAsync(Timeout)).Cursor
            .Should().Be(cursor);
        var limited = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(cursor));
        limited.Error.Code.Should().Be(DaemonErrorCodes.Overloaded);
        limited.Error.Details!["maxAcknowledgementsPerWindow"].Should().Be("2");
        limited.Error.Details!["retryAfterMs"].Should().NotBeNullOrWhiteSpace();
        (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();
    }

    private static async Task<OperationSummary> WaitForSummaryAsync(
        DaemonClient client,
        string operationId,
        Func<OperationSummary, bool> predicate)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            var summary = await client.GetOperationAsync(operationId);
            if (summary is not null && predicate(summary))
                return summary;
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The expected daemon operation summary was not observed.");
            await Task.Delay(10);
        }
    }
}
