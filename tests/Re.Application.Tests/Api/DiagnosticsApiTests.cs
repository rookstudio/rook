using System.IO.Compression;
using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Application.Diagnostics;
using Re.Application.Launching;
using Re.Application.Tests.Diagnostics;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class DiagnosticsApiTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "diag-api-" + Guid.NewGuid().ToString("n"));
    private readonly string _assetRoot;
    private readonly string _instanceRoot;
    private readonly string _snapshotsRoot;
    private readonly string _launchOutputRoot;

    public DiagnosticsApiTests()
    {
        Directory.CreateDirectory(_root);
        _assetRoot = Path.Combine(_root, "assets");
        _instanceRoot = Path.Combine(_root, "instance");
        _snapshotsRoot = Path.Combine(_root, "data", "diagnostics", "last");
        _launchOutputRoot = Path.Combine(_root, "launch-outputs");
        Directory.CreateDirectory(_instanceRoot);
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
    public async Task Query_projects_pack_and_compiled_findings_without_paths_or_argv()
    {
        var log = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/latest.log",
            "[ERROR] BOOM Authorization: Bearer abcdefghijklmnop\n");
        DiagnosticTestData.InstallPack(
            _assetRoot,
            "library.diagnostics",
            "1.0.0",
            DiagnosticTestData.PackJson(
                "library.diagnostics",
                "library",
                [DiagnosticTestData.GameId],
                [
                    DiagnosticTestData.RuleJson(
                        "log.boom",
                        "error",
                        "Pack boom",
                        "Pack boom detail",
                        "0.9",
                        "BOOM",
                        next: """{ "kind": "view-source", "sourceKind": "session-log" }"""),
                ]));
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "log",
                    DiagnosticSourceKinds.SessionLog,
                    log,
                    "latest.log")
                {
                    Root = _instanceRoot,
                },
            ],
            CompiledFindings =
            [
                new DiagnosticFinding(
                    "test.compiled",
                    DiagnosticSeverities.Warning,
                    "Compiled warning",
                    "Compiled detail",
                    "rl fix --flag"),
            ],
        };
        var harness = BuildHarness([game]);

        var report = await harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
            new InstanceDiagnosticsQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId));

        report.GameId.Should().Be(DiagnosticTestData.GameId);
        report.InstanceId.Should().Be(DiagnosticTestData.InstanceId);
        report.GeneratedAt.Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        report.FromLastRun.Should().BeFalse();
        report.Stale.Should().BeFalse();
        report.StaleReason.Should().BeNull();
        report.Truncated.Should().BeFalse();
        report.SessionId.Should().BeNull();
        report.ExitCode.Should().BeNull();
        report.Sources.Should().ContainSingle().Which.Should().Be(
            new InstanceDiagnosticSource("log", DiagnosticSourceKinds.SessionLog, "latest.log"));
        report.Findings.Select(finding => finding.Code).Should().Equal(
            "library.log.boom",
            "test.compiled");

        var packFinding = report.Findings[0];
        packFinding.Severity.Should().Be(ApiSeverity.Error);
        packFinding.Title.Should().Be("Pack boom");
        packFinding.TitleKey.Should().Be("diagnostics.library.log.boom.title");
        packFinding.Detail.Should().Be("Pack boom detail");
        packFinding.DetailKey.Should().Be("diagnostics.library.log.boom.detail");
        packFinding.Confidence.Should().Be(0.9);
        packFinding.PackId.Should().Be("library.diagnostics");
        packFinding.Actions.Should().ContainSingle()
            .Which.Should().Be(new NextAction("view-source", "session-log"));
        var evidence = packFinding.Evidence.Should().ContainSingle().Subject;
        evidence.SourceId.Should().Be("log");
        evidence.Line.Should().Be(1);
        evidence.Excerpt.Should().NotContain("abcdefghijklmnop")
            .And.Contain("***");

        var compiled = report.Findings[1];
        compiled.Severity.Should().Be(ApiSeverity.Warning);
        compiled.TitleKey.Should().BeNull();
        compiled.DetailKey.Should().BeNull();
        compiled.PackId.Should().BeNull();
        compiled.Actions.Should().BeNull();

        report.RuleCatalogDigest.Should().HaveLength(64);
        report.CatalogGeneration.Should().Be("gen-1");
        report.StateRevision.Should().Be(harness.Runtime.State.Snapshot().Revision);
        report.DaemonEpoch.Should().Be(harness.Runtime.State.Snapshot().DaemonEpoch);

        var json = JsonSerializer.Serialize(
            report, ApplicationApiJsonContext.Default.InstanceDiagnosticsReport);
        json.Should().NotContain(_instanceRoot)
            .And.NotContain("abcdefghijklmnop")
            .And.NotContain("rl fix")
            .And.NotContain("\"path\"");
        Directory.Exists(_snapshotsRoot).Should().BeFalse(
            "an on-demand query never persists a snapshot");
        game.LastRequest.Should().NotBeNull();
        game.LastRequest!.TailLines.Should().Be(200);

        var filtered = await harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
            new InstanceDiagnosticsQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                SourceId: "log",
                TailLines: 50));
        filtered.Findings.Select(finding => finding.Code).Should().Equal(
            "library.log.boom",
            "test.compiled");
        game.LastRequest.SourceId.Should().Be("log");
        game.LastRequest.TailLines.Should().Be(50);
        Directory.Exists(_snapshotsRoot).Should().BeFalse();
    }

    [Fact]
    public async Task Query_and_log_reads_map_missing_capability_and_domain_errors()
    {
        var game = new DiagnosticTestGame();
        var noService = BuildHarness([game], wireDiagnostics: false);
        (await ErrorCodeAsync(() => noService.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(DiagnosticTestData.GameId, DiagnosticTestData.InstanceId))))
            .Should().Be(ApiErrorCodes.CapabilityUnavailable);
        (await ErrorCodeAsync(() => noService.Runtime.Api.GetLastInstanceDiagnosticsAsync(
                DiagnosticTestData.GameId, DiagnosticTestData.InstanceId)))
            .Should().Be(ApiErrorCodes.CapabilityUnavailable);
        (await ErrorCodeAsync(() => noService.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(DiagnosticTestData.GameId, DiagnosticTestData.InstanceId))))
            .Should().Be(ApiErrorCodes.CapabilityUnavailable);

        var noDiagnostics = BuildHarness([
            new StatusOnlyGame("eco:nodiag"),
        ]);
        (await ErrorCodeAsync(() => noDiagnostics.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery("eco:nodiag", DiagnosticTestData.InstanceId))))
            .Should().Be(DiagnosticErrorCodes.NoCapability);

        var harness = BuildHarness([game]);
        (await ErrorCodeAsync(() => harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(DiagnosticTestData.GameId, "missing"))))
            .Should().Be(DiagnosticErrorCodes.NoInstance);
        (await ErrorCodeAsync(() => harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: "missing"))))
            .Should().Be(DiagnosticErrorCodes.NoSource);
        (await ErrorCodeAsync(() => harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    TailLines: 0))))
            .Should().Be(DiagnosticErrorCodes.InvalidRequest);
        (await ErrorCodeAsync(() => harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    TailLines: 5001))))
            .Should().Be(DiagnosticErrorCodes.InvalidRequest);
        (await ErrorCodeAsync(() => harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery("", DiagnosticTestData.InstanceId))))
            .Should().Be(ApiErrorCodes.ArgumentInvalid);
        (await ErrorCodeAsync(() => harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(DiagnosticTestData.GameId, " "))))
            .Should().Be(ApiErrorCodes.ArgumentInvalid);

        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: "missing"))))
            .Should().Be(DiagnosticErrorCodes.NoSource);
        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    TailLines: 0))))
            .Should().Be(DiagnosticErrorCodes.InvalidRequest);
        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    MinimumLevel: "verbose"))))
            .Should().Be(DiagnosticErrorCodes.InvalidRequest);
        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    Contains: new string('x', 129)))))
            .Should().Be(DiagnosticErrorCodes.InvalidRequest);
    }

    [Fact]
    public async Task Query_warns_on_unreadable_or_escaping_sources_while_compiled_findings_survive()
    {
        var outside = DiagnosticTestData.WriteFileUnder(_root, "outside.log", "BOOM\n");
        DiagnosticTestData.InstallPack(
            _assetRoot,
            "library.warnings",
            "1.0.0",
            DiagnosticTestData.PackJson(
                "library.warnings",
                "library",
                [DiagnosticTestData.GameId],
                [DiagnosticTestData.RuleJson(
                    "log.never", "error", "Never", "Never detail", "1", "NEVER-MATCH")]));
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "missing",
                    DiagnosticSourceKinds.SessionLog,
                    Path.Combine(_instanceRoot, "logs", "missing.log"),
                    "missing.log")
                {
                    Root = _instanceRoot,
                },
                new DiagnosticSource(
                    "escape",
                    DiagnosticSourceKinds.SessionLog,
                    outside,
                    "outside.log")
                {
                    Root = _instanceRoot,
                },
            ],
            CompiledFindings =
            [
                new DiagnosticFinding(
                    "test.compiled",
                    DiagnosticSeverities.Info,
                    "Compiled",
                    "Survives a skipped source"),
            ],
        };
        var harness = BuildHarness([game]);

        var report = await harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
            new InstanceDiagnosticsQuery(DiagnosticTestData.GameId, DiagnosticTestData.InstanceId));

        report.Findings.Should().ContainSingle()
            .Which.Code.Should().Be("test.compiled");
        report.Warnings.Should().Contain(warning =>
                warning.Contains("missing", StringComparison.Ordinal)
                && warning.Contains("does not exist", StringComparison.Ordinal))
            .And.Contain(warning =>
                warning.Contains("escape", StringComparison.Ordinal)
                && warning.Contains("outside its declared containment root", StringComparison.Ordinal));

        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: "missing"))))
            .Should().Be(DiagnosticErrorCodes.SourceUnreadable);
        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: "escape"))))
            .Should().Be(DiagnosticErrorCodes.SourceUnreadable);
    }

    [Fact]
    public async Task Read_instance_log_returns_bounded_redacted_lines_and_filters()
    {
        var sessionLog = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/session.log",
            "[INFO] start Authorization: Bearer supersecrettoken123\n"
            + "[WARN] needle warning\n"
            + "[ERROR] needle error\n"
            + "[DEBUG] needle debug\n");
        var gameLog = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/game.log",
            "[ERROR] game only\n");
        var longLog = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/long.log",
            new string('x', 2500) + "\n");
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "session",
                    DiagnosticSourceKinds.SessionLog,
                    sessionLog,
                    "session.log")
                {
                    Root = _instanceRoot,
                },
                new DiagnosticSource(
                    "game",
                    DiagnosticSourceKinds.GameLog,
                    gameLog,
                    "game.log")
                {
                    Root = _instanceRoot,
                },
                new DiagnosticSource(
                    "long",
                    DiagnosticSourceKinds.GameLog,
                    longLog,
                    "long.log")
                {
                    Root = _instanceRoot,
                },
            ],
        };
        var harness = BuildHarness([game]);

        var tail = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                TailLines: 4));

        tail.GameId.Should().Be(DiagnosticTestData.GameId);
        tail.InstanceId.Should().Be(DiagnosticTestData.InstanceId);
        tail.Source.Should().Be(
            new InstanceDiagnosticSource("session", DiagnosticSourceKinds.SessionLog, "session.log"));
        tail.GeneratedAt.Should().Be(ApiFixtures.Start);
        tail.Lines.Select(line => line.Line).Should().Equal(1, 2, 3, 4);
        tail.Lines.Select(line => line.Level).Should().Equal("info", "warn", "error", "debug");
        tail.Lines[0].Text.Should().NotContain("supersecrettoken123")
            .And.Contain("***");
        tail.TotalLines.Should().Be(4);
        tail.StartLine.Should().Be(0);
        tail.Windowed.Should().BeFalse();
        tail.Truncated.Should().BeFalse();

        var window = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                TailLines: 2));
        window.Lines.Should().HaveCount(2);
        window.Lines.Select(line => line.Line).Should().Equal(3, 4);
        window.Lines.Select(line => line.Level).Should().Equal("error", "debug");
        window.TotalLines.Should().Be(4);
        window.StartLine.Should().Be(2);
        window.Windowed.Should().BeTrue();
        window.Truncated.Should().BeFalse();
        window.Warnings.Should().Contain(warning =>
            warning.Contains("requested line count", StringComparison.OrdinalIgnoreCase));

        var errorsOnly = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                MinimumLevel: "error"));
        errorsOnly.Lines.Should().ContainSingle()
            .Which.Text.Should().Contain("needle error");

        var contains = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                Contains: "needle"));
        contains.Lines.Should().HaveCount(3);
        contains.Lines.Select(line => line.Level).Should().Equal("warn", "error", "debug");

        var explicitSource = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                SourceId: "game"));
        explicitSource.Source!.Id.Should().Be("game");
        explicitSource.Lines.Should().ContainSingle()
            .Which.Text.Should().Contain("game only");

        var longTail = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                SourceId: "long"));
        longTail.Truncated.Should().BeTrue();
        longTail.Windowed.Should().BeFalse();
        longTail.Lines.Should().ContainSingle()
            .Which.Text.Length.Should().Be(2000);
        longTail.Warnings.Should().Contain(warning =>
            warning.Contains("shortened", StringComparison.OrdinalIgnoreCase));

        var json = JsonSerializer.Serialize(
            tail, ApplicationApiJsonContext.Default.InstanceLogTail);
        json.Should().NotContain(_instanceRoot)
            .And.NotContain("supersecrettoken123")
            .And.NotContain("\"path\"");
        (await File.ReadAllTextAsync(sessionLog)).Should().Contain("supersecrettoken123");
        Directory.Exists(_snapshotsRoot).Should().BeFalse(
            "reading a log never persists a snapshot");

        var noSources = BuildHarness([new DiagnosticTestGame()]);
        (await ErrorCodeAsync(() => noSources.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId))))
            .Should().Be(DiagnosticErrorCodes.NoSource);
    }

    [Fact]
    public async Task Read_instance_log_requires_a_declared_text_kind_and_rejects_config_or_unknown()
    {
        var config = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "config/settings.ini",
            "setting=value\n");
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "config",
                    DiagnosticSourceKinds.Config,
                    config,
                    "settings.ini")
                {
                    Root = _instanceRoot,
                },
                new DiagnosticSource(
                    "unknown",
                    "bogus-kind",
                    config,
                    "unknown.txt")
                {
                    Root = _instanceRoot,
                },
            ],
        };
        var harness = BuildHarness([game]);

        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId))))
            .Should().Be(DiagnosticErrorCodes.NoSource);
        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: "config"))))
            .Should().Be(DiagnosticErrorCodes.NoSource);
        (await ErrorCodeAsync(() => harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: "unknown"))))
            .Should().Be(DiagnosticErrorCodes.NoSource);
    }

    [Fact]
    public async Task Read_instance_log_bounds_worst_case_tail_to_the_reply_payload_budget()
    {
        var log = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/worst.log",
            string.Join('\n', Enumerable.Repeat(new string('é', 2500), 300)) + "\n");
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "log",
                    DiagnosticSourceKinds.SessionLog,
                    log,
                    "worst.log")
                {
                    Root = _instanceRoot,
                },
            ],
        };
        var harness = BuildHarness([game]);

        var tail = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                TailLines: 5000));

        var json = JsonSerializer.SerializeToUtf8Bytes(
            tail, ApplicationApiJsonContext.Default.InstanceLogTail);
        json.Length.Should().BeLessThanOrEqualTo(DiagnosticReplyBounds.MaximumPayloadBytes);
        tail.Truncated.Should().BeTrue();
        tail.Windowed.Should().BeTrue();
        tail.Lines.Should().NotBeEmpty();
        tail.Lines.Count.Should().BeLessThan(300);
        tail.Lines.Should().OnlyContain(line => line.Text.Length <= 2000);
        tail.Warnings.Should().Contain(warning =>
            warning.Contains("reply budget", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Query_redacts_and_bounds_legacy_metadata_sources_and_warnings()
    {
        var log = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/metadata.log",
            "[ERROR] nothing\n");
        var sources = new List<DiagnosticSource>
        {
            new(
                "log",
                DiagnosticSourceKinds.SessionLog,
                log,
                _instanceRoot + "/logs token: displaysecret")
            {
                Root = _instanceRoot,
            },
            new(
                "unknown",
                "bogus-kind",
                log,
                _instanceRoot + "/bogus")
            {
                Root = _instanceRoot,
            },
        };
        for (var index = 0; index < 33; index++)
        {
            sources.Add(new DiagnosticSource(
                $"extra-{index:D2}",
                DiagnosticSourceKinds.GameLog,
                log,
                _instanceRoot + $"/extra-{index:D2}")
            {
                Root = _instanceRoot,
            });
        }
        var evidence = Enumerable.Range(0, 6)
            .Select(index => new DiagnosticEvidence(
                _instanceRoot + "/src token: evidsecret",
                index,
                _instanceRoot + " token: excerptsecret " + new string('E', 700)))
            .ToArray();
        var warnings = Enumerable.Range(0, 70)
            .Select(index =>
                _instanceRoot + " token: warnsecret " + new string('W', 400))
            .ToArray();
        var game = new DiagnosticTestGame
        {
            Sources = sources,
            CompiledFindings =
            [
                new DiagnosticFinding(
                    "legacy." + new string('c', 150),
                    DiagnosticSeverities.Error,
                    _instanceRoot + " token: legacytitle " + new string('T', 400),
                    _instanceRoot + " token: legacydetail " + new string('D', 1500))
                {
                    Evidence = evidence,
                },
            ],
            Warnings = warnings,
        };
        var harness = BuildHarness([game]);

        var report = await harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
            new InstanceDiagnosticsQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId));

        report.Truncated.Should().BeTrue();
        report.Sources.Should().HaveCountLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumSourceViews);
        report.Sources.Should().NotContain(source => source.Kind == "bogus-kind");
        report.Sources.Select(source => source.Kind).Should().OnlyContain(kind =>
            kind == DiagnosticSourceKinds.SessionLog
            || kind == DiagnosticSourceKinds.GameLog
            || kind == DiagnosticSourceKinds.CrashReport
            || kind == DiagnosticSourceKinds.System
            || kind == DiagnosticSourceKinds.Config
            || kind == DiagnosticSourceKinds.SessionOutput);
        var finding = report.Findings.Should().ContainSingle().Subject;
        finding.Code.Length.Should().BeLessThanOrEqualTo(128);
        finding.Title.Length.Should().BeLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumTitleCharacters);
        finding.Detail.Length.Should().BeLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumDetailCharacters);
        finding.Evidence.Should().HaveCountLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumEvidencePerFinding);
        finding.Evidence.Should().OnlyContain(item =>
            item.Excerpt.Length <= DiagnosticSessionSnapshotStore.MaximumExcerptCharacters);
        report.Warnings.Should().HaveCountLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumWarnings);
        report.Warnings.Should().OnlyContain(warning =>
            warning.Length <= DiagnosticSessionSnapshotStore.MaximumWarningCharacters);
        report.Warnings.Should().Contain(warning =>
            warning.Contains("truncated", StringComparison.OrdinalIgnoreCase));

        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            report, ApplicationApiJsonContext.Default.InstanceDiagnosticsReport);
        bytes.Length.Should().BeLessThanOrEqualTo(DiagnosticReplyBounds.MaximumPayloadBytes);
        var json = JsonSerializer.Serialize(
            report, ApplicationApiJsonContext.Default.InstanceDiagnosticsReport);
        json.Should().NotContain(_instanceRoot)
            .And.NotContain("displaysecret")
            .And.NotContain("legacytitle")
            .And.NotContain("legacydetail")
            .And.NotContain("evidsecret")
            .And.NotContain("excerptsecret")
            .And.NotContain("warnsecret");
    }

    [Fact]
    public async Task Read_instance_log_gzip_budget_exhaustion_with_shortened_lines_reports_windowed()
    {
        var path = Path.Combine(_instanceRoot, "logs", "large.log.gz");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using (var file = File.Create(path))
        await using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(
                string.Join('\n', Enumerable.Repeat(new string('x', 3500), 5000)) + "\n");
            await gzip.WriteAsync(bytes);
        }
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "gzip",
                    DiagnosticSourceKinds.GameLog,
                    path,
                    "large.log.gz")
                {
                    Root = _instanceRoot,
                },
            ],
        };
        var harness = BuildHarness([game]);

        var tail = await harness.Runtime.Api.ReadInstanceLogAsync(
            new InstanceLogQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                SourceId: "gzip",
                TailLines: 5000));

        tail.Lines.Should().NotBeEmpty();
        tail.Windowed.Should().BeTrue(
            "decompression budget exhaustion is a bounded window even when compressed bytes are small");
        tail.Truncated.Should().BeTrue();
        tail.Warnings.Should().Contain(warning =>
            warning.Contains("bounded window", StringComparison.OrdinalIgnoreCase));
        tail.Warnings.Should().Contain(warning =>
            warning.Contains("shortened", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Read_instance_log_error_messages_sanitize_path_shaped_source_ids()
    {
        var log = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/source.log",
            "[INFO] value\n");
        var pathSourceId = _instanceRoot + "/source-id";
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    pathSourceId,
                    DiagnosticSourceKinds.SessionLog,
                    log,
                    "source.log"),
            ],
        };
        var harness = BuildHarness([game]);

        var unreadable = await Assert.ThrowsAsync<ApiException>(() =>
            harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: pathSourceId)));
        unreadable.Error.Code.Should().Be(DiagnosticErrorCodes.SourceUnreadable);
        unreadable.Message.Should().NotContain(_instanceRoot)
            .And.Contain("[path]");

        var missing = await Assert.ThrowsAsync<ApiException>(() =>
            harness.Runtime.Api.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    DiagnosticTestData.GameId,
                    DiagnosticTestData.InstanceId,
                    SourceId: pathSourceId + "-missing")));
        missing.Error.Code.Should().Be(DiagnosticErrorCodes.NoSource);
        missing.Message.Should().NotContain(_instanceRoot);
    }

    [Fact]
    public async Task Slow_older_capture_completing_after_newer_capture_keeps_newer_snapshot()
    {
        var log = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/race.log",
            "[ERROR] BOOM\n");
        var olderEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOlder = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "log",
                    DiagnosticSourceKinds.SessionLog,
                    log,
                    "race.log")
                {
                    Root = _instanceRoot,
                },
            ],
            BeforeDiagnoseAsync = async (_, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    olderEntered.TrySetResult();
                    await releaseOlder.Task.ConfigureAwait(false);
                }
            },
        };
        var harness = BuildHarness([game]);
        var older = new LaunchSessionStop(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId,
            "session-old",
            1,
            ApiFixtures.Start)
        {
            CaptureOrdinal = 10,
        };
        var newer = new LaunchSessionStop(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId,
            "session-new",
            2,
            ApiFixtures.Start.AddSeconds(1))
        {
            CaptureOrdinal = 20,
        };

        var olderCapture = harness.Service.CaptureSessionStopAsync(older);
        await olderEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await harness.Service.CaptureSessionStopAsync(newer);
        releaseOlder.TrySetResult();
        await olderCapture.WaitAsync(TimeSpan.FromSeconds(5));

        var stored = harness.Store.Read(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId);
        stored.Should().NotBeNull();
        stored!.SessionId.Should().Be("session-new");
        stored.ExitCode.Should().Be(2);
        stored.CapturedAt.Should().Be(newer.EndedAt);
        stored.CaptureOrdinal.Should().Be(20);
        var last = await harness.Runtime.Api.GetLastInstanceDiagnosticsAsync(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId);
        last.Should().NotBeNull();
        last!.SessionId.Should().Be("session-new");
        last.ExitCode.Should().Be(2);
    }

    [Fact]
    public async Task Capture_keeps_zero_sentinel_and_never_reserves_after_stop_time()
    {
        var log = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/zero.log",
            "[ERROR] BOOM\n");
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "log",
                    DiagnosticSourceKinds.SessionLog,
                    log,
                    "zero.log")
                {
                    Root = _instanceRoot,
                },
            ],
        };
        var harness = BuildHarness([game]);
        var timestamp = new DateTimeOffset(2026, 12, 19, 15, 0, 0, TimeSpan.Zero);
        harness.Store.Write(new InstanceDiagnosticsSnapshot(
            DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId,
            "session-zzz",
            9,
            timestamp,
            new string('a', 64),
            [],
            [],
            [],
            Truncated: false,
            RulesEvaluated: 0,
            PacksEvaluated: 0,
            SourcesRead: 0)
        {
            CapturedAt = timestamp,
            CaptureOrdinal = 0,
        });
        var ordinalPath = Path.Combine(_snapshotsRoot, ".snapshot.ordinal");
        File.ReadAllText(ordinalPath).Should().Be("0");

        await harness.Service.CaptureSessionStopAsync(new LaunchSessionStop(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId,
            "session-aaa",
            1,
            timestamp)
        {
            CaptureOrdinal = 0,
        });

        var stored = harness.Store.Read(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId);
        stored.Should().NotBeNull();
        stored!.SessionId.Should().Be("session-zzz");
        stored.ExitCode.Should().Be(9);
        File.ReadAllText(ordinalPath).Should().Be("0",
            "background capture must never reserve an ordinal after stop time");
    }

    [Fact]
    public async Task Query_bounds_report_to_the_reply_payload_budget()
    {
        var findings = Enumerable.Range(0, 100)
            .Select(index => new DiagnosticFinding(
                $"legacy.oversized{index:D3}",
                DiagnosticSeverities.Warning,
                new string('é', 300),
                new string('é', 1200))
            {
                Evidence = Enumerable.Range(0, 5)
                    .Select(line => new DiagnosticEvidence(
                        "log",
                        line + 1,
                        new string('é', 500)))
                    .ToArray(),
            })
            .ToArray();
        var harness = BuildHarness([
            new DiagnosticTestGame { CompiledFindings = findings },
        ]);

        var report = await harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
            new InstanceDiagnosticsQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId));

        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            report, ApplicationApiJsonContext.Default.InstanceDiagnosticsReport);
        bytes.Length.Should().BeLessThanOrEqualTo(DiagnosticReplyBounds.MaximumPayloadBytes);
        report.Truncated.Should().BeTrue();
        report.Findings.Should().NotBeEmpty().And.HaveCountLessThan(100);
        report.Warnings.Should().Contain(warning =>
            warning.Contains("reply budget", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Last_run_snapshot_roundtrips_staleness_and_corruption_safely()
    {
        var log = DiagnosticTestData.WriteFileUnder(
            _instanceRoot,
            "logs/latest.log",
            "[ERROR] BOOM Authorization: Bearer snapshottoken123\n");
        InstallPack("Pack title one");
        var game = new DiagnosticTestGame
        {
            Sources =
            [
                new DiagnosticSource(
                    "log",
                    DiagnosticSourceKinds.SessionLog,
                    log,
                    "latest.log")
                {
                    Root = _instanceRoot,
                },
            ],
        };
        var harness = BuildHarness([game]);

        (await harness.Runtime.Api.GetLastInstanceDiagnosticsAsync(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId))
            .Should().BeNull();

        await harness.Service.CaptureSessionStopAsync(
            new LaunchSessionStop(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId,
                "session-1",
                7,
                ApiFixtures.Start));

        var snapshotPath = harness.Store.PathFor(
            DiagnosticTestData.GameId, DiagnosticTestData.InstanceId);
        File.Exists(snapshotPath).Should().BeTrue();
        var fileText = await File.ReadAllTextAsync(snapshotPath);
        fileText.Should().NotContain(_instanceRoot)
            .And.NotContain("snapshottoken123");
        new FileInfo(snapshotPath).Length.Should().BeLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumSnapshotBytes);

        var last = await harness.Runtime.Api.GetLastInstanceDiagnosticsAsync(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId);
        last.Should().NotBeNull();
        last!.FromLastRun.Should().BeTrue();
        last.Stale.Should().BeFalse();
        last.StaleReason.Should().BeNull();
        last.SessionId.Should().Be("session-1");
        last.ExitCode.Should().Be(7);
        last.Findings.Should().ContainSingle()
            .Which.Title.Should().Be("Pack title one");
        last.GeneratedAt.Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        last.CatalogGeneration.Should().Be("gen-1");
        last.StateRevision.Should().Be(harness.Runtime.State.Snapshot().Revision);
        last.DaemonEpoch.Should().Be(harness.Runtime.State.Snapshot().DaemonEpoch);

        var beforeQuery = await File.ReadAllTextAsync(snapshotPath);
        _ = await harness.Runtime.Api.QueryInstanceDiagnosticsAsync(
            new InstanceDiagnosticsQuery(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId));
        (await File.ReadAllTextAsync(snapshotPath)).Should().Be(beforeQuery,
            "a query must never overwrite a persisted session snapshot");

        InstallPack("Pack title two");
        var stale = await harness.Runtime.Api.GetLastInstanceDiagnosticsAsync(
            DiagnosticTestData.GameId,
            DiagnosticTestData.InstanceId);
        stale.Should().NotBeNull();
        stale!.Stale.Should().BeTrue();
        stale.StaleReason.Should().Be("rules.changed");
        stale.Findings.Should().ContainSingle()
            .Which.Title.Should().Be("Pack title one");
        stale.RuleCatalogDigest.Should().NotBeNull();
        stale.RuleCatalogDigest!.Should().NotBe(
            new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None)
                .Load().RuleCatalogDigest);

        (await harness.Runtime.Api.GetLastInstanceDiagnosticsAsync(
                DiagnosticTestData.GameId,
                "other"))
            .Should().BeNull();

        await File.WriteAllTextAsync(snapshotPath, "{not-json");
        (await harness.Runtime.Api.GetLastInstanceDiagnosticsAsync(
                DiagnosticTestData.GameId,
                DiagnosticTestData.InstanceId))
            .Should().BeNull();
    }

    private void InstallPack(string title)
    {
        DiagnosticTestData.InstallPack(
            _assetRoot,
            "library.diagnostics",
            "1.0.0",
            DiagnosticTestData.PackJson(
                "library.diagnostics",
                "library",
                [DiagnosticTestData.GameId],
                [
                    DiagnosticTestData.RuleJson(
                        "log.boom",
                        "error",
                        title,
                        "Pack detail",
                        "1",
                        "BOOM"),
                ]));
    }

    private Harness BuildHarness(
        IReadOnlyList<IGameStatus> games,
        bool wireDiagnostics = true,
        DiagnosticPackRevocation? revocation = null,
        TimeProvider? time = null)
    {
        var registry = new GameStatusRegistry();
        foreach (var game in games)
            registry.Add(game);
        var packs = new DiagnosticPackCatalog(
            _assetRoot,
            revocation ?? DiagnosticPackRevocation.None);
        var outputs = new LaunchSessionOutputStore(_launchOutputRoot);
        var workflow = new DiagnosticsWorkflow(registry, packs, outputs, _launchOutputRoot);
        var store = new DiagnosticSessionSnapshotStore(_snapshotsRoot);
        var effectiveTime = time ?? new FixedTimeProvider(ApiFixtures.Start);
        var service = new InstanceDiagnosticsService(
            workflow,
            packs,
            store,
            outputs,
            _launchOutputRoot,
            effectiveTime);
        var dependencies = new ApplicationApiDependencies
        {
            Games = registry,
            Diagnostics = wireDiagnostics ? service : null,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = effectiveTime,
        };
        return new Harness(
            ApplicationRuntime.Create(dependencies),
            service,
            store,
            packs);
    }

    private static async Task<string> ErrorCodeAsync(Func<Task> action)
    {
        var exception = await Assert.ThrowsAsync<ApiException>(action);
        return exception.Error.Code;
    }

    private sealed record Harness(
        ApplicationRuntime Runtime,
        InstanceDiagnosticsService Service,
        DiagnosticSessionSnapshotStore Store,
        DiagnosticPackCatalog Packs);
}
