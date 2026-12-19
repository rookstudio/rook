using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.Diagnostics;
using Re.Cli.App;
using Re.Module.Sdk;
using Re.Modules.Assets;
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

    [Fact]
    public async Task CliDiagnoseMergesInstalledPackFindingsWithCompiledFindings()
    {
        var directory = Directory.CreateTempSubdirectory("rl-diagnose-pack-");
        try
        {
            var instanceRoot = Path.Combine(directory.FullName, "instance");
            Directory.CreateDirectory(Path.Combine(instanceRoot, "logs"));
            var log = Path.Combine(instanceRoot, "logs", "latest.log");
            await File.WriteAllTextAsync(
                log,
                "ERROR BOOM Authorization: Bearer abcdefghijklmnop\n");
            var assetRoot = Path.Combine(directory.FullName, "assets");
            var archive = Path.Combine(directory.FullName, "pack.zip");
            using (var stream = File.Create(archive))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                WriteZipEntry(zip, "assets.json", """
                    {"schemaVersion":1,"id":"library.diagnostics","version":"1.0.0",
                     "kind":"diagnostics","displayName":"Library rules","entry":"rules.json"}
                    """);
                WriteZipEntry(zip, "rules.json", """
                    {"schemaVersion":1,"kind":"diagnostics-rule-pack","id":"library.diagnostics",
                     "version":"1.0.0","displayName":"Library rules","namespace":"library",
                     "gameIds":["eco:example"],
                     "rules":[{"id":"log.boom","severity":"error","title":"Pack boom",
                       "detail":"Pack boom detail",
                       "match":[{"all":[{"literal":"BOOM"}]}],
                       "next":{"kind":"view-source","sourceKind":"session-log"}}]}
                    """);
            }
            await using (var hashStream = File.OpenRead(archive))
            {
                var sha = Convert.ToHexString(await SHA256.HashDataAsync(hashStream))
                    .ToLowerInvariant();
                await new AssetPackageInstaller(assetRoot).InstallAsync(archive, sha);
            }

            var game = new PackGame(
                [
                    new DiagnosticSource(
                        "log",
                        DiagnosticSourceKinds.SessionLog,
                        log,
                        "latest.log")
                    {
                        Root = instanceRoot,
                    },
                ]);
            var registry = new GameStatusRegistry();
            registry.Add(game);
            var harness = await SurfaceFixture.BuildCliAsync(
                SurfaceFixture.ConfigDir(),
                (DiagnosticsProductPlugin.Id,
                    new DiagnosticsProductPlugin(
                        registry,
                        new DiagnosticPackCatalog(assetRoot, DiagnosticPackRevocation.None)),
                    TrustLevel.Trusted));

            var result = await harness.RunAsync(
                "--json", "diagnose", "--game", "eco:example", "--instance", "main");

            result.Exit.Should().Be(0, result.Written);
            using var document = JsonDocument.Parse(result.Written.Trim());
            var data = document.RootElement.GetProperty("data");
            var findings = data.GetProperty("findings").EnumerateArray().ToArray();
            findings.Select(finding => finding.GetProperty("code").GetString())
                .Should().Equal("library.log.boom", "test.compiled");
            var packFinding = findings[0];
            packFinding.GetProperty("title").GetString().Should().Be("Pack boom");
            var excerpt = packFinding.GetProperty("evidence").EnumerateArray().Single()
                .GetProperty("excerpt").GetString();
            excerpt.Should().NotContain("abcdefghijklmnop").And.Contain("[redacted]");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void WriteZipEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private sealed class PackGame(IReadOnlyList<DiagnosticSource> sources) : IGameStatus, IDiagnostics
    {
        public string Id => "eco:example";

        public string GameId => Id;

        public string DisplayName => "Example";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", [])
            {
                Instances =
                [
                    new LauncherInstanceView(
                        "main", "Main", Id, "1.20.4",
                        Selected: true, Installed: true, PendingInstall: false, AccountId: null),
                ],
                SelectedInstanceId = "main",
            });

        public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
            string instanceId,
            CancellationToken ct = default) => Task.FromResult(sources);

        public Task<DiagnosticReport> DiagnoseAsync(
            DiagnosticRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(new DiagnosticReport(
                Id,
                request.InstanceId,
                "2026-01-01T00:00:00Z",
                [
                    new DiagnosticFinding(
                        "test.compiled",
                        DiagnosticSeverities.Warning,
                        "Compiled warning",
                        "Compiled detail"),
                ],
                []));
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
