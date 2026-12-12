using System.Text;
using FluentAssertions;
using Re.Application;
using Re.Application.Operations;
using Re.Testing;

namespace Re.Application.Tests;

/// <summary>Command execution belongs to this daemon alone: a session spawns the launcher core,
/// parses its machine stream and publishes sequence-numbered frames that a watcher can replay and
/// tail. These exercise the round trip over a real Unix domain socket against a scripted core, so
/// process spawning, stdio plumbing, prompt delivery, cancellation and the merged ledger are all
/// proven the way the desktop drives them.</summary>
public sealed class DaemonCommandTests
{
    [Fact]
    public async Task Run_command_returns_the_parsed_envelope()
    {
        await using var rig = await Rig.StartAsync(
            "#!/bin/sh\n"
            + "printf '%s' '{\"status\":\"Failure\",\"exitCode\":3,\"data\":{"
            + "\"succeeded\":false,\"fields\":["
            + "{\"label\":\"Error\",\"value\":\"Instance is missing.\"},"
            + "{\"label\":\"Next\",\"value\":\"rl minecraft play\"}],"
            + "\"payload\":{\"id\":\"main\"},\"healthy\":true}}'\n"
            + "exit 3\n");

        var frames = await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            Argv: ["fail"],
            MachineReadable: true,
            PromptStream: false,
            Wait: true,
            TimeoutSeconds: 30));

        var result = frames.Should()
            .ContainSingle(frame => frame.Type == DaemonFrame.ResultKind)
            .Which.Command!;
        result.Succeeded.Should().BeFalse();
        result.Fields.Should().Contain(field =>
            field.Label == "Error" && field.Value == "Instance is missing.");
        result.Error.Should().Contain("Instance is missing.").And.Contain("rl minecraft play");
        result.PayloadJson.Should().Be("{\"id\":\"main\"}");
        result.DataJson.Should().Contain("\"healthy\":true");
        result.ExitCode.Should().Be(3);
        frames[^1].Type.Should().Be(DaemonFrame.FinishedKind);
        frames[^1].Status.Should().Be("failed");
    }

    [Fact]
    public async Task A_started_command_streams_logs_progress_result_and_finished_in_sequence()
    {
        await using var rig = await Rig.StartAsync(
            "#!/bin/sh\n"
            + "echo 'Open: https://example.invalid and enter FAKE-CODE' >&2\n"
            + "echo '{\"type\":\"progress\",\"stageKey\":\"download\",\"stage\":\"Downloading\","
            + "\"fraction\":0.5,\"completedFiles\":4,\"totalFiles\":10}' >&2\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{"
            + "\"succeeded\":true,\"fields\":[{\"label\":\"Instance\",\"value\":\"main\"}]}}'\n");

        var ack = await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-1",
            Argv: ["fake"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));
        ack.Should().ContainSingle().Which.OperationId.Should().Be("command-1");

        var frames = await rig.WatchAsync("command-1", 0);
        frames[0].Type.Should().Be(DaemonFrame.Ack);
        var events = frames.Skip(1).ToArray();
        events.Select(frame => frame.Sequence).Should().OnlyHaveUniqueItems();
        events.Select(frame => frame.Sequence).Should().BeInAscendingOrder();
        events.Should().Contain(frame =>
            frame.Type == DaemonFrame.LogKind && frame.Message!.Contains("FAKE-CODE"));
        var progress = events
            .Where(frame => frame.Type == DaemonFrame.ProgressKind
                && frame.CommandProgress is not null)
            .Should().ContainSingle().Which.CommandProgress!;
        progress.Stage.Should().Be("Downloading");
        progress.Fraction.Should().Be(0.5);
        events.Should().Contain(frame =>
            frame.Type == DaemonFrame.ResultKind && frame.Command!.Succeeded);
        events[^1].Type.Should().Be(DaemonFrame.FinishedKind);
        events[^1].Status.Should().Be("succeeded");

        var listed = await rig.ListAsync();
        var summary = listed.Should().ContainSingle(op => op.OperationId == "command-1").Which;
        summary.Status.Should().Be("succeeded");
        summary.LastSequence.Should().Be(events[^1].Sequence);
        summary.Title.Should().Be("rl fake");
    }

    [Fact]
    public async Task Watch_replays_after_sequence_without_duplicates()
    {
        await using var rig = await Rig.StartAsync(
            "#!/bin/sh\n"
            + "echo 'first' >&2\n"
            + "echo '{\"type\":\"progress\",\"stage\":\"Working\",\"fraction\":0.4}' >&2\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-replay",
            Argv: ["fake"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));
        var all = (await rig.WatchAsync("command-replay", 0)).Skip(1).ToArray();
        var after = all.First(frame => frame.Type == DaemonFrame.ResultKind).Sequence - 1;

        var replayed = (await rig.WatchAsync("command-replay", after)).Skip(1).ToArray();

        replayed.Select(frame => frame.Sequence).Should()
            .BeEquivalentTo(all.Where(frame => frame.Sequence > after)
                .Select(frame => frame.Sequence));
        replayed.Should().NotContain(frame => frame.Type == DaemonFrame.LogKind);
        replayed[^1].Type.Should().Be(DaemonFrame.FinishedKind);
    }

    [Fact]
    public async Task Watch_of_an_unknown_operation_is_a_not_found_code()
    {
        await using var rig = await Rig.StartAsync("#!/bin/sh\nexit 0\n");

        var frames = await rig.WatchAsync("ghost", 0);

        frames.Should().ContainSingle().Which.Code.Should().Be(DaemonErrorCode.NotFound);
    }

    [Fact]
    public async Task A_prompt_round_trips_and_a_stale_id_is_refused()
    {
        await using var rig = await Rig.StartAsync(
            "#!/bin/sh\n"
            + "printf '%s\\n' '{\"type\":\"prompt\",\"id\":\"p1\",\"kind\":\"ask\","
            + "\"label\":\"Name\",\"requiresAnswer\":true}' >&2\n"
            + "IFS= read -r answer\n"
            + "printf 'ANSWER:%s\\n' \"$answer\" >&2\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-prompt",
            Argv: ["prompt"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));

        var prompt = await rig.FirstFrameAsync("command-prompt", DaemonFrame.PromptKind);
        prompt.Prompt!.PromptId.Should().Be("p1");
        prompt.Prompt.Kind.Should().Be("ask");
        prompt.Prompt.Label.Should().Be("Name");
        prompt.Prompt.RequiresAnswer.Should().BeTrue();

        var stale = await rig.AnswerAsync("command-prompt", "other", "wrong");
        stale.Accepted.Should().BeFalse();

        var accepted = await rig.AnswerAsync("command-prompt", "p1", "Steve");
        accepted.Accepted.Should().BeTrue();

        var frames = await rig.WatchAsync("command-prompt", prompt.Sequence);
        frames.Should().Contain(frame => frame.Type == DaemonFrame.LogKind
            && frame.Message!.StartsWith("ANSWER:")
            && frame.Message.Contains("promptAnswer")
            && frame.Message.Contains("Steve"));
        frames[^1].Status.Should().Be("succeeded");
    }

    [Fact]
    public async Task Cancel_kills_the_child_and_reports_cancelled()
    {
        await using var rig = await Rig.StartAsync("#!/bin/sh\nsleep 30\n");
        await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-cancel",
            Argv: ["sleep"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));
        await rig.FirstFrameAsync("command-cancel", DaemonFrame.LogKind);

        var canceled = await rig.CancelAsync("command-cancel");

        canceled.Should().BeTrue();
        var frames = await rig.WatchAsync("command-cancel", 0);
        frames[^1].Type.Should().Be(DaemonFrame.FinishedKind);
        frames[^1].Status.Should().Be("cancelled");
        frames[^1].ErrorText.Should().Contain("Cancelled by the person");
        (await rig.ListAsync()).Should()
            .ContainSingle(op => op.OperationId == "command-cancel")
            .Which.Status.Should().Be("cancelled");
    }

    [Fact]
    public async Task Terminal_sessions_survive_a_host_restart_and_attach_replays()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"re-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var executable = Path.Combine(directory, "rl");
        await File.WriteAllTextAsync(
            executable,
            "#!/bin/sh\n"
            + "echo 'history log' >&2\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                executable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var store = new RecordingHistoryStore();
        await using (var host = new CommandSessionHost(
            executable, new OperationEventHub(), history: store))
        {
            host.Start("command-history", ["fake"], TimeSpan.FromSeconds(10));
            var entry = await store.WaitAsync(TimeSpan.FromSeconds(5));
            entry.OperationId.Should().Be("command-history");
            entry.Status.Should().Be(OperationStatus.Succeeded);
            entry.Error.Should().BeEmpty();
            entry.Frames.Should().Contain(frame => frame.Type == DaemonFrame.LogKind);
            entry.Frames.Should().Contain(frame => frame.Type == DaemonFrame.ResultKind);
            entry.Frames.Should().Contain(frame => frame.Type == DaemonFrame.FinishedKind);
        }

        var restartedEvents = new OperationEventHub();
        await using var restored = new CommandSessionHost(
            executable, restartedEvents, history: store);
        await restored.RestoreHistoryAsync(CancellationToken.None);

        var listed = restored.List().Should()
            .ContainSingle(snapshot => snapshot.OperationId == "command-history")
            .Which;
        listed.Status.Should().Be(OperationStatus.Succeeded);
        listed.Label.Should().Be("rl fake");
        restored.Contains("command-history").Should().BeTrue();
        restored.IsFinished("command-history").Should().BeTrue();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var replayed = new List<DaemonFrame>();
        await foreach (var frame in restartedEvents.Subscribe(
            "command-history", 0, timeout.Token))
            replayed.Add(frame);

        replayed.Should().Contain(frame => frame.Type == DaemonFrame.LogKind);
        replayed.Should().Contain(frame => frame.Type == DaemonFrame.ResultKind);
        replayed[^1].Type.Should().Be(DaemonFrame.FinishedKind);
        replayed[^1].Status.Should().Be("succeeded");
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task An_unfinished_command_session_is_recovered_as_recovery_required()
    {
        var (directory, executable) = await WriteExecutableAsync("#!/bin/sh\nsleep 30\n");
        var ledger = new StoreOperationLedger(new InMemoryStore());
        var crashed = CommandSessionHost.WithLedger(
            executable, new OperationEventHub(), ledger: ledger);
        try
        {
            crashed.Start("command-interrupted", ["sleep"], TimeSpan.FromSeconds(30));
            await WaitUntilAsync(
                async () => (await ledger.LoadInflightAsync(CancellationToken.None))
                    .Any(entry => entry.OperationId == "command-interrupted"
                        && entry.Kind == OperationKind.Command),
                "the started command never reached the ledger");

            // The daemon process dies without reaching a terminal: disposing the host stops the
            // child but deliberately publishes no terminal, leaving only the ledger row.
            await crashed.DisposeAsync();

            var events = new OperationEventHub();
            await using var restarted = CommandSessionHost.WithLedger(
                executable, events, ledger: ledger);
            var kernel = new OperationSessionHost();
            await DaemonRecovery.RunAsync(
                ledger,
                kernel,
                _ => Task.FromResult<string?>(null),
                CancellationToken.None,
                restarted);

            var recovered = restarted.List().Should()
                .ContainSingle(snapshot => snapshot.OperationId == "command-interrupted").Which;
            recovered.Status.Should().Be(OperationStatus.RecoveryRequired);
            recovered.Stage.Should().Contain("interrupted by a daemon restart");
            restarted.Contains("command-interrupted").Should().BeTrue();
            restarted.IsFinished("command-interrupted").Should().BeTrue();
            kernel.List().Should().BeEmpty();
            (await ledger.LoadInflightAsync(CancellationToken.None)).Should().BeEmpty();

            // A watcher and an attacher both find the recovered row rather than not-found.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var frames = new List<DaemonFrame>();
            await foreach (var frame in events.Subscribe(
                "command-interrupted", 0, timeout.Token))
                frames.Add(frame);
            frames.Should().ContainSingle().Which.Type.Should()
                .Be(DaemonFrame.FinishedKind);
            frames[0].Status.Should().Be("recovery-required");
            frames[0].ErrorText.Should().Contain("interrupted by a daemon restart");
        }
        finally
        {
            await crashed.DisposeAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_completed_command_stays_terminal_and_is_not_recovered_as_unfinished()
    {
        var (directory, executable) = await WriteExecutableAsync(
            "#!/bin/sh\nprintf '%s' "
            + "'{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        var ledger = new StoreOperationLedger(new InMemoryStore());
        var history = new RecordingHistoryStore();
        await using (var host = CommandSessionHost.WithLedger(
            executable, new OperationEventHub(), history: history, ledger: ledger))
        {
            host.Start("command-done", ["fake"], TimeSpan.FromSeconds(10));
            var saved = await history.WaitAsync(TimeSpan.FromSeconds(5));
            saved.Status.Should().Be(OperationStatus.Succeeded);
            await WaitUntilAsync(
                async () => (await ledger.LoadInflightAsync(CancellationToken.None)).Count == 0,
                "the completed command left an in-flight row");
            host.IsFinished("command-done").Should().BeTrue();
        }

        // Simulate a crash landing between the terminal history write and the row delete: the
        // stale row must not resurrect the completed command as recovery-required.
        await ledger.RecordCommandStartedAsync(
            "command-done", "rl fake", DateTimeOffset.UtcNow, CancellationToken.None);

        var events = new OperationEventHub();
        await using var restarted = CommandSessionHost.WithLedger(
            executable, events, history: history, ledger: ledger);
        await restarted.RestoreHistoryAsync(CancellationToken.None);
        var kernel = new OperationSessionHost();
        await DaemonRecovery.RunAsync(
            ledger,
            kernel,
            _ => Task.FromResult<string?>(null),
            CancellationToken.None,
            restarted);

        var snapshot = restarted.List().Should()
            .ContainSingle(candidate => candidate.OperationId == "command-done").Which;
        snapshot.Status.Should().Be(OperationStatus.Succeeded);
        snapshot.Stage.Should().BeNull();
        kernel.List().Should().BeEmpty();
        (await ledger.LoadInflightAsync(CancellationToken.None)).Should().BeEmpty();

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task List_merges_command_and_kernel_operations_newest_first()
    {
        await using var rig = await Rig.StartAsync(
            "#!/bin/sh\nsleep 0.3\nprintf '%s' "
            + "'{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        await rig.SendAsync(new DaemonRequest(DaemonProtocol.Submit, Kind: "echo"));
        await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-merged",
            Argv: ["fake"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));
        await rig.WatchAsync("command-merged", 0);

        var listed = await rig.ListAsync();

        listed.Select(op => op.OperationId).Should()
            .BeEquivalentTo(["echo", "command-merged"]);
        listed.Should().OnlyContain(op => op.Status == op.Status.ToLowerInvariant());
        listed.Should().OnlyContain(op => op.StartedAtUnixMs > 0 && op.LastSequence > 0);
    }

    [Fact]
    public async Task Live_sessions_are_capped_at_eight_and_the_cap_frees_on_cancel()
    {
        await using var rig = await Rig.StartAsync("#!/bin/sh\nsleep 30\n");
        for (var index = 0; index < CommandSessionHost.MaxLiveSessions; index++)
        {
            var ack = await rig.SendAsync(new DaemonRequest(
                DaemonProtocol.Command,
                OperationId: $"command-{index}",
                Argv: ["sleep"],
                MachineReadable: true,
                PromptStream: true,
                Wait: false,
                TimeoutSeconds: 30));
            ack.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);
        }

        var refused = await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-9",
            Argv: ["sleep"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));
        refused.Should().ContainSingle().Which.Code.Should()
            .Be(DaemonErrorCode.ResourceExhausted);
        refused[0].Message.Should().Contain("at most 8");

        (await rig.CancelAsync("command-0")).Should().BeTrue();
        await rig.WatchAsync("command-0", 0);
        var replacement = await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-9",
            Argv: ["sleep"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));
        replacement.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);
        for (var index = 1; index <= 9; index++)
            await rig.CancelAsync($"command-{index}");
    }

    [Fact]
    public async Task Run_command_reports_a_deadline_while_the_ledger_hosts_nothing()
    {
        await using var rig = await Rig.StartAsync("#!/bin/sh\nsleep 30\n");

        var frames = await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            Argv: ["slow"],
            MachineReadable: true,
            Wait: true,
            TimeoutSeconds: 1));

        var error = frames.Should().ContainSingle().Which;
        error.Type.Should().Be(DaemonFrame.Error);
        error.Code.Should().Be(DaemonErrorCode.DeadlineExceeded);
        (await rig.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public void The_envelope_parser_mirrors_the_core_contract()
    {
        var success = CommandEnvelope.Parse(
            """
            {"status":"Success","exitCode":0,"data":{
              "succeeded":true,
              "fields":[{"label":"Instance","value":"main"}],
              "payload":{"id":"main"},
              "payloadType":"SampleView",
              "schemaVersion":3,
              "healthy":true}}
            """,
            string.Empty,
            0);
        success.Succeeded.Should().BeTrue();
        success.Fields.Should().ContainSingle().Which.Value.Should().Be("main");
        success.PayloadJson.Should().Be("{\"id\":\"main\"}");
        success.DataJson.Should().Contain("\"healthy\":true");
        success.PayloadType.Should().Be("SampleView");
        success.SchemaVersion.Should().Be(3);
        success.ExitCode.Should().Be(0);
        success.Diagnostics.Should().BeEmpty();

        var refusal = CommandEnvelope.Parse(
            """
            {"status":"Failure","exitCode":1,"data":{"succeeded":false,
              "fields":[
                {"label":"Error code","value":"INSTANCE_MISSING"},
                {"label":"Error","value":"Instance is missing."},
                {"label":"Next","value":"rl minecraft play \"my world\""}]}}
            """,
            string.Empty,
            1);
        refusal.Succeeded.Should().BeFalse();
        refusal.Error.Should().Contain("Instance is missing.").And.Contain("rl minecraft play");
        refusal.ExitCode.Should().Be(1);
        var diagnostic = refusal.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Code.Should().Be("INSTANCE_MISSING");
        diagnostic.Message.Should().Be("Instance is missing.");
        diagnostic.Next.Should().Equal("minecraft", "play", "my world");

        var explicitDiagnostics = CommandEnvelope.Parse(
            """
            {"status":"Failure","exitCode":4,"data":{"succeeded":false,"diagnostics":[
              {"code":"MODULE_REJECTED","severity":"warning","message":"The module is not trusted.",
               "hint":"Run the audit first.","next":["module","audit"]}]}}
            """,
            string.Empty,
            4);
        var explicitDiagnostic = explicitDiagnostics.Diagnostics.Should().ContainSingle().Which;
        explicitDiagnostic.Code.Should().Be("MODULE_REJECTED");
        explicitDiagnostic.Severity.Should().Be("warning");
        explicitDiagnostic.Hint.Should().Be("Run the audit first.");
        explicitDiagnostic.Next.Should().Equal("module", "audit");

        var structured = CommandEnvelope.Parse(
            """
            {"status":"Failure","exitCode":1,"data":{"succeeded":false,
              "error":{"code":"launch.not-trusted","message":"Sign the module.",
                       "next":"rl module verify hytale","details":{"module":"hytale"}}}}
            """,
            string.Empty,
            1);
        var structuredDiagnostic = structured.Diagnostics.Should().ContainSingle().Which;
        structuredDiagnostic.Code.Should().Be("launch.not-trusted");
        structuredDiagnostic.Message.Should().Be("Sign the module.");
        structuredDiagnostic.Next.Should().Equal("module", "verify", "hytale");
        structuredDiagnostic.Details.Should().ContainKey("module").WhoseValue.Should().Be("hytale");

        var notJson = CommandEnvelope.Parse("not json", "boom", 2);
        notJson.Succeeded.Should().BeFalse();
        notJson.Error.Should().Contain("did not return JSON").And.Contain("boom");
        notJson.ExitCode.Should().Be(2);

        var noData = CommandEnvelope.Parse("{\"status\":\"Success\"}", string.Empty, 1);
        noData.Succeeded.Should().BeFalse();
        noData.DataJson.Should().BeEmpty();
        noData.ExitCode.Should().Be(1);
    }

    [Fact]
    public void Output_caps_keep_the_newest_bytes_and_lines()
    {
        var tail = new CommandSessionHost.ByteTail(8);
        tail.Append(Encoding.ASCII.GetBytes("0123456789abcdef"));
        tail.Append(Encoding.ASCII.GetBytes("XY"));
        Encoding.ASCII.GetString(tail.ToArray()).Should().Be("abcdefXY");

        var lines = new CommandSessionHost.BoundedLines(1024);
        for (var index = 0; index < 100; index++)
            lines.Push($"line-{index:000}:{new string('y', 80)}");
        var joined = lines.Joined();
        joined.Should().Contain("line-099");
        joined.Should().NotContain("line-000");
        joined.Length.Should().BeLessThanOrEqualTo(1024 + 100);

        var json = """{"type":"progress","stage":"Downloading","fraction":0.42,"completedFiles":4,"totalFiles":10}""";
        var progress = CommandSessionHost.ParseProgress(json);
        progress.Should().NotBeNull();
        progress!.Stage.Should().Be("Downloading");
        progress.Fraction.Should().Be(0.42);
        progress.TotalFiles.Should().Be(10);
        CommandSessionHost.ParseProgress("plain stderr").Should().BeNull();
        CommandSessionHost.ParseProgress("""{"type":"other"}""").Should().BeNull();

        var prompt = CommandSessionHost.ParsePrompt(
            """{"type":"prompt","id":"p1","kind":"select","label":"Loader","options":["vanilla","fabric"],"defaultIndex":1,"requiresAnswer":true}""");
        prompt.Should().NotBeNull();
        prompt!.PromptId.Should().Be("p1");
        prompt.Options.Should().Equal("vanilla", "fabric");
        prompt.DefaultIndex.Should().Be(1);
        prompt.RequiresAnswer.Should().BeTrue();
        CommandSessionHost.ParsePrompt("""{"type":"progress"}""").Should().BeNull();
    }

    [Fact]
    public async Task An_oversized_stderr_line_is_truncated_before_decode()
    {
        var payload = Encoding.UTF8.GetBytes(new string('x', 200_000) + "\nnext\n");
        using var stream = new MemoryStream(payload);
        var lines = new CommandSessionHost.BoundedLines(1024);
        var seen = new List<string>();

        await CommandSessionHost.ReadBoundedLinesAsync(
            stream, lines, seen.Add, maxLineBytes: 64);

        seen.Should().HaveCount(2);
        seen[0].Length.Should().Be(64);
        seen[1].Should().Be("next");
        lines.Joined().Should().Contain("next");
    }

    [Fact]
    public async Task A_reused_kernel_id_reopens_its_event_history_with_monotonic_sequences()
    {
        await using var rig = await Rig.StartAsync("#!/bin/sh\nexit 0\n");
        await rig.SendAsync(new DaemonRequest(DaemonProtocol.Submit, Kind: "echo"));
        var first = (await rig.ListAsync()).Should()
            .ContainSingle(op => op.OperationId == "echo").Which;
        first.LastSequence.Should().BeGreaterThan(0);

        await rig.SendAsync(new DaemonRequest(DaemonProtocol.Submit, Kind: "echo"));

        var frames = (await rig.WatchAsync("echo", first.LastSequence)).Skip(1).ToArray();
        frames.Should().NotBeEmpty();
        frames.Should().OnlyContain(frame => frame.Sequence > first.LastSequence);
        frames[^1].Type.Should().Be(DaemonFrame.FinishedKind);
        frames[^1].Status.Should().Be("succeeded");
    }

    [Fact]
    public async Task The_child_is_invoked_with_the_machine_flags_before_argv()
    {
        await using var rig = await Rig.StartAsync(
            "#!/bin/sh\n"
            + "echo \"ARGS:$*\" >&2\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        await rig.SendAsync(new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: "command-flags",
            Argv: ["doctor"],
            MachineReadable: true,
            PromptStream: true,
            Wait: false,
            TimeoutSeconds: 30));

        var frames = await rig.WatchAsync("command-flags", 0);

        frames.Should().Contain(frame => frame.Type == DaemonFrame.LogKind
            && frame.Message == "ARGS:--json --no-color doctor");
    }

    [Fact]
    public async Task The_wire_frame_names_the_finished_error_exactly_as_the_edge_reads_it()
    {
        var stream = new MemoryStream();
        await DaemonProtocol.WriteAsync(
            stream,
            new DaemonFrame(
                DaemonFrame.FinishedKind,
                Status: "failed",
                ErrorText: "boom",
                ExitCode: 1,
                Sequence: 4),
            CancellationToken.None);
        var json = Encoding.UTF8.GetString(stream.ToArray());

        json.Should().Contain("\"type\":\"finished\"");
        json.Should().Contain("\"error\":\"boom\"");
        json.Should().NotContain("errorText");
        json.Should().Contain("\"sequence\":4");
    }

    private static async Task<(string Directory, string Executable)> WriteExecutableAsync(
        string script)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), $"re-command-ledger-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var executable = Path.Combine(directory, "rl");
        await File.WriteAllTextAsync(executable, script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                executable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return (directory, executable);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string message)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!await condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException(message);
            await Task.Delay(25);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly string _directory;

        private Rig(string socket, string directory, DaemonServer server)
        {
            Socket = socket;
            _directory = directory;
            ServeLoop = Task.Run(() => server.RunAsync(socket, _cts.Token));
        }

        public string Socket { get; }
        public Task ServeLoop { get; }

        public static async Task<Rig> StartAsync(string script)
        {
            var directory = Path.Combine(
                Path.GetTempPath(), $"re-command-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            var executable = Path.Combine(directory, "rl");
            await File.WriteAllTextAsync(executable, script);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(
                    executable,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var socket = Path.Combine(directory, "daemon.sock");
            var events = new OperationEventHub();
            var kernel = new OperationSessionHost(events: events);
            var commands = new CommandSessionHost(executable, events);
            var rig = new Rig(
                socket, directory, new DaemonServer(kernel, Resolve, events, commands));
            await WaitListeningAsync(socket);
            return rig;
        }

        public async Task<IReadOnlyList<DaemonFrame>> SendAsync(DaemonRequest request)
        {
            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(Socket, request, _cts.Token))
                frames.Add(frame);
            return frames;
        }

        public async Task<IReadOnlyList<DaemonFrame>> WatchAsync(
            string operationId, long afterSequence)
        {
            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(
                Socket,
                new DaemonRequest(
                    DaemonProtocol.Watch, Id: operationId, AfterSequence: afterSequence),
                _cts.Token))
                frames.Add(frame);
            return frames;
        }

        public async Task<DaemonFrame> FirstFrameAsync(string operationId, string type)
        {
            await foreach (var frame in DaemonClient.SendAsync(
                Socket, new DaemonRequest(DaemonProtocol.Watch, Id: operationId), _cts.Token))
            {
                if (frame.Type == type)
                    return frame;
            }
            throw new TimeoutException($"no {type} frame arrived for '{operationId}'");
        }

        public async Task<DaemonFrame> AnswerAsync(
            string operationId, string promptId, string text)
        {
            var frames = await SendAsync(new DaemonRequest(
                DaemonProtocol.Answer,
                Id: operationId,
                PromptId: promptId,
                Text: text));
            return frames.Should().ContainSingle().Which;
        }

        public async Task<bool> CancelAsync(string operationId)
        {
            var frames = await SendAsync(new DaemonRequest(DaemonProtocol.Cancel, Id: operationId));
            return frames.Count > 0 && frames[0].Type == DaemonFrame.Ack;
        }

        public async Task<IReadOnlyList<DaemonOpSummary>> ListAsync()
        {
            var frames = await SendAsync(new DaemonRequest(DaemonProtocol.List));
            return frames.Should().ContainSingle().Which.Ops!;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try
            {
                await ServeLoop;
            }
            catch (OperationCanceledException)
            {
                // Expected when the rig tears the serve loop down.
            }
            _cts.Dispose();
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // A killed child may still be closing its files; the temp tree is disposable anyway.
            }
        }

        private static async Task WaitListeningAsync(string socket)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (!await DaemonClient.IsListeningAsync(socket, CancellationToken.None))
            {
                if (DateTimeOffset.UtcNow > deadline)
                    throw new TimeoutException("daemon socket never came up");
                await Task.Delay(10);
            }
        }
    }

    private static Task<SubmitResolution> Resolve(DaemonRequest request, CancellationToken ct)
    {
        if (request.Kind != "echo")
            return Task.FromResult(SubmitResolution.Refuse($"unknown kind '{request.Kind}'"));
        return Task.FromResult(SubmitResolution.Accept(
            new SubmitSpec("echo", "Echo", (progress, token) =>
            {
                progress.Report(new OperationProgress(
                    "echo", OperationStatus.Running, "prepare", "prepare", 0.5, 0, 0, 0, 0));
                return Task.FromResult(new OperationTerminal(OperationStatus.Succeeded));
            })));
    }


    /// <summary>An in-memory history store that also hands the test the record it just received.</summary>
    private sealed class RecordingHistoryStore : ICommandHistoryStore
    {
        private readonly TaskCompletionSource<CommandHistoryEntry> _saved =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<CommandHistoryEntry> _entries = [];

        public Task SaveAsync(CommandHistoryEntry entry, CancellationToken ct)
        {
            lock (_entries)
                _entries.Add(entry);
            _saved.TrySetResult(entry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<CommandHistoryEntry>> LoadAsync(CancellationToken ct)
        {
            lock (_entries)
                return Task.FromResult<IReadOnlyList<CommandHistoryEntry>>(
                    _entries.ToArray());
        }

        public Task<CommandHistoryEntry> WaitAsync(TimeSpan timeout) =>
            _saved.Task.WaitAsync(timeout);
    }
}
