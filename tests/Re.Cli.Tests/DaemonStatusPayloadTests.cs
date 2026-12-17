using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application;
using Re.Cli.App;
using Re.Cli.Commands.Product;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Host;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>The daemon surface drives the typed client: status payloads keep their public shape,
/// lifecycle outcomes stay machine-readable, operations list/attach/cancel map typed results, and
/// attach detaches without cancelling the hosted operation.</summary>
public sealed class DaemonStatusPayloadTests
{
    [Fact]
    public async Task DaemonStatusCarriesItsTypedPayloadWhenNotRunning()
    {
        var (rl, _, _) = await BuildAsync(machineReadable: true);

        var captured = await rl.RunAsync("--json", "daemon", "status");

        captured.Exit.Should().Be(0, "asking whether the daemon runs is a successful read either way");
        using var document = JsonDocument.Parse(captured.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        data.GetProperty("fields").EnumerateArray().Should().Contain(field =>
            field.GetProperty("label").GetString() == "Running"
            && field.GetProperty("value").GetString() == "false");
        var payload = data.GetProperty("payload");
        payload.GetProperty("listening").GetBoolean().Should().BeFalse();
        payload.GetProperty("running").GetBoolean().Should().BeFalse();
        payload.GetProperty("socketPath").GetString().Should().NotBeNullOrWhiteSpace();
        payload.TryGetProperty("pidAlive", out var alive).Should().BeTrue();
        alive.GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task StoppedDaemonOffersTheStartCommand()
    {
        var (rl, _, _) = await BuildAsync(machineReadable: true);

        var result = await rl.RunAsync("daemon", "status");

        result.Exit.Should().Be(0);
        result.Written.Should().Contain("not running")
            .And.Contain("rl daemon start")
            .And.NotContain("rl ops list");
    }

    [Fact]
    public async Task StatusWhileRunningReportsSnapshotVersionProtocolAndNextHint()
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.Status = DaemonTestData.RunningStatus(pid: 4321);

        var json = await rl.RunAsync("--json", "daemon", "status");
        json.Exit.Should().Be(0);
        using (var document = JsonDocument.Parse(json.Written.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            var fields = data.GetProperty("fields").EnumerateArray()
                .ToDictionary(
                    field => field.GetProperty("label").GetString()!,
                    field => field.GetProperty("value").GetString()!);
            fields["Running"].Should().Be("true");
            fields["Daemon"].Should().Be("running");
            fields["Pid"].Should().Be("4321");
            fields["Version"].Should().Be(LauncherIdentity.Version());
            fields["Protocol"].Should().Be(DaemonWire.WireVersion.ToString());
            fields.Should().NotContainKey("Skew");
            var payload = data.GetProperty("payload");
            payload.GetProperty("listening").GetBoolean().Should().BeTrue();
            payload.GetProperty("running").GetBoolean().Should().BeTrue();
            payload.GetProperty("pid").GetInt32().Should().Be(4321);
            payload.GetProperty("pidAlive").GetBoolean().Should().BeTrue();
        }

        var human = await rl.RunAsync("daemon", "status");
        human.Exit.Should().Be(0);
        human.Written.Should().Contain("rl ops list").And.NotContain("rl daemon start");
    }

    [Fact]
    public async Task StatusReportsIncompatibleEndpointAndOmitsNextHint()
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.Status = new DaemonClientStatus(
            true, 99, true, "/tmp/rook-test/daemon.sock", null, DaemonErrorCodes.RestartRequired);

        var json = await rl.RunAsync("--json", "daemon", "status");
        json.Exit.Should().Be(0);
        using (var document = JsonDocument.Parse(json.Written.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("fields").EnumerateArray().Should().Contain(field =>
                field.GetProperty("label").GetString() == "Skew"
                && field.GetProperty("value").GetString()!.Contains("incompatible"));
            data.GetProperty("payload").GetProperty("listening").GetBoolean().Should().BeTrue();
        }

        var human = await rl.RunAsync("daemon", "status");
        human.Written.Should().Contain("Skew").And.NotContain("rl ops list");
    }

    [Theory]
    [InlineData("version", "does not match launcher")]
    [InlineData("module", "module contract")]
    [InlineData("wire", "protocol")]
    [InlineData("api", "API")]
    public async Task StatusSkewCoversVersionModuleWireAndApiMismatch(string mismatch, string expected)
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.Status = DaemonTestData.RunningStatus(snapshot: mismatch switch
        {
            "version" => DaemonTestData.Snapshot(daemonVersion: "1.0.0-other"),
            "module" => DaemonTestData.Snapshot(moduleContractVersion: "999"),
            "wire" => DaemonTestData.Snapshot(wireVersion: DaemonWire.WireVersion + 1),
            "api" => DaemonTestData.Snapshot(apiMajor: ApplicationApiVersion.Major + 1),
            _ => throw new InvalidOperationException(),
        });

        var result = await rl.RunAsync("--json", "daemon", "status");

        result.Exit.Should().Be(0, "status still reports what it observed");
        using var document = JsonDocument.Parse(result.Written.Trim());
        document.RootElement.GetProperty("data").GetProperty("fields").EnumerateArray()
            .Should().Contain(field =>
                field.GetProperty("label").GetString() == "Skew"
                && field.GetProperty("value").GetString()!.Contains(expected));
    }

    [Fact]
    public async Task DaemonStartMapsSuccessLifecycleAndPid()
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.StartResult = DaemonLifecycle.Started;
        control.StatusAfterStart = DaemonTestData.RunningStatus(pid: 777);

        var result = await rl.RunAsync("--json", "daemon", "start");

        result.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(result.Written.Trim());
        var fields = document.RootElement.GetProperty("data").GetProperty("fields").EnumerateArray()
            .ToDictionary(
                field => field.GetProperty("label").GetString()!,
                field => field.GetProperty("value").GetString()!);
        fields["Daemon"].Should().Be("started");
        fields["Socket"].Should().Be(control.Status.Endpoint);
        fields["Pid"].Should().Be("777");
        control.Calls.Should().Contain("start");
    }

