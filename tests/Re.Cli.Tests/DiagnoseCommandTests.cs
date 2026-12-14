using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.Diagnostics;
using Re.Cli.App;
using Re.Product;

namespace Re.Cli.Tests;

/// <summary>The platform diagnostic surface discovers IDiagnostics on the existing game card,
/// validates declared sources, and normalizes a game's report before any surface sees it.</summary>
public sealed class DiagnoseCommandTests
{
    [Fact]
    public async Task DiagnoseDeduplicatesSortsAndBoundsFindings()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame());
        var adapter = new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry));

        var result = await adapter.ExecuteAsync(
            "diagnose",
            new DiagnoseInput(Game: "eco:test", Instance: "main"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var report = result.Payload.Should().BeOfType<DiagnosticReport>().Subject;
        report.GameId.Should().Be("eco:test");
        report.InstanceId.Should().Be("main");
        report.Sources.Should().ContainSingle(source =>
            source.Id == "log" && Path.IsPathFullyQualified(source.Path));
        report.Findings.Select(finding => finding.Code)
            .Should().Equal("test.error", "test.warning");
        var error = report.Findings[0];
        error.Severity.Should().Be(DiagnosticSeverities.Error);
        error.Evidence.Should().HaveCount(5);
        error.Evidence.Should().OnlyContain(evidence =>
            !evidence.Excerpt.Contains('\n') && evidence.Excerpt.Length <= 501);
        report.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task StrictFailsOnlyWhenAnErrorFindingExists()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame());
        var adapter = new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry));

        var refused = await adapter.ExecuteAsync(
            "diagnose",
            new DiagnoseInput(Game: "eco:test", Instance: "main", Strict: true),
            new NoContext(),
            CancellationToken.None);

        refused.Succeeded.Should().BeFalse();
        refused.Error!.Code.Should().Be("diagnostics.findings");
        refused.Payload.Should().BeOfType<DiagnosticReport>();

        var clean = await adapter.ExecuteAsync(
            "diagnose",
            new DiagnoseInput(Game: "eco:test", Instance: "clean", Strict: true),
            new NoContext(),
            CancellationToken.None);
        clean.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task MissingCapabilitySourceAndAmbiguityAreTypedRefusals()
    {
        var empty = await new DiagnosticOperationsAdapter(
                new DiagnosticsWorkflow(new GameStatusRegistry()))
            .ExecuteAsync(
                "diagnose", new DiagnoseInput(Instance: "main"), new NoContext(),
                CancellationToken.None);
        empty.Error!.Code.Should().Be(DiagnosticErrorCodes.NoCapability);

        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame());
        registry.Add(new FakeGame("eco:other"));
        var ambiguous = await new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry))
            .ExecuteAsync(
                "diagnose", new DiagnoseInput(Instance: "main"), new NoContext(),
                CancellationToken.None);
        ambiguous.Error!.Code.Should().Be(DiagnosticErrorCodes.AmbiguousGame);

        var source = await new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry))
            .ExecuteAsync(
                "diagnose",
                new DiagnoseInput(Game: "eco:test", Instance: "main", Source: "missing"),
                new NoContext(),
                CancellationToken.None);
        source.Error!.Code.Should().Be(DiagnosticErrorCodes.NoSource);

        var omitted = await new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry))
            .ExecuteAsync(
                "diagnose", new DiagnoseInput(Game: "eco:test"), new NoContext(),
                CancellationToken.None);
        omitted.Succeeded.Should().BeTrue();
        omitted.Payload.Should().BeOfType<DiagnosticReport>()
            .Which.InstanceId.Should().Be(ContentInstanceIds.Single);
    }

    [Fact]
    public async Task OmittedInstanceResolvesSelectedOrSingleInstance()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame
        {
            Instances =
            [
                Instance("main"),
                Instance("alt"),
            ],
            SelectedInstanceId = "alt",
        });
        var adapter = new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry));

        var selected = await adapter.ExecuteAsync(
            "diagnose", new DiagnoseInput(Game: "eco:test"),
            new NoContext(), CancellationToken.None);

        selected.Succeeded.Should().BeTrue();
        selected.Payload.Should().BeOfType<DiagnosticReport>()
            .Which.InstanceId.Should().Be("alt");

        var singleRegistry = new GameStatusRegistry();
        singleRegistry.Add(new FakeGame { Instances = [Instance("only")] });
        var single = await new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(singleRegistry))
            .ExecuteAsync(
                "diagnose", new DiagnoseInput(Game: "eco:test"),
                new NoContext(), CancellationToken.None);
        single.Succeeded.Should().BeTrue();
        single.Payload.Should().BeOfType<DiagnosticReport>()
            .Which.InstanceId.Should().Be("only");
    }

    [Fact]
    public async Task AmbiguousAndExplicitUnknownInstancesAreRefused()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame
        {
            Instances = [Instance("one"), Instance("two")],
        });
        var adapter = new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry));

        var ambiguous = await adapter.ExecuteAsync(
            "diagnose", new DiagnoseInput(Game: "eco:test"),
            new NoContext(), CancellationToken.None);
        ambiguous.Succeeded.Should().BeFalse();
        ambiguous.Error!.Code.Should().Be(DiagnosticErrorCodes.NoInstance);

        var unknown = await adapter.ExecuteAsync(
            "diagnose", new DiagnoseInput(Game: "eco:test", Instance: "missing"),
            new NoContext(), CancellationToken.None);
        unknown.Succeeded.Should().BeFalse();
        unknown.Error!.Code.Should().Be(DiagnosticErrorCodes.NoInstance);
    }

    [Fact]
    public async Task ReportForAnotherInstanceIsAnInvalidReport()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame { ReportInstanceId = "other" });
        var adapter = new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry));

        var result = await adapter.ExecuteAsync(
            "diagnose", new DiagnoseInput(Game: "eco:test", Instance: "main"),
            new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(DiagnosticErrorCodes.InvalidReport);
    }

    private static LauncherInstanceView Instance(string id) => new(
        id, id, "eco:test", null,
        Selected: false, Installed: true, PendingInstall: false, AccountId: null);

    [Fact]
    public async Task NullSourceListBecomesAnEmptyListWithAWarning()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame { NullSources = true });
        var adapter = new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry));

        var result = await adapter.ExecuteAsync(
            "diagnose", new DiagnoseInput(Game: "eco:test", Instance: "main"),
            new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var report = result.Payload.Should().BeOfType<DiagnosticReport>().Subject;
        report.Sources.Should().BeEmpty();
        report.Warnings.Should().Contain(warning =>
            warning.Contains("no diagnostic sources", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ANullSourceEntryIsAnInvalidReport()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame { NullSourceEntry = true });
        var adapter = new DiagnosticOperationsAdapter(new DiagnosticsWorkflow(registry));

        var result = await adapter.ExecuteAsync(
            "diagnose", new DiagnoseInput(Game: "eco:test", Instance: "main"),
            new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(DiagnosticErrorCodes.InvalidReport);
    }

    private sealed class FakeGame(string gameId = "eco:test") : IGameStatus, IDiagnostics
    {
        public string Id => gameId;

        public string DisplayName => "Test game";

        public string GameId => gameId;

        public bool NullSources { get; init; }

        public bool NullSourceEntry { get; init; }

        public IReadOnlyList<LauncherInstanceView> Instances { get; init; } = [];

        public string? SelectedInstanceId { get; init; }

        public string? ReportInstanceId { get; init; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", [])
            {
                Instances = Instances,
                SelectedInstanceId = SelectedInstanceId,
            });

        public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
            string instanceId,
            CancellationToken ct = default) =>
            NullSourceEntry
                ? Task.FromResult<IReadOnlyList<DiagnosticSource>>([null!])
                : NullSources
                ? Task.FromResult<IReadOnlyList<DiagnosticSource>>(null!)
                : Task.FromResult<IReadOnlyList<DiagnosticSource>>(
                [
                    new(
                        "log",
                        DiagnosticSourceKinds.SessionLog,
                        Path.Combine(Path.GetTempPath(), "diagnose-test.log"),
                        "diagnose-test.log"),
                ]);

        public Task<DiagnosticReport> DiagnoseAsync(
            DiagnosticRequest request,
            CancellationToken ct = default)
        {
            if (request.SourceId is { Length: > 0 } source && source != "log")
            {
                throw new DiagnosticException(
                    DiagnosticErrorCodes.NoSource, "unknown source");
            }

            var findings = request.InstanceId == "clean"
                ? new List<DiagnosticFinding>
                {
                    new("test.info", DiagnosticSeverities.Info, "Info", "Nothing blocking."),
                }
                : new List<DiagnosticFinding>
                {
                    new("test.warning", DiagnosticSeverities.Warning, "Warning", "Older duplicate."),
                    new("test.error", DiagnosticSeverities.Error, "Error", "Blocking.", "rl fix")
                    {
                        Evidence = Enumerable.Range(1, 8)
                            .Select(index => new DiagnosticEvidence(
                                "log", index, "line " + index))
                            .ToArray(),
                    },
                };
            return Task.FromResult(new DiagnosticReport(
                GameId,
                ReportInstanceId ?? request.InstanceId,
                "2026-01-01T00:00:00Z",
                findings,
                [])
            {
                Sources =
                [
                    new(
                        "log",
                        DiagnosticSourceKinds.SessionLog,
                        Path.Combine(Path.GetTempPath(), "diagnose-test.log"),
                        "diagnose-test.log"),
                ],
            });
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new Re.Testing.InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
