using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Diagnostics;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Diagnostics;

public sealed class InstanceDiagnosticsViewModelTests
{
    private static InstanceDiagnosticFinding Finding(
        string code,
        ApiSeverity severity = ApiSeverity.Error,
        string title = "Finding") =>
        new(
            code,
            severity,
            title,
            $"diagnostics.{code}.title",
            title + " detail",
            $"diagnostics.{code}.detail",
            0.9,
            [new InstanceDiagnosticEvidence("log", 12, "BOOM [redacted]")],
            [new NextAction("view-source", "session-log")],
            "library.diagnostics");

    private static InstanceDiagnosticsReport Report(
        bool fromLastRun = false,
        bool stale = false,
        string? staleReason = null,
        bool truncated = false,
        string? sessionId = null,
        int? exitCode = null,
        IReadOnlyList<InstanceDiagnosticFinding>? findings = null,
        IReadOnlyList<InstanceDiagnosticSource>? sources = null,
        IReadOnlyList<string>? warnings = null) =>
        new(
            "eco:test",
            "main",
            WorkspaceTestData.At,
            sources ??
            [
                new InstanceDiagnosticSource("log", "session-log", "latest.log"),
                new InstanceDiagnosticSource("crash", "crash-report", "crash.txt"),
            ],
            findings ?? [Finding("library.log.boom")],
            warnings ?? [],
            truncated,
            fromLastRun,
            stale,
            staleReason,
            new string('a', 64),
            sessionId,
            exitCode,
            "gen-1",
            0,
            "epoch-1");

    private static InstanceLogTail Tail(
        string sourceId = "log",
        bool truncated = false,
        IReadOnlyList<string>? warnings = null) =>
        new(
            "eco:test",
            "main",
            new InstanceDiagnosticSource(sourceId, "session-log", sourceId + ".log"),
            [new InstanceLogLine(1, "line one", "info")],
            1,
            0,
            Windowed: false,
            truncated,
            WorkspaceTestData.At,
            warnings ?? []);

    [Fact]
    public async Task Set_target_loads_last_run_then_refresh_queries_current_report()
    {
        var lastCalls = 0;
        InstanceDiagnosticsQuery? captured = null;
        var api = new ScriptedApplicationApi
        {
            GetLastInstanceDiagnostics = (gameId, instanceId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                gameId.Should().Be("eco:test");
                instanceId.Should().Be("main");
                lastCalls++;
                return Task.FromResult<InstanceDiagnosticsReport?>(Report(
                    fromLastRun: true,
                    sessionId: "session-1",
                    exitCode: 5,
                    findings: [Finding("last.finding", ApiSeverity.Warning)]));
            },
            QueryInstanceDiagnostics = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                captured = query;
                return Task.FromResult(Report(
                    findings: [Finding("current.finding")]));
            },
        };
        using var vm = new InstanceDiagnosticsViewModel(api);
        var changed = 0;
        vm.Changed += () => changed++;

        await vm.SetTargetAsync("eco:test", "main");

        lastCalls.Should().Be(1);
        vm.HasTarget.Should().BeTrue();
        vm.GameId.Should().Be("eco:test");
        vm.InstanceId.Should().Be("main");
        vm.HasLoaded.Should().BeTrue();
        vm.IsLoading.Should().BeFalse();
        vm.FromLastRun.Should().BeTrue();
        vm.SessionId.Should().Be("session-1");
        vm.ExitCode.Should().Be(5);
        vm.Findings.Should().ContainSingle().Which.Code.Should().Be("last.finding");
        vm.Sources.Should().HaveCount(2);
        vm.SelectedSource!.Id.Should().Be("log");
        vm.CanRefresh.Should().BeTrue();
        vm.CanReadLog.Should().BeTrue();
        vm.Error.Should().BeNull();
        changed.Should().BeGreaterThan(0);

        var refreshed = await vm.RefreshAsync();

