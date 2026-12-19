using System.Text;
using FluentAssertions;
using Re.Application.Diagnostics;
using Re.Product;

namespace Re.Application.Tests.Diagnostics;

public sealed class DiagnosticsWorkflowTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "diag-workflow-" + Guid.NewGuid().ToString("n"));
    private readonly string _assetRoot;

    public DiagnosticsWorkflowTests()
    {
        Directory.CreateDirectory(_root);
        _assetRoot = Path.Combine(_root, "assets");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task MergesPackAndCompiledFindingsWithProvenanceAndDedupe()
    {
        var instanceRoot = Path.Combine(_root, "instance");
        var log = WriteFileUnder(instanceRoot, "logs/latest.log",
            "BOOM Authorization: Bearer abcdefghijklmnop\n");
        InstallPack(
            "library.diagnostics",
            "1.0.0",
            PackJson(
                "library.diagnostics",
                "library",
                ["eco:example"],
                [
                    RuleJson(
                        "log.boom",
                        "error",
                        "Pack boom",
                        "Pack boom detail",
                        "0.9",
                        "BOOM",
                        next: """{ "kind": "view-source", "sourceKind": "session-log" }"""),
                    RuleJson("log.other", "warning", "Other", "Other detail", "0.5", "never"),
                ]));
        var game = new FakeGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "log",
                    DiagnosticSourceKinds.SessionLog,
                    log,
                    "latest.log")
                {
                    Root = instanceRoot,
                },
            ],
            CompiledFindings =
            [
                new DiagnosticFinding(
                    "library.log.boom",
                    DiagnosticSeverities.Info,
                    "Compiled duplicate",
                    "Should lose to the pack error."),
                new DiagnosticFinding(
                    "test.compiled",
                    DiagnosticSeverities.Warning,
                    "Compiled warning",
                    "Compiled detail",
                    "rl fix"),
            ],
        };
        var registry = Registry(game);
        var workflow = Workflow(registry);

        var run = await workflow.DiagnoseRunAsync(
            "eco:example",
            new DiagnosticRequest("main"));

        run.Report.Findings.Select(finding => finding.Code).Should().Equal(
            "library.log.boom", "test.compiled");
        var packFinding = run.Report.Findings[0];
        packFinding.Title.Should().Be("Pack boom");
        packFinding.Severity.Should().Be(DiagnosticSeverities.Error);
        packFinding.Next.Should().BeNull();
        packFinding.Evidence.Should().ContainSingle();
        packFinding.Evidence[0].SourceId.Should().Be("log");
        packFinding.Evidence[0].Excerpt.Should().NotContain("abcdefghijklmnop");
        packFinding.Evidence[0].Excerpt.Should().Contain("[redacted]");

        var metadata = run.Findings.Single(item => item.Code == "library.log.boom");
        metadata.TitleKey.Should().Be("diagnostics.library.log.boom.title");
        metadata.DetailKey.Should().Be("diagnostics.library.log.boom.detail");
        metadata.PackId.Should().Be("library.diagnostics");
        metadata.Next.Should().Be(new DiagnosticRuleNext("view-source", "session-log"));

        var compiled = run.Findings.Single(item => item.Code == "test.compiled");
        compiled.TitleKey.Should().BeNull();
        compiled.Next.Should().BeNull();
        compiled.PackId.Should().BeNull();

        run.Sources.Should().ContainSingle();
        run.Sources[0].Id.Should().Be("log");
        run.Sources[0].DisplayName.Should().Be("latest.log");
        typeof(DiagnosticSourceView).GetProperties()
            .Select(property => property.Name).Should().NotContain("Path");
        run.Stats.PacksEvaluated.Should().Be(1);
        run.Stats.RulesEvaluated.Should().Be(2);
        run.Stats.SourcesRead.Should().Be(1);
        run.Stats.Truncated.Should().BeFalse();
        run.Stats.RuleCatalogDigest.Should().HaveLength(64);
        run.Report.Sources.Should().ContainSingle()
            .Which.Path.Should().Be(Path.GetFullPath(log));
        run.Report.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task SourceIdFilterSkipsOtherDeclaredSourcesForPackRules()
    {
        var instanceRoot = Path.Combine(_root, "instance-filter");
        var first = WriteFileUnder(instanceRoot, "logs/a.log", "BOOM\n");
        var second = WriteFileUnder(instanceRoot, "logs/b.log", "quiet\n");
        InstallPack(
            "library.diagnostics",
            "1.0.0",
            PackJson(
                "library.diagnostics",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]));
        var game = new FakeGame
        {
            Sources =
            [
                new DiagnosticSource("a", DiagnosticSourceKinds.SessionLog, first, "a.log")
                {
                    Root = instanceRoot,
                },
                new DiagnosticSource("b", DiagnosticSourceKinds.SessionLog, second, "b.log")
                {
                    Root = instanceRoot,
                },
            ],
            CompiledFindings =
            [
                new DiagnosticFinding("test.compiled", DiagnosticSeverities.Info, "C", "D"),
            ],
        };
        var workflow = Workflow(Registry(game));

        var run = await workflow.DiagnoseRunAsync(
            "eco:example",
            new DiagnosticRequest("main", SourceId: "b"));

        run.Report.Findings.Select(finding => finding.Code).Should().Equal("test.compiled");
        run.Stats.SourcesRead.Should().Be(1);
        game.LastRequest!.SourceId.Should().Be("b");
    }

    [Fact]
    public async Task MergedFindingsAreCappedAtOneHundredAfterNormalization()
    {
        var instanceRoot = Path.Combine(_root, "instance-cap");
        var log = WriteFileUnder(instanceRoot, "logs/latest.log", "trigger\n");
        var rules = new List<string>();
        for (var index = 0; index < 60; index++)
        {
            rules.Add(RuleJson(
                $"pack.rule{index:00}",
                "error",
                $"Pack {index}",
                "Pack detail",
                "1",
                "trigger"));
        }
        InstallPack(
            "library.cap",
            "1.0.0",
            PackJson("library.cap", "library", ["eco:example"], rules));
        var compiled = Enumerable.Range(0, 50)
            .Select(index => new DiagnosticFinding(
                $"test.rule{index:00}",
                DiagnosticSeverities.Error,
                $"Compiled {index}",
                "Compiled detail"))
            .ToArray();
        var game = new FakeGame
        {
            Sources =
            [
                new DiagnosticSource("log", DiagnosticSourceKinds.SessionLog, log, "latest.log")
                {
                    Root = instanceRoot,
                },
            ],
            CompiledFindings = compiled,
        };
        var workflow = Workflow(Registry(game));

        var run = await workflow.DiagnoseRunAsync("eco:example", new DiagnosticRequest("main"));

        run.Report.Findings.Should().HaveCount(DiagnosticsWorkflow.MaximumFindings);
        run.Findings.Should().HaveCount(DiagnosticsWorkflow.MaximumFindings);
        run.Report.Findings.Select(finding => finding.Code).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task InvalidPackIsSkippedWithWarningAndCompiledFindingsSurvive()
    {
        InstallPack("library.broken", "1.0.0", "{ not valid json");
        var game = new FakeGame
        {
            CompiledFindings =
            [
                new DiagnosticFinding("test.compiled", DiagnosticSeverities.Warning, "C", "D"),
            ],
        };
        var workflow = Workflow(Registry(game));

        var run = await workflow.DiagnoseRunAsync("eco:example", new DiagnosticRequest("main"));

        run.Report.Findings.Should().ContainSingle()
            .Which.Code.Should().Be("test.compiled");
        run.Report.Warnings.Should().Contain(warning =>
            warning.Contains("library.broken", StringComparison.Ordinal)
            && warning.Contains("invalid", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MissingRootSkipsHostSourceEvaluationWithBoundedWarning()
    {
        var file = WriteFileUnder(_root, "legacy/logs/latest.log", "BOOM\n");
        InstallPack(
            "library.diagnostics",
            "1.0.0",
            PackJson(
                "library.diagnostics",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]));
        var game = new FakeGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "log",
                    DiagnosticSourceKinds.SessionLog,
                    file,
                    "latest.log"),
            ],
            CompiledFindings =
            [
                new DiagnosticFinding("test.compiled", DiagnosticSeverities.Info, "C", "D"),
            ],
        };
        var workflow = Workflow(Registry(game));

        var run = await workflow.DiagnoseRunAsync("eco:example", new DiagnosticRequest("main"));

        run.Report.Findings.Should().ContainSingle()
            .Which.Code.Should().Be("test.compiled");
        run.Report.Warnings.Should().Contain(warning =>
            warning.Contains("no containment root", StringComparison.Ordinal));
        run.Stats.SourcesRead.Should().Be(0);
    }

    [Fact]
    public async Task EscapeAndSymlinkSourcesAreRefusedWhileOtherSourcesStillMatch()
    {
        var instanceRoot = Path.Combine(_root, "instance-links");
        var real = WriteFileUnder(instanceRoot, "logs/real.log", "BOOM\n");
        var link = Path.Combine(instanceRoot, "logs", "link.log");
        File.CreateSymbolicLink(link, real);
        var outside = WriteFileUnder(Path.Combine(_root, "outside"), "outside.log", "BOOM\n");
        InstallPack(
            "library.diagnostics",
            "1.0.0",
            PackJson(
                "library.diagnostics",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]));
        var game = new FakeGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "escape",
                    DiagnosticSourceKinds.SessionLog,
                    outside,
                    "outside.log")
                {
                    Root = instanceRoot,
                },
                new DiagnosticSource(
                    "link",
                    DiagnosticSourceKinds.SessionLog,
                    link,
                    "link.log")
                {
                    Root = instanceRoot,
                },
                new DiagnosticSource(
                    "real",
                    DiagnosticSourceKinds.SessionLog,
                    real,
                    "real.log")
                {
                    Root = instanceRoot,
                },
            ],
        };
        var workflow = Workflow(Registry(game));

        var run = await workflow.DiagnoseRunAsync("eco:example", new DiagnosticRequest("main"));

        run.Report.Findings.Should().ContainSingle()
            .Which.Evidence.Should().ContainSingle()
            .Which.SourceId.Should().Be("real");
        run.Report.Warnings.Should().Contain(warning =>
            warning.Contains("'escape'", StringComparison.Ordinal)
            && warning.Contains("outside its declared containment root", StringComparison.Ordinal));
        run.Report.Warnings.Should().Contain(warning =>
            warning.Contains("'link'", StringComparison.Ordinal)
            && warning.Contains("link", StringComparison.Ordinal));
    }

    [Fact]
    public void CatalogExcludesRevokedAndUnverifiedRegistryPacks()
    {
        var sha = new string('b', 64);
        InstallPack(
            "library.revoked",
            "1.0.0",
            PackJson(
                "library.revoked",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]),
            origin: DiagnosticAssetOrigins.Local,
            sha: sha);
        var revocation = new DiagnosticPackRevocation(
            (id, version, digest) =>
                id == "library.revoked" && version == "1.0.0" && digest == sha ? "withdrawn" : null,
            verified: true);
        var catalog = new DiagnosticPackCatalog(_assetRoot, revocation);

        var snapshot = catalog.Load();

        snapshot.Packs.Should().BeEmpty();
        snapshot.Warnings.Should().Contain(warning =>
            warning.Contains("library.revoked", StringComparison.Ordinal)
            && warning.Contains("revoked", StringComparison.Ordinal));
    }

    [Fact]
    public void UnverifiedRegistryPackFailsClosedWhileLocalPackRemainsPinned()
    {
        InstallPack(
            "library.registry",
            "1.0.0",
            PackJson(
                "library.registry",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]),
            origin: DiagnosticAssetOrigins.Registry);
        InstallPack(
            "library.local",
            "1.0.0",
            PackJson(
                "library.local",
                "library",
                ["eco:example"],
                [RuleJson("log.local", "warning", "Local", "Local detail", "1", "BOOM")]),
            origin: DiagnosticAssetOrigins.Local);
        var catalog = new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None);

        var snapshot = catalog.Load();

        snapshot.Packs.Select(pack => pack.Pack.Id).Should().Equal("library.local");
        snapshot.Warnings.Should().Contain(warning =>
            warning.Contains("library.registry", StringComparison.Ordinal)
            && warning.Contains("verified revocation", StringComparison.Ordinal));
    }

    [Fact]
    public void RuleCodeCollisionsResolveByRegistryPrecedenceAndDigestIsStable()
    {
        InstallPack(
            "library.a",
            "1.0.0",
            PackJson(
                "library.a",
                "library",
                ["eco:example"],
                [RuleJson("shared.rule", "error", "Registry", "Registry detail", "1", "BOOM")]),
            origin: DiagnosticAssetOrigins.Registry);
        InstallPack(
            "library.b",
            "1.0.0",
            PackJson(
                "library.b",
                "library",
                ["eco:example"],
                [RuleJson("shared.rule", "warning", "Local", "Local detail", "1", "BOOM")]),
            origin: DiagnosticAssetOrigins.Local);
        var catalog = new DiagnosticPackCatalog(
            _assetRoot,
            new DiagnosticPackRevocation((_, _, _) => null, verified: true));

        var first = catalog.Load();
        var second = catalog.Load();

        first.Packs.Select(pack => pack.Pack.Id).Should().Equal("library.a", "library.b");
        var rules = first.ApplicableRules("eco:example");
        rules.Should().ContainSingle();
        rules[0].Pack.Id.Should().Be("library.a");
        rules[0].Rule.Severity.Should().Be(DiagnosticSeverities.Error);
        first.Warnings.Should().Contain(warning =>
            warning.Contains("library.shared.rule", StringComparison.Ordinal)
            && warning.Contains("already emits", StringComparison.Ordinal));
        first.RuleCatalogDigest.Should().Be(second.RuleCatalogDigest);
        first.RuleCatalogDigest.Should().HaveLength(64);
    }

    [Fact]
    public async Task CorruptManifestYieldsWarningAndCompiledFindingsStillRun()
    {
        var directory = Path.Combine(_assetRoot, "library.corrupt", "1.0.0");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "assets.json"), "{ not json");
        File.WriteAllText(
            Path.Combine(directory, "rules.json"),
            PackJson(
                "library.corrupt",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]));
        var game = new FakeGame
        {
            CompiledFindings =
            [
                new DiagnosticFinding("test.compiled", DiagnosticSeverities.Warning, "C", "D"),
            ],
        };
        var workflow = Workflow(Registry(game));

        var run = await workflow.DiagnoseRunAsync("eco:example", new DiagnosticRequest("main"));

        run.Report.Findings.Should().ContainSingle()
            .Which.Code.Should().Be("test.compiled");
        run.Report.Warnings.Should().Contain(warning =>
            warning.Contains("library.corrupt", StringComparison.Ordinal)
            && warning.Contains("unusable assets.json", StringComparison.Ordinal));
    }

    [Fact]
    public void SymlinkedPackDirectoryIsRefusedWithWarning()
    {
        var target = Path.Combine(_root, "outside-pack");
        Directory.CreateDirectory(target);
        File.WriteAllText(
            Path.Combine(target, "assets.json"),
            """
            {"schemaVersion":1,"id":"library.linked","version":"1.0.0","kind":"diagnostics",
             "displayName":"Linked","entry":"rules.json"}
            """);
        File.WriteAllText(
            Path.Combine(target, "rules.json"),
            PackJson(
                "library.linked",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]));
        Directory.CreateDirectory(_assetRoot);
        var link = Path.Combine(_assetRoot, "library.linked");
        Directory.CreateSymbolicLink(link, target);
        var catalog = new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None);

        var snapshot = catalog.Load();

        snapshot.Packs.Should().BeEmpty();
        snapshot.Warnings.Should().Contain(warning =>
            warning.Contains("library.linked", StringComparison.Ordinal)
            && warning.Contains("link", StringComparison.Ordinal));
    }

    [Fact]
    public void SymlinkedReceiptDirectoryIsRefusedWithWarning()
    {
        var root = Path.Combine(_root, "assets-receipt-link");
        InstallPack(
            "library.receiptlink",
            "1.0.0",
            PackJson(
                "library.receiptlink",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]),
            assetRoot: root);
        var realReceipts = Path.Combine(_root, "real-receipts");
        Directory.Move(Path.Combine(root, ".receipts"), realReceipts);
        Directory.CreateSymbolicLink(Path.Combine(root, ".receipts"), realReceipts);
        var catalog = new DiagnosticPackCatalog(root, DiagnosticPackRevocation.None);

        var snapshot = catalog.Load();

        snapshot.Packs.Should().BeEmpty();
        snapshot.Warnings.Should().Contain(warning =>
            warning.Contains("library.receiptlink", StringComparison.Ordinal)
            && warning.Contains("receipt", StringComparison.OrdinalIgnoreCase)
            && warning.Contains("link", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SideAndLoaderFiltersMatchGameStatusFactsWhenInstanceFactsAreAbsent()
    {
        var instanceRoot = Path.Combine(_root, "instance-hoyo-like");
        var log = WriteFileUnder(instanceRoot, "logs/latest.log", "BOOM\n");
        InstallPack(
            "library.side",
            "1.0.0",
            PackJson(
                "library.side",
                "library",
                ["eco:example"],
                [RuleJson(
                    "log.boom",
                    "error",
                    "Boom",
                    "Boom detail",
                    "1",
                    "BOOM",
                    filters: """
                        { "loaders": ["bepinex5.loader"], "sides": ["client"] }
                        """)]));
        var source = new DiagnosticSource(
            "log",
            DiagnosticSourceKinds.SessionLog,
            log,
            "latest.log")
        {
            Root = instanceRoot,
        };
        var clientGame = new FakeGame
        {
            Sources = [source],
            InstanceFacts = new Dictionary<string, string>(StringComparer.Ordinal),
            StatusFacts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["loader"] = "bepinex5.loader",
                ["side"] = "client",
            },
        };

        var matching = await Workflow(Registry(clientGame)).DiagnoseRunAsync(
            "eco:example",
            new DiagnosticRequest("main"));
        matching.Report.Findings.Should().ContainSingle()
            .Which.Code.Should().Be("library.log.boom");

        var serverGame = new FakeGame
        {
            Sources = [source],
            InstanceFacts = new Dictionary<string, string>(StringComparer.Ordinal),
            StatusFacts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["loader"] = "bepinex5.loader",
                ["side"] = "server",
            },
        };
        var rejected = await Workflow(Registry(serverGame)).DiagnoseRunAsync(
            "eco:example",
            new DiagnosticRequest("main"));
        rejected.Report.Findings.Should().BeEmpty();
    }

    [Fact]
    public void MissingReceiptSkippedAndDigestChangesWithPackContent()
    {
        InstallPack(
            "library.noreceipt",
            "1.0.0",
            PackJson(
                "library.noreceipt",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]),
            writeReceipt: false,
            origin: DiagnosticAssetOrigins.Local);
        var catalog = new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None);
        var missing = catalog.Load();
        missing.Packs.Should().BeEmpty();
        missing.Warnings.Should().Contain(warning =>
            warning.Contains("no verified install receipt", StringComparison.Ordinal));

        Directory.Delete(Path.Combine(_assetRoot, "library.noreceipt"), recursive: true);
        InstallPack(
            "library.pack",
            "1.0.0",
            PackJson(
                "library.pack",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom", "Boom detail", "1", "BOOM")]));
        var first = catalog.Load();
        InstallPack(
            "library.pack",
            "1.0.0",
            PackJson(
                "library.pack",
                "library",
                ["eco:example"],
                [RuleJson("log.boom", "error", "Boom changed", "Boom detail", "1", "BOOM")]));
        var second = catalog.Load();
        first.RuleCatalogDigest.Should().NotBe(second.RuleCatalogDigest);
    }

    private DiagnosticsWorkflow Workflow(IGameStatusRegistry registry) =>
        new(
            registry,
            new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None));

    private static GameStatusRegistry Registry(FakeGame game)
    {
        var registry = new GameStatusRegistry();
        registry.Add(game);
        return registry;
    }

    private static string PackJson(
        string id,
        string @namespace,
        string[] gameIds,
        IEnumerable<string> rules) =>
        $$"""
        {
          "schemaVersion": 1,
          "kind": "diagnostics-rule-pack",
          "id": "{{id}}",
          "version": "1.0.0",
          "displayName": "Test rules",
          "namespace": "{{@namespace}}",
          "gameIds": [{{string.Join(", ", gameIds.Select(gameId => $"\"{gameId}\""))}}],
          "rules": [{{string.Join(", ", rules)}}]
        }
        """;

    private static string RuleJson(
        string id,
        string severity,
        string title,
        string detail,
        string confidence,
        string literal,
        string? next = null,
        string? filters = null)
    {
        var filterText = filters is null
            ? string.Empty
            : $"\n          \"filters\": {filters},";
        var nextText = next is null ? string.Empty : $", \"next\": {next}";
        return $$"""
        {
          "id": "{{id}}",
          "severity": "{{severity}}",
          "title": "{{title}}",
          "detail": "{{detail}}",
          "confidence": {{confidence}},{{filterText}}
          "match": [{ "all": [{ "literal": "{{literal}}" }] }]{{nextText}}
        }
        """;
    }

    private string InstallPack(
        string id,
        string version,
        string rulesJson,
        string entry = "rules.json",
        string origin = DiagnosticAssetOrigins.Local,
        string? sha = null,
        bool writeReceipt = true,
        string? assetRoot = null)
    {
        var root = assetRoot ?? _assetRoot;
        var directory = Path.Combine(root, id, version);
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "assets.json"),
            $$"""
            {"schemaVersion":1,"id":"{{id}}","version":"{{version}}","kind":"diagnostics",
             "displayName":"Test rules","entry":"{{entry}}"}
            """);
        File.WriteAllText(Path.Combine(directory, entry), rulesJson);
        if (writeReceipt)
        {
            DiagnosticAssetReceiptStore.Write(
                root,
                new DiagnosticAssetReceipt(
                    DiagnosticAssetReceipt.CurrentSchemaVersion,
                    id,
                    version,
                    "diagnostics",
                    sha ?? new string('a', 64),
                    origin,
                    origin == DiagnosticAssetOrigins.Registry,
                    entry));
        }
        return directory;
    }

    private static string WriteFileUnder(string root, string relative, string content)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class FakeGame : IGameStatus, IDiagnostics
    {
        public string Id => "eco:example";

        public string GameId => Id;

        public string DisplayName => "Example";

        public IReadOnlyList<DiagnosticSource> Sources { get; init; } = [];

        public IReadOnlyList<DiagnosticFinding> CompiledFindings { get; init; } = [];

        public IReadOnlyDictionary<string, string>? InstanceFacts { get; init; }

        public IReadOnlyDictionary<string, string> StatusFacts { get; init; } =
            new Dictionary<string, string>(StringComparer.Ordinal);

        public DiagnosticRequest? LastRequest { get; private set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id,
                DisplayName,
                true,
                "ready",
                [],
                null)
            {
                Instances =
                [
                    new LauncherInstanceView(
                        "main",
                        "Main",
                        Id,
                        "1.20.4",
                        Selected: true,
                        Installed: true,
                        PendingInstall: false,
                        AccountId: null)
                    {
                        Facts = InstanceFacts ?? new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["loader"] = "fabric",
                            ["side"] = "client",
                        },
                    },
                    new LauncherInstanceView(
                        "note",
                        "Note",
                        Id,
                        "1.20.4",
                        Selected: false,
                        Installed: true,
                        PendingInstall: false,
                        AccountId: null),
                ],
                SelectedInstanceId = "main",
                Facts = StatusFacts,
            });

        public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
            string instanceId,
            CancellationToken ct = default) =>
            Task.FromResult(Sources);

        public Task<DiagnosticReport> DiagnoseAsync(
            DiagnosticRequest request,
            CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.FromResult(new DiagnosticReport(
                Id,
                request.InstanceId,
                "2026-01-01T00:00:00Z",
                CompiledFindings,
                []));
        }
    }
}