    [Fact]
    public async Task DaemonStartReportsAlreadyRunning()
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.StartResult = DaemonLifecycle.AlreadyRunning;
        control.StatusAfterStart = DaemonTestData.RunningStatus(pid: 778);

        var result = await rl.RunAsync("daemon", "start");

        result.Exit.Should().Be(0);
        result.Written.Should().Contain("already running");
    }

    [Theory]
    [InlineData(DaemonLifecycle.StartTimedOut, "did not come up in time", "did not come up")]
    [InlineData(DaemonLifecycle.RestartRequired, "incompatible", "rl daemon stop")]
    public async Task DaemonStartFailureIsActionable(
        DaemonLifecycle lifecycle, string expected, string action)
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.StartResult = lifecycle;
        control.StatusAfterStart = DaemonTestData.RunningStatus(pid: 779);

        var result = await rl.RunAsync("daemon", "start");

        result.Exit.Should().Be(1);
        result.Written.Should().Contain(expected).And.Contain(action);
    }

    [Theory]
    [InlineData(DaemonLifecycle.NotRunning, 0, "not running")]
    [InlineData(DaemonLifecycle.Stopped, 0, "stopped")]
    [InlineData(DaemonLifecycle.Signalled, 0, "stopped (signalled)")]
    public async Task DaemonStopMapsLifecycle(
        DaemonLifecycle lifecycle, int exit, string expected)
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.StopResult = lifecycle;

        var result = await rl.RunAsync("daemon", "stop");

        result.Exit.Should().Be(exit);
        result.Written.Should().Contain(expected);
        control.StopGraceSeconds.Should().Equal(10);
    }

    [Theory]
    [InlineData(DaemonLifecycle.StalePid, "stale")]
    [InlineData(DaemonLifecycle.RestartRequired, "incompatible")]
    public async Task DaemonStopRefusalsAreFailures(DaemonLifecycle lifecycle, string expected)
    {
        var (rl, _, control) = await BuildAsync(machineReadable: true);
        control.StopResult = lifecycle;

        var result = await rl.RunAsync("daemon", "stop");

        result.Exit.Should().Be(1);
        result.Written.Should().Contain(expected);
    }

    [Fact]
    public async Task OpsListWithoutADaemonIsAnEmptySuccessfulRead()
    {
        var (rl, _, _) = await BuildAsync(machineReadable: true);

        var human = await rl.RunAsync("ops", "list");
        human.Written.Should().Contain("daemon is stopped").And.Contain("rl daemon start");
        var captured = await rl.RunAsync("--json", "ops", "list");

        captured.Exit.Should().Be(0, "an absent daemon hosts no operations, which is an empty list");
        using var document = JsonDocument.Parse(captured.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("fields").EnumerateArray().Should().Contain(field =>
            field.GetProperty("label").GetString() == "Running"
            && field.GetProperty("value").GetString() == "false");
        data.GetProperty("payload").GetProperty("operations").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task OpsListMapsTypedOperationsNewestFirstAndKeepsPayloadShape()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        control.Status = DaemonTestData.RunningStatus();
        var t0 = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
        api.OperationPage = new Page<OperationSummary>(
            [
                DaemonTestData.Summary(
                    "op-old", "Old install", OperationStatus.Succeeded, 1.0, null,
                    t0, t0.AddMinutes(1)),
                DaemonTestData.Summary(
                    "op-new", "Running install", OperationStatus.Running, 0.5, "Downloading",
                    t0.AddMinutes(2)),
                DaemonTestData.Summary(
                    "op-cancel", "Cancelled install", OperationStatus.Canceled, 0.25, "Queued",
                    t0.AddMinutes(1)),
                DaemonTestData.Summary(
                    "op-recovery", "Recovered install", OperationStatus.RecoveryRequired, 0.75, null,
                    t0.AddSeconds(30)),
            ],
            null,
            "gen-1",
            5,
            "epoch-1");

        var json = await rl.RunAsync("--json", "ops", "list");

        json.Exit.Should().Be(0);
        using (var document = JsonDocument.Parse(json.Written.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            var operations = data.GetProperty("payload").GetProperty("operations")
                .EnumerateArray().ToArray();
            operations.Select(item => item.GetProperty("operationId").GetString()).Should().Equal(
                "op-new", "op-cancel", "op-recovery", "op-old");
            operations.Select(item => item.GetProperty("status").GetString()).Should().Equal(
                "running", "cancelled", "recovery-required", "succeeded");
            operations[0].GetProperty("title").GetString().Should().Be("Running install");
            operations[0].GetProperty("fraction").GetDouble().Should().Be(0.5);
            operations[0].GetProperty("stage").GetString().Should().Be("Downloading");
            operations[0].GetProperty("startedAt").GetString().Should().Be(
                t0.AddMinutes(2).ToString("O"));
            operations[0].TryGetProperty("completedAt", out var completed).Should().BeTrue();
            completed.ValueKind.Should().Be(JsonValueKind.Null);
            operations[3].GetProperty("completedAt").GetString().Should().Be(
                t0.AddMinutes(1).ToString("O"));
            data.GetProperty("fields").EnumerateArray().Should().Contain(field =>
                field.GetProperty("label").GetString() == "op-new"
                && field.GetProperty("value").GetString() == "running 50% — Downloading");
            data.GetProperty("fields").EnumerateArray().Should().NotContain(field =>
                field.GetProperty("label").GetString() == "Truncated");
        }
        var query = api.OperationQueries.Should().ContainSingle().Subject;
        query.IncludeFinished.Should().BeTrue();
        query.Page!.Limit.Should().Be(200);

        var human = await rl.RunAsync("ops", "list");
        human.Written.Should().Contain("Background operations (4)")
            .And.Contain("Downloading")
            .And.Contain("recovery-required");
    }

    [Fact]
    public async Task OpsListReturnsBoundedPageWithTruncationHintInsteadOfFollowingStaleCursor()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        control.Status = DaemonTestData.RunningStatus();
        var t0 = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
        var firstPage = Enumerable.Range(0, 200)
            .Select(index => DaemonTestData.Summary(
                $"op-{index:D3}", "Paged install", OperationStatus.Succeeded, 1.0, null,
                t0.AddSeconds(index)))
            .ToArray();
        api.OnQueryOperations = (query, _) =>
        {
            if (query.Page?.Cursor is not null)
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.StaleCursor,
                    "The page cursor was bound to a mutation that has since advanced."));
            }
            return Task.FromResult(new Page<OperationSummary>(
                firstPage, "cursor-2", "gen-1", 1, "epoch-1"));
        };

        var json = await rl.RunAsync("--json", "ops", "list");

        json.Exit.Should().Be(0, "a mutation-bound cursor must not fail the bounded list");
        using (var document = JsonDocument.Parse(json.Written.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            var payload = data.GetProperty("payload");
            payload.EnumerateObject().Select(property => property.Name).Should().Equal("operations");
            var operations = payload.GetProperty("operations").EnumerateArray().ToArray();
            operations.Should().HaveCount(200);
            operations[0].GetProperty("operationId").GetString().Should().Be("op-199");
            operations[^1].GetProperty("operationId").GetString().Should().Be("op-000");
            data.GetProperty("fields").EnumerateArray().Should().Contain(field =>
                field.GetProperty("label").GetString() == "Truncated"
                && field.GetProperty("value").GetString() == "yes");
        }
        api.OperationQueries.Should().ContainSingle(
            "the surface must not follow the mutation-bound cursor");
        api.OperationQueries[0].Page!.Limit.Should().Be(200);
        api.OperationQueries[0].Page!.Cursor.Should().BeNull();

        var human = await rl.RunAsync("ops", "list");
        human.Exit.Should().Be(0);
        human.Written.Should().Contain("showing the newest 200 operations")
            .And.Contain("older operations are not listed");
    }

    [Fact]
    public async Task OpsListReportsIncompatibleDaemon()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        control.Status = new DaemonClientStatus(
            true, 1, true, "/tmp/rook-test/daemon.sock", null, DaemonErrorCodes.RestartRequired);

        var result = await rl.RunAsync("--json", "ops", "list");

        result.Exit.Should().Be(1);
        result.Written.Should().Contain("incompatible");
        api.OperationQueries.Should().BeEmpty();
    }

    [Fact]
    public async Task DaemonCancelCoversAcceptedFinishedNotFoundAndNotListening()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);

        var notRunning = await rl.RunAsync("daemon", "cancel", "op-1");
        notRunning.Exit.Should().Be(1);
        notRunning.Written.Should().Contain("daemon is not running");

        control.Status = DaemonTestData.RunningStatus();
        api.CancelResult = new CancelResult(true);
        var accepted = await rl.RunAsync("daemon", "cancel", "op-1");
        accepted.Exit.Should().Be(0);
        accepted.Written.Should().Contain("cancellation requested");
        api.CancelledOperations.Should().Equal("op-1");

        api.CancelResult = new CancelResult(false, ApiErrorCodes.OperationFinished, "already done");
        var finished = await rl.RunAsync("daemon", "cancel", "op-1");
        finished.Exit.Should().Be(1);
        finished.Written.Should().Contain("already done");

        api.OnCancelOperation = (_, _) => throw new ApiException(
            new ApiError(ApiErrorCodes.OperationNotFound, "missing"));
        var missing = await rl.RunAsync("daemon", "cancel", "op-missing");
        missing.Exit.Should().Be(1);
        missing.Written.Should().Contain("No operation 'op-missing' is hosted.");
    }

    [Fact]
    public async Task DaemonCancelRejectsIncompatibleDaemon()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        control.Status = new DaemonClientStatus(
            true, 1, true, "/tmp/rook-test/daemon.sock", null, DaemonErrorCodes.RestartRequired);

        var result = await rl.RunAsync("daemon", "cancel", "op-1");

        result.Exit.Should().Be(1);
        result.Written.Should().Contain("incompatible");
        api.CancelledOperations.Should().BeEmpty();
    }

    [Fact]
    public async Task AttachSnapshotReturnsBoundedStatusAndHonorsTerminalFailure()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        control.Status = DaemonTestData.RunningStatus();
        api.OnWatchOperation = (_, _, _) =>
            throw new InvalidOperationException("non-follow attach must not open a stream");
        api.Operation = DaemonTestData.Summary(
            "op-7", status: OperationStatus.Running, fraction: 0.4, stage: "Downloading");

        var running = await rl.RunAsync("--json", "attach", "op-7");

        running.Exit.Should().Be(0);
        using (var document = JsonDocument.Parse(running.Written.Trim()))
        {
            var fields = document.RootElement.GetProperty("data").GetProperty("fields")
                .EnumerateArray().ToDictionary(
                    field => field.GetProperty("label").GetString()!,
                    field => field.GetProperty("value").GetString()!);
            fields["Operation"].Should().Be("op-7");
            fields["Status"].Should().Be("running");
            fields["Stage"].Should().Be("Downloading");
        }

        api.Operation = DaemonTestData.Summary(
            "op-8", status: OperationStatus.Failed, fraction: 1.0, stage: null);
        var failed = await rl.RunAsync("--json", "attach", "op-8");
        failed.Exit.Should().Be(1);
        failed.Written.Should().Contain("failed");

        api.Operation = null;
        var missing = await rl.RunAsync("--json", "attach", "op-9");
        missing.Exit.Should().Be(1);
        ErrorMessage(missing.Written).Should().Contain("No operation 'op-9' is hosted.");
    }

    [Fact]
    public async Task AttachFollowStreamsProgressLogsAndIgnoresPromptEvents()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: false);
        control.Status = DaemonTestData.RunningStatus();
        var t0 = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        api.OnWatchOperation = (_, _, _) => DaemonTestData.Events(
            new OperationProgressEvent("op-7", 1, t0, new OperationProgress(
                "op-7", OperationStatus.Running, "download", "Downloading", 0.5, 0, 0, 0, 0)),
            new OperationLogEvent("op-7", 2, t0.AddSeconds(1), "warn", "slow down"),
            new OperationPromptEvent("op-7", 3, t0.AddSeconds(2), new OperationPrompt(
                "p1", PromptKind.Confirm, "Figure this out?") { RequiresAnswer = true }),
            new OperationProgressEvent("op-7", 4, t0.AddSeconds(3), new OperationProgress(
                "op-7", OperationStatus.Succeeded, "done", "Installing", 1.0, 0, 0, 0, 0)),
            new OperationFinishedEvent(
                "op-7", 5, t0.AddSeconds(3), OperationStatus.Succeeded, "done", null, null, []));

        var previousError = Console.Error;
        var error = new StringWriter();
        Console.SetError(error);
        SurfaceFixture.Captured captured;
        try
        {
            captured = await rl.RunAsync("attach", "op-7", "--follow");
        }
        finally
        {
            Console.SetError(previousError);
        }

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("op-7").And.Contain("succeeded");
        var streamed = error.ToString();
        streamed.Should().Contain("slow down").And.NotContain("Figure this out?");
        streamed.Should().Contain("Installing");
        api.CancelledOperations.Should().BeEmpty();
    }

    [Fact]
    public async Task AttachHumanNonFollowStreamsToCompletionInsteadOfSnapshotting()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: false);
        control.Status = DaemonTestData.RunningStatus();
        api.OnGetOperation = (_, _) =>
            throw new InvalidOperationException("human non-follow attach must replay the stream");
        var t0 = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        api.OnWatchOperation = (_, _, _) => DaemonTestData.Events(
            new OperationProgressEvent("op-7", 1, t0, new OperationProgress(
                "op-7", OperationStatus.Running, "download", "Downloading", 0.5, 0, 0, 0, 0)),
            new OperationLogEvent("op-7", 2, t0.AddSeconds(1), "info", "replayed-log"),
            new OperationProgressEvent("op-7", 3, t0.AddSeconds(2), new OperationProgress(
                "op-7", OperationStatus.Succeeded, "done", "Installing", 1.0, 0, 0, 0, 0)),
            new OperationFinishedEvent(
                "op-7", 4, t0.AddSeconds(2), OperationStatus.Succeeded, "done", null, null, []));

        var previousError = Console.Error;
        var error = new StringWriter();
        Console.SetError(error);
        SurfaceFixture.Captured captured;
        try
        {
            captured = await rl.RunAsync("attach", "op-7");
        }
        finally
        {
            Console.SetError(previousError);
        }

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("op-7").And.Contain("succeeded");
        var streamed = error.ToString();
        streamed.Should().Contain("replayed-log").And.Contain("Installing");
        api.CancelledOperations.Should().BeEmpty();
    }

    [Fact]
    public async Task AttachJsonFollowWritesFramedProgressAndLogToStandardError()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        control.Status = DaemonTestData.RunningStatus();
        var t0 = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        api.OnWatchOperation = (_, _, _) => DaemonTestData.Events(
            new OperationProgressEvent("op-7", 1, t0, new OperationProgress(
                "op-7", OperationStatus.Running, "download", "Downloading", 0.5, 0, 0, 0, 0)),
            new OperationLogEvent("op-7", 2, t0.AddSeconds(1), "warn", "slow down"),
            new OperationFinishedEvent(
                "op-7", 3, t0.AddSeconds(2), OperationStatus.Succeeded, "done", null, null, []));

        var previousError = Console.Error;
        var error = new StringWriter();
        Console.SetError(error);
        SurfaceFixture.Captured captured;
        try
        {
            captured = await rl.RunAsync("--json", "attach", "op-7", "--follow");
        }
        finally
        {
            Console.SetError(previousError);
        }

        captured.Exit.Should().Be(0);
        using (var document = JsonDocument.Parse(captured.Written.Trim()))
        {
            var fields = document.RootElement.GetProperty("data").GetProperty("fields")
                .EnumerateArray().ToDictionary(
                    field => field.GetProperty("label").GetString()!,
                    field => field.GetProperty("value").GetString()!);
            fields["Operation"].Should().Be("op-7");
            fields["Status"].Should().Be("succeeded");
        }
        var frames = error.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToArray();
        frames.Should().Contain(frame =>
            frame.GetProperty("type").GetString() == "progress"
            && frame.GetProperty("type").GetString() != "prompt");
        frames.Should().Contain(frame =>
            frame.GetProperty("type").GetString() == "log"
            && frame.GetProperty("level").GetString() == "warn"
            && frame.GetProperty("message").GetString() == "slow down");
    }

    [Theory]
    [InlineData("not-found", "No operation 'op-missing' is hosted.")]
    [InlineData("resync", "could not replay")]
    [InlineData("unavailable", "connection closed")]
    public async Task AttachFollowReportsStreamRefusals(string kind, string expected)
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        control.Status = DaemonTestData.RunningStatus();
        api.OnWatchOperation = (_, _, ct) => kind switch
        {
            "not-found" => FailingAsync(
                new ApiException(new ApiError(ApiErrorCodes.OperationNotFound, "missing")), ct),
            "resync" => FailingAsync(
                new ApiException(new ApiError(
                    ApiErrorCodes.OperationResyncRequired, "history trimmed")), ct),
            "unavailable" => FailingAsync(
                new ApiException(new ApiError(
                    DaemonErrorCodes.Unavailable, "endpoint absent")), ct),
            _ => throw new InvalidOperationException(),
        };

        var result = await rl.RunAsync("--json", "attach", "op-missing", "--follow");

        result.Exit.Should().Be(1);
        ErrorMessage(result.Written).Should().Contain(expected);
    }

    [Fact]
    public async Task AttachRejectsMissingOrIncompatibleDaemon()
    {
        var (rl, api, control) = await BuildAsync(machineReadable: true);
        api.OnWatchOperation = (_, _, _) =>
            throw new InvalidOperationException("must not watch without a compatible daemon");

        var notRunning = await rl.RunAsync("attach", "op-1", "--follow");
        notRunning.Exit.Should().Be(1);
        notRunning.Written.Should().Contain("daemon is not running");

        control.Status = new DaemonClientStatus(
            true, 1, true, "/tmp/rook-test/daemon.sock", null, DaemonErrorCodes.RestartRequired);
        var incompatible = await rl.RunAsync("attach", "op-1", "--follow");
        incompatible.Exit.Should().Be(1);
        incompatible.Written.Should().Contain("incompatible");
    }

    [Fact]
    public async Task DetachingFollowWatchDoesNotCancelOperation()
    {
        var api = new FakeApplicationApi
        {
            OnGetOperation = (_, _) => throw new NotImplementedException(),
        };
        var control = new FakeDaemonControl { Status = DaemonTestData.RunningStatus() };
        var yielded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.OnWatchOperation = (_, _, ct) => HangAsync(ct);
        async IAsyncEnumerable<OperationEvent> HangAsync(
            [EnumeratorCancellation] CancellationToken ct)
        {
            yield return new OperationProgressEvent(
                "op-9", 1, DateTimeOffset.UtcNow, new OperationProgress(
                    "op-9", OperationStatus.Running, "run", "Running", 0.1, 0, 0, 0, 0));
            yielded.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
        var adapter = new DaemonOperationsAdapter(api, control, machineReadable: true);
        using var cts = new CancellationTokenSource();
        var running = adapter.ExecuteAsync(
            "attach", new AttachInput("op-9", Follow: true), new NoContext(), cts.Token);
        await yielded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        Func<Task> act = () => running;
        await act.Should().ThrowAsync<OperationCanceledException>();
        api.CancelledOperations.Should().BeEmpty("detaching an attach view leaves the operation running");
        control.Calls.Should().NotContain("stop");
    }

    [Fact]
    public async Task DaemonPluginRegistersNoLegacyStoreComponents()
    {
        var (rl, _, _) = await BuildAsync(machineReadable: true);

        rl.Host.IsComponentRegistered("re.daemon/operation").Should().BeFalse();
        rl.Host.IsComponentRegistered("re.daemon/command-history").Should().BeFalse();
    }

    [Fact]
    public async Task DaemonCommandSurfaceExposesLifecycleOpsAttachAndCancelButNoProbe()
    {
        var (rl, _, _) = await BuildAsync(machineReadable: true);

        var ids = rl.Host.Declarations(DaemonProductPlugin.Id)
            .Select(declaration => declaration.Id.Value)
            .ToArray();

        ids.Should().Contain("re.daemon/daemon.start")
            .And.Contain("re.daemon/daemon.stop")
            .And.Contain("re.daemon/daemon.status")
            .And.Contain("re.daemon/ops.list")
            .And.Contain("re.daemon/daemon.cancel")
            .And.Contain("re.daemon/attach")
            .And.NotContain("re.daemon/daemon.probe");
    }

    private static string ErrorMessage(string json)
    {
        using var document = JsonDocument.Parse(json.Trim());
        return document.RootElement.GetProperty("data").GetProperty("error")
            .GetProperty("message").GetString()!;
    }

    private static async Task<(SurfaceFixture.CliHarness Cli, FakeApplicationApi Api, FakeDaemonControl Control)>
        BuildAsync(bool machineReadable)
    {
        var api = new FakeApplicationApi();
        var control = new FakeDaemonControl();
        var plugin = new DaemonProductPlugin(api, control, machineReadable);
        var cli = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (DaemonProductPlugin.Id, plugin, TrustLevel.Trusted));
        return (cli, api, control);
    }

    private static async IAsyncEnumerable<OperationEvent> FailingAsync(
        ApiException error, [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            yield break;
        await Task.Yield();
        throw error;
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new EmptyServices();

        private sealed class EmptyServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