        refreshed.Should().NotBeNull();
        vm.FromLastRun.Should().BeFalse();
        vm.SessionId.Should().BeNull();
        vm.ExitCode.Should().BeNull();
        vm.Findings.Should().ContainSingle().Which.Code.Should().Be("current.finding");
        captured.Should().NotBeNull();
        captured!.GameId.Should().Be("eco:test");
        captured.InstanceId.Should().Be("main");
        captured.SourceId.Should().BeNull();
        captured.TailLines.Should().Be(InstanceDiagnosticsViewModel.DefaultTailLines);
        vm.Errors.Should().ContainSingle();
        vm.WarningFindings.Should().BeEmpty();
        vm.Info.Should().BeEmpty();
    }

    [Fact]
    public async Task Set_target_clears_state_when_target_is_cleared_or_changed()
    {
        var api = new ScriptedApplicationApi
        {
            GetLastInstanceDiagnostics = (_, _, _) =>
                Task.FromResult<InstanceDiagnosticsReport?>(Report(fromLastRun: true)),
            QueryInstanceDiagnostics = (_, _) =>
                Task.FromResult(Report(findings: [Finding("f1")])),
        };
        using var vm = new InstanceDiagnosticsViewModel(api);
        await vm.SetTargetAsync("eco:test", "main");
        await vm.RefreshAsync();
        vm.Report.Should().NotBeNull();

        await vm.SetTargetAsync("eco:other", null);

        vm.HasTarget.Should().BeFalse();
        vm.Report.Should().BeNull();
        vm.HasLoaded.Should().BeFalse();
        vm.Findings.Should().BeEmpty();
        vm.Sources.Should().BeEmpty();
        vm.SelectedSource.Should().BeNull();
        vm.LogLines.Should().BeEmpty();
        vm.CanRefresh.Should().BeFalse();
        vm.CanReadLog.Should().BeFalse();
        vm.IsLoading.Should().BeFalse();
    }

    [Fact]
    public async Task Refresh_failure_preserves_report_and_exposes_capability_unavailable()
    {
        var report = Report(findings: [Finding("first.finding")]);
        var fail = false;
        var api = new ScriptedApplicationApi
        {
            GetLastInstanceDiagnostics = (_, _, _) =>
                Task.FromResult<InstanceDiagnosticsReport?>(null),
            QueryInstanceDiagnostics = (_, _) => fail
                ? Task.FromException<InstanceDiagnosticsReport>(new ApiException(new ApiError(
                    ApiErrorCodes.CapabilityUnavailable,
                    "diagnostics missing password=hunter2")))
                : Task.FromResult(report),
        };
        using var vm = new InstanceDiagnosticsViewModel(api);
        await vm.SetTargetAsync("eco:test", "main");
        vm.HasLoaded.Should().BeTrue("a null last-run snapshot completes the cheap read");
        vm.Report.Should().BeNull();

        await vm.RefreshAsync();
        vm.Report.Should().BeSameAs(report);
        fail = true;

        var result = await vm.RefreshAsync();

        result.Should().BeNull();
        vm.Report.Should().BeSameAs(report);
        vm.IsLoading.Should().BeFalse();
        vm.Error.Should().NotBeNull();
        vm.Error!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        vm.Error.Message.Should().NotContain("hunter2");
        vm.CapabilityUnavailable.Should().BeTrue();
        vm.CanRefresh.Should().BeTrue();

        fail = false;
        await vm.RefreshAsync();
        vm.Error.Should().BeNull();
        vm.CapabilityUnavailable.Should().BeFalse();
    }

    [Fact]
    public async Task Host_staleness_truncation_and_state_events_mark_the_report_stale()
    {
        var api = new ScriptedApplicationApi
        {
            GetLastInstanceDiagnostics = (_, _, _) =>
                Task.FromResult<InstanceDiagnosticsReport?>(Report(
                    fromLastRun: true,
                    stale: true,
                    staleReason: "rules.changed",
                    truncated: true,
                    warnings: ["Source 'log' was skipped."])),
            QueryInstanceDiagnostics = (_, _) => Task.FromResult(Report()),
        };
        await using var rig = await StateRig.CreateAsync(api);
        using var vm = new InstanceDiagnosticsViewModel(api, rig.State);

        await vm.SetTargetAsync("eco:test", "main");

        vm.FromLastRun.Should().BeTrue();
        vm.IsStale.Should().BeTrue();
        vm.StaleReason.Should().Be("rules.changed");
        vm.Truncated.Should().BeTrue();
        vm.Warnings.Should().ContainSingle()
            .Which.Should().Be("Source 'log' was skipped.");

        await vm.RefreshAsync();
        vm.IsStale.Should().BeFalse();
        vm.StaleReason.Should().BeNull();
        vm.FromLastRun.Should().BeFalse();

        await rig.EmitAndWaitAsync(Stamps.Domain(1, "play", gameId: "eco:test"));
        await AsyncWait.UntilAsync(() => vm.IsStale);

        vm.StaleReason.Should().Be("state.changed");
        await vm.RefreshAsync();
        vm.IsStale.Should().BeFalse();
    }

    [Fact]
    public async Task Log_reads_follow_selected_source_and_clear_on_selection_change()
    {
        var queries = new List<InstanceLogQuery>();
        var failLog = false;
        var api = new ScriptedApplicationApi
        {
            GetLastInstanceDiagnostics = (_, _, _) =>
                Task.FromResult<InstanceDiagnosticsReport?>(null),
            QueryInstanceDiagnostics = (_, _) => Task.FromResult(Report()),
            ReadInstanceLog = (query, _) =>
            {
                queries.Add(query);
                if (failLog)
                {
                    return Task.FromException<InstanceLogTail>(new ApiException(
                        new ApiError(DiagnosticErrorCodes.SourceUnreadable, "unreadable")));
                }
                return Task.FromResult(Tail(query.SourceId ?? "log"));
            },
        };
        using var vm = new InstanceDiagnosticsViewModel(api);
        await vm.SetTargetAsync("eco:test", "main");
        await vm.RefreshAsync();
        vm.SelectedSource!.Id.Should().Be("log");
        vm.CanReadLog.Should().BeTrue();

        var log = await vm.ReadSelectedLogAsync();

        log.Should().NotBeNull();
        queries.Should().ContainSingle();
        queries[0].SourceId.Should().Be("log");
        queries[0].TailLines.Should().Be(InstanceDiagnosticsViewModel.DefaultTailLines);
        vm.LogLines.Should().ContainSingle().Which.Text.Should().Be("line one");
        vm.Log!.Source!.Id.Should().Be("log");
        vm.HasLoadedLog.Should().BeTrue();
        vm.IsLoadingLog.Should().BeFalse();

        vm.SelectSource("crash");

        vm.SelectedSource!.Id.Should().Be("crash");
        vm.LogLines.Should().BeEmpty();
        vm.Log.Should().BeNull();
        vm.HasLoadedLog.Should().BeFalse();

        await vm.ReadSelectedLogAsync();
        queries.Should().HaveCount(2);
        queries[1].SourceId.Should().Be("crash");
        vm.LogLines.Should().ContainSingle();

        vm.SelectSource("missing");
        vm.SelectedSource.Should().BeNull();
        vm.CanReadLog.Should().BeFalse();
        (await vm.ReadSelectedLogAsync()).Should().BeNull();
        queries.Should().HaveCount(2);

        vm.SelectSource("log");
        await vm.ReadSelectedLogAsync();
        failLog = true;
        var failed = await vm.ReadSelectedLogAsync();
        failed.Should().BeNull();
        vm.Log.Should().NotBeNull("the previous log is preserved on failure");
        vm.LogError.Should().NotBeNull();
        vm.LogError!.Code.Should().Be(DiagnosticErrorCodes.SourceUnreadable);
        vm.Error!.Code.Should().Be(DiagnosticErrorCodes.SourceUnreadable);
    }

    [Fact]
    public async Task Superseded_refresh_completion_is_ignored_and_dispose_cancels_state()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<InstanceDiagnosticsReport>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            GetLastInstanceDiagnostics = (_, _, _) =>
                Task.FromResult<InstanceDiagnosticsReport?>(null),
            QueryInstanceDiagnostics = (_, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstStarted.TrySetResult();
                    return releaseFirst.Task;
                }
                return Task.FromResult(Report(findings: [Finding("newer")]));
            },
        };
        using var vm = new InstanceDiagnosticsViewModel(api);
        await vm.SetTargetAsync("eco:test", "main");

        var first = vm.RefreshAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = vm.RefreshAsync();

        var secondReport = await second;
        secondReport.Should().NotBeNull();
        vm.Findings.Should().ContainSingle().Which.Code.Should().Be("newer");

        releaseFirst.TrySetResult(Report(findings: [Finding("older")]));
        var firstReport = await first;
        firstReport.Should().BeNull();
        vm.Findings.Should().ContainSingle().Which.Code.Should().Be("newer");
        vm.IsLoading.Should().BeFalse();

        var pending = new TaskCompletionSource<InstanceDiagnosticsReport>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        api.QueryInstanceDiagnostics = (_, _) => pending.Task;
        var inFlight = vm.RefreshAsync();
        await AsyncWait.UntilAsync(() => vm.IsLoading);
        vm.Dispose();
        pending.TrySetResult(Report(findings: [Finding("after-dispose")]));
        (await inFlight).Should().BeNull();
        vm.IsLoading.Should().BeFalse();
        vm.Findings.Should().ContainSingle().Which.Code.Should().Be("newer");
    }

    [Fact]
    public async Task Void_set_target_observes_last_run_asynchronously()
    {
        var pending = new TaskCompletionSource<InstanceDiagnosticsReport?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            GetLastInstanceDiagnostics = (_, _, _) => pending.Task,
        };
        using var vm = new InstanceDiagnosticsViewModel(api);

        vm.SetTarget("eco:test", "main");

        vm.HasTarget.Should().BeTrue();
        vm.IsLoading.Should().BeTrue();
        pending.TrySetResult(Report(fromLastRun: true, sessionId: "s-2"));
        await AsyncWait.UntilAsync(() => vm.HasLoaded && !vm.IsLoading);
        vm.Report.Should().NotBeNull();
        vm.SessionId.Should().Be("s-2");
        vm.FromLastRun.Should().BeTrue();
    }
}
