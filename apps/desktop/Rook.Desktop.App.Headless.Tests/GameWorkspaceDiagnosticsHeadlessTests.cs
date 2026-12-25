using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.Views;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class GameWorkspaceDiagnosticsHeadlessTests
{
    private static InstanceDiagnosticFinding Finding(
        string code,
        ApiSeverity severity,
        string title,
        string detail) =>
        new(
            code,
            severity,
            title,
            $"diagnostics.{code}.title",
            detail,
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
            "default",
            WorkspaceTestData.At,
            sources ??
            [
                new InstanceDiagnosticSource("log", "session-log", "latest.log"),
                new InstanceDiagnosticSource("crash", "crash-report", "crash.txt"),
            ],
            findings ?? [],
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

    private static async Task<UiTestHost> OpenWorkspaceAsync(ScriptedApplicationApi api)
    {
        if (api.GetOverview is null)
            UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "default");
        var host = await UiTestHost.CreateAsync(api);
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Overview.HasLoaded && host.ViewModel.Overview.Games.Count == 1);
        host.ViewModel.Overview.Games[0].OpenCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive
                && host.ViewModel.Workspace.HasLoadedWorkspace);
        host.Window!.LayoutEditor.SelectPage("tools");
        await host.PumpAsync();
        return host;
    }

    private static GameWorkspaceView FindWorkspaceView(UiTestHost host)
    {
        host.Window.Should().NotBeNull();
        return host.Window!.GetVisualDescendants().OfType<GameWorkspaceView>().Single();
    }

    private static IReadOnlyList<string> RenderedTexts(GameWorkspaceView view) =>
        view.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text ?? string.Empty)
            .Where(text => text.Length > 0)
            .ToArray();

    [AvaloniaFact]
    public async Task Workspace_renders_last_run_stale_findings_and_runs_current_diagnostics()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "default");
        var last = Report(
            fromLastRun: true,
            stale: true,
            staleReason: "rules.changed",
            truncated: true,
            sessionId: "session-9",
            exitCode: 3,
            findings: [Finding("library.log.boom", ApiSeverity.Error, "Boom title", "Boom detail")],
            warnings: ["Source 'log' was skipped."]);
        var current = Report(
            fromLastRun: false,
            findings: [Finding("test.current", ApiSeverity.Info, "Current title", "Current detail")]);
        api.GetLastInstanceDiagnostics = (_, _, _) => Task.FromResult<InstanceDiagnosticsReport?>(last);
        api.QueryInstanceDiagnostics = (_, _) => Task.FromResult(current);
        await using var host = await OpenWorkspaceAsync(api);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Workspace.Diagnostics.HasReport
            && host.ViewModel.Workspace.Diagnostics.IsStale);
        var diagnostics = host.ViewModel.Workspace.Diagnostics;

        diagnostics.RunBadgeText.Should().Be("last run · stale");
        diagnostics.StaleText.Should().Be("Rules changed since this snapshot");
        diagnostics.SessionSummary.Should().Contain("session-9").And.Contain("Exit 3");
        diagnostics.Truncated.Should().BeTrue();
        diagnostics.ErrorFindings.Should().ContainSingle()
            .Which.Code.Should().Be("library.log.boom");
        diagnostics.Warnings.Should().ContainSingle()
            .Which.Text.Should().Be("Source 'log' was skipped.");
        diagnostics.HasStateMessage.Should().BeFalse();

        var view = FindWorkspaceView(host);
        var texts = RenderedTexts(view);
        texts.Should().Contain("Diagnostics & logs");
        texts.Should().Contain("Local data only; nothing is uploaded. Diagnostics reads declared sources without changing the instance.");
        texts.Should().Contain("last run · stale");
        texts.Should().Contain("Rules changed since this snapshot");
        texts.Should().Contain("Boom title");
        texts.Should().Contain("Results were truncated by host bounds.");

        var row = diagnostics.ErrorFindings[0];
        row.IsExpanded.Should().BeFalse();
        row.ToggleExpandedCommand.Execute(null);
        await host.PumpAsync();
        row.IsExpanded.Should().BeTrue();
        row.ExpandLabel.Should().Be("Hide details");
        row.ConfidenceText.Should().Be("90% confidence");
        row.Evidence.Should().ContainSingle()
            .Which.Excerpt.Should().Be("BOOM [redacted]");

        await diagnostics.RunDiagnosticsCommand.ExecuteAsync(null);
        await host.PumpUntilAsync(() =>
            !host.ViewModel.Workspace.Diagnostics.FromLastRun
            && host.ViewModel.Workspace.Diagnostics.Findings.Count == 1
            && host.ViewModel.Workspace.Diagnostics.InfoFindings.Count == 1);

        diagnostics = host.ViewModel.Workspace.Diagnostics;
        diagnostics.RunBadgeText.Should().Be("current run");
        diagnostics.IsStale.Should().BeFalse();
        diagnostics.StaleText.Should().BeEmpty();
        diagnostics.InfoFindings.Should().ContainSingle()
            .Which.Code.Should().Be("test.current");
        RenderedTexts(view).Should().Contain("Current title");
    }

    [AvaloniaFact]
    public async Task Workspace_renders_empty_and_capability_unavailable_states()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "default");
        api.GetLastInstanceDiagnostics = (_, _, _) =>
            Task.FromResult<InstanceDiagnosticsReport?>(null);
        api.QueryInstanceDiagnostics = (_, _) =>
            Task.FromException<InstanceDiagnosticsReport>(new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Diagnostics are missing.")));
        await using var host = await OpenWorkspaceAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.Workspace.Diagnostics.HasLoaded);
        var diagnostics = host.ViewModel.Workspace.Diagnostics;

        diagnostics.RunBadgeText.Should().BeEmpty();
        diagnostics.HasReport.Should().BeFalse();
        diagnostics.StateMessage.Should().Be(
            "No last-run diagnostics snapshot yet. Run diagnostics to inspect this instance.");
        diagnostics.LogStateMessage.Should().BeEmpty();
        var texts = RenderedTexts(FindWorkspaceView(host));
        texts.Should().Contain(
            "No last-run diagnostics snapshot yet. Run diagnostics to inspect this instance.");

        await diagnostics.RunDiagnosticsCommand.ExecuteAsync(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Workspace.Diagnostics.CapabilityUnavailable
            && host.ViewModel.Workspace.Diagnostics.HasError);

        diagnostics = host.ViewModel.Workspace.Diagnostics;
        diagnostics.Error.Should().NotBeNull();
        diagnostics.Error!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        diagnostics.StateMessage.Should().Be(
            "Diagnostics are unavailable on this host or game.");
        diagnostics.CanRefresh.Should().BeTrue();
        texts = RenderedTexts(FindWorkspaceView(host));
        texts.Should().Contain("Diagnostics are unavailable on this host or game.");
    }

    [AvaloniaFact]
    public async Task Workspace_selects_declared_source_and_renders_bounded_log_lines()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "default");
        var queries = new List<InstanceLogQuery>();
        var report = Report(findings: []);
        api.GetLastInstanceDiagnostics = (_, _, _) =>
            Task.FromResult<InstanceDiagnosticsReport?>(report);
        api.QueryInstanceDiagnostics = (_, _) => Task.FromResult(report);
        api.ReadInstanceLog = (query, _) =>
        {
            queries.Add(query);
            return Task.FromResult(new InstanceLogTail(
                "eco:test",
                "default",
                new InstanceDiagnosticSource(query.SourceId ?? string.Empty, "crash-report", "crash.txt"),
                [new InstanceLogLine(1, "line from " + query.SourceId, "error")],
                TotalLines: 4,
                StartLine: 2,
                Windowed: true,
                Truncated: true,
                WorkspaceTestData.At,
                ["Log tail is a bounded window of the file."]));
        };
        await using var host = await OpenWorkspaceAsync(api);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Workspace.Diagnostics.HasReport
            && host.ViewModel.Workspace.Diagnostics.HasSources);
        var diagnostics = host.ViewModel.Workspace.Diagnostics;

        diagnostics.SelectedSourceText.Should().Contain("log");
        diagnostics.Sources.Select(source => source.Id).Should().Equal("log", "crash");
        diagnostics.CanReadLog.Should().BeTrue();

        diagnostics.Sources.Single(source => source.Id == "crash").SelectCommand.Execute(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Workspace.Diagnostics.SelectedSourceText.Contains("crash"));

        diagnostics = host.ViewModel.Workspace.Diagnostics;
        await diagnostics.ReadLogCommand.ExecuteAsync(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Workspace.Diagnostics.HasLogLines
            && host.ViewModel.Workspace.Diagnostics.HasLogWindowNotice);

        diagnostics = host.ViewModel.Workspace.Diagnostics;
        queries.Should().ContainSingle();
        queries[0].SourceId.Should().Be("crash");
        queries[0].TailLines.Should().Be(200);
        diagnostics.LogLines.Should().ContainSingle()
            .Which.Text.Should().Be("line from crash");
        diagnostics.LogWindowNotice.Should().Be(
            "Bounded window: showing 1 of 4 matching line(s) from line 3.");
        diagnostics.LogWarnings.Should().ContainSingle()
            .Which.Text.Should().Be("Log tail is a bounded window of the file.");
        diagnostics.SelectedSourceText.Should().Contain("crash");

        var texts = RenderedTexts(FindWorkspaceView(host));
        texts.Should().Contain("line from crash");
        texts.Should().Contain("error");
        texts.Should().Contain(
            "Bounded window: showing 1 of 4 matching line(s) from line 3.");
        texts.Should().Contain("Log tail is a bounded window of the file.");
        texts.Should().Contain("Selected: crash.txt · crash-report");

        api.ReadInstanceLog = (_, _) => Task.FromResult(new InstanceLogTail(
            "eco:test",
            "default",
            new InstanceDiagnosticSource("crash", "crash-report", "crash.txt"),
            [new InstanceLogLine(1, "shortened line", "info")],
            TotalLines: 1,
            StartLine: 0,
            Windowed: false,
            Truncated: true,
            WorkspaceTestData.At,
            ["Log lines were shortened to the bounded line length."]));
        await diagnostics.ReadLogCommand.ExecuteAsync(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Workspace.Diagnostics.LogWindowNotice
                == "Log tail was truncated by host bounds.");

        diagnostics = host.ViewModel.Workspace.Diagnostics;
        diagnostics.LogWindowNotice.Should().Be("Log tail was truncated by host bounds.");
        diagnostics.LogTruncated.Should().BeTrue();
        RenderedTexts(FindWorkspaceView(host)).Should()
            .Contain("Log tail was truncated by host bounds.");
    }
}
