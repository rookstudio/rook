using FluentAssertions;
using Re.Application.Diagnostics;
using Re.GameKit;
using Re.Product;

namespace Re.Application.Tests.Diagnostics;

public sealed class DiagnosticRuleEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "diag-engine-" + Guid.NewGuid().ToString("n"));

    public DiagnosticRuleEngineTests() => Directory.CreateDirectory(_root);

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
    public async Task LiteralAtomsAreLiteralsNotRegex()
    {
        var file = WriteFile("regex.log", "ERROR [abc] xyz\n");
        var source = Source(file, root: _root);
        var wildcard = Rule("wildcard", atoms: [new DiagnosticRuleAtom(".*")]);
        var bracket = Rule("bracket", atoms: [new DiagnosticRuleAtom("[abc]")]);
        var caseSensitive = Rule("case", atoms: [new DiagnosticRuleAtom("error")]);
        var caseInsensitive = Rule("insensitive", atoms: [new DiagnosticRuleAtom("error", IgnoreCase: true)]);

        var result = await EvaluateAsync([wildcard, bracket, caseSensitive, caseInsensitive], [source]);

        result.Findings.Select(finding => finding.Rule.Code).Should().Equal(
            "library.bracket", "library.insensitive");
    }

    [Fact]
    public async Task ClauseMatchesAtomsInNonDecreasingLineOrderAndAllowsSameLine()
    {
        var file = WriteFile("order.log", "beta\nalpha beta\n");
        var source = Source(file);
        var rule = Rule("ordered", atoms: [new DiagnosticRuleAtom("alpha"), new DiagnosticRuleAtom("beta")]);

        var result = await EvaluateAsync([rule], [source]);

        var finding = result.Findings.Should().ContainSingle().Subject;
        finding.Evidence.Should().ContainSingle();
        finding.Evidence[0].Line.Should().Be(2);
        finding.Evidence[0].Excerpt.Should().Contain("alpha beta");
    }

    [Fact]
    public async Task BackwardsSequenceDoesNotMatchAndFirstSourceWins()
    {
        var first = WriteFile("first.log", "beta\nalpha\nalpha\nbeta\n");
        var second = WriteFile("second.log", "alpha beta\n");
        var sourceOne = Source(first, id: "first");
        var sourceTwo = Source(second, id: "second");
        var rule = Rule("ordered", atoms: [new DiagnosticRuleAtom("alpha"), new DiagnosticRuleAtom("beta")]);

        var result = await EvaluateAsync([rule], [sourceOne, sourceTwo]);

        var finding = result.Findings.Should().ContainSingle().Subject;
        finding.Evidence.Select(evidence => evidence.SourceId).Should().OnlyContain(id => id == "first");
        finding.Evidence.Select(evidence => evidence.Line).Should().Equal(2, 4);
    }

    [Fact]
    public async Task ClausesAreOrAndFirstMatchingClauseWins()
    {
        var file = WriteFile("clauses.log", "bbb\n");
        var source = Source(file);
        var rule = Rule(
            "clauses",
            clauses:
            [
                new DiagnosticRuleClause([new DiagnosticRuleAtom("aaa"), new DiagnosticRuleAtom("bbb")]),
                new DiagnosticRuleClause([new DiagnosticRuleAtom("bbb")]),
                new DiagnosticRuleClause([new DiagnosticRuleAtom("bbb")]),
            ]);

        var result = await EvaluateAsync([rule], [source]);

        result.Findings.Should().ContainSingle()
            .Which.Evidence.Should().ContainSingle()
            .Which.Line.Should().Be(1);
    }

    [Fact]
    public async Task EvidenceIsDistinctAndCappedAtThreeLines()
    {
        var file = WriteFile("evidence.log", "one\ntwo\nthree\nfour\n");
        var source = Source(file);
        var rule = Rule(
            "four",
            atoms:
            [
                new DiagnosticRuleAtom("one"),
                new DiagnosticRuleAtom("two"),
                new DiagnosticRuleAtom("three"),
                new DiagnosticRuleAtom("four"),
            ]);

        var result = await EvaluateAsync([rule], [source]);

        var evidence = result.Findings.Should().ContainSingle().Subject.Evidence;
        evidence.Should().HaveCount(3);
        evidence.Select(item => item.Line).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task FiltersAreAndedAndMissingFactsFailClosed()
    {
        var file = WriteFile("filters.log", "[INFO] trigger\n[ERROR] trigger\n");
        var source = Source(file);
        var matching = Rule(
            "filtered",
            filters: new DiagnosticRuleFilters(
                Loaders: ["fabric"],
                Sides: ["client"],
                Os: ["linux"],
                Arch: ["x64"],
                GameVersions: ["1.20.*"],
                SourceKinds: ["session-log"],
                Levels: ["error"]),
            atoms: [new DiagnosticRuleAtom("trigger")]);

        var hit = await EvaluateAsync([matching], [source], Context());
        hit.Findings.Should().ContainSingle()
            .Which.Evidence.Should().ContainSingle()
            .Which.Line.Should().Be(2);

        (await EvaluateAsync([matching], [source], Context(loader: null))).Findings.Should().BeEmpty();
        (await EvaluateAsync([matching], [source], Context(side: "server"))).Findings.Should().BeEmpty();
        (await EvaluateAsync([matching], [source], Context(os: "windows"))).Findings.Should().BeEmpty();
        (await EvaluateAsync([matching], [source], Context(arch: null))).Findings.Should().BeEmpty();
        (await EvaluateAsync([matching], [source], Context(gameVersion: "1.21"))).Findings.Should().BeEmpty();
        (await EvaluateAsync([matching], [source], Context(gameVersion: "1.20.4"))).Findings.Should().HaveCount(1);

        var otherKind = Source(file, id: "game", kind: DiagnosticSourceKinds.GameLog);
        (await EvaluateAsync([matching], [otherKind], Context())).Findings.Should().BeEmpty();
    }

    [Fact]
    public async Task LevelsFilterRejectsUnknownLevelLines()
    {
        var file = WriteFile("levels.log", "trigger\n[INFO] trigger\n[ERROR] trigger\n");
        var source = Source(file);
        var rule = Rule(
            "levelled",
            filters: new DiagnosticRuleFilters(null, null, null, null, null, null, ["error"]),
            atoms: [new DiagnosticRuleAtom("trigger")]);

        var result = await EvaluateAsync([rule], [source]);

        result.Findings.Should().ContainSingle()
            .Which.Evidence.Should().ContainSingle()
            .Which.Line.Should().Be(3);
    }

    [Fact]
    public async Task RedactionRunsBeforeMatchingAndOnExcerpts()
    {
        var file = WriteFile(
            "redact.log",
            "ERROR Authorization: Bearer abcdefghijklmnop secret-token tail\n");
        var source = Source(file);
        var match = Rule("redacted", atoms: [new DiagnosticRuleAtom("Authorization")]);
        var secretMatch = Rule("secret", atoms: [new DiagnosticRuleAtom("abcdefghijklmnop")]);
        var pack = new DiagnosticRulePack(
            "library.redact",
            "1.0.0",
            "Redact pack",
            "library",
            ["eco:example"],
            ["secret-token"],
            [match, secretMatch]);
        var result = await EvaluatePackRulesAsync(
            [
                new DiagnosticPackRule(pack, match),
                new DiagnosticPackRule(pack, secretMatch),
            ],
            [source]);

        var finding = result.Findings.Should().ContainSingle().Subject;
        finding.Rule.Code.Should().Be("library.redacted");
        var excerpt = finding.Evidence.Single().Excerpt;
        excerpt.Should().NotContain("abcdefghijklmnop");
        excerpt.Should().NotContain("secret-token");
        excerpt.Should().Contain("[redacted]");
    }

    [Fact]
    public async Task ExcerptIsSingleLineAndAtMostThreeHundredChars()
    {
        var line = "ERROR " + new string('x', 600);
        var file = WriteFile("long.log", line + "\n");
        var source = Source(file);
        var rule = Rule("long", atoms: [new DiagnosticRuleAtom("ERROR")]);

        var result = await EvaluateAsync([rule], [source]);

        var excerpt = result.Findings.Single().Evidence.Single().Excerpt;
        excerpt.Length.Should().BeLessThanOrEqualTo(300);
        excerpt.Should().NotContain("\n").And.NotContain("\r");
    }

    [Fact]
    public async Task TailClampBoundsReadAndWarns()
    {
        var lines = Enumerable.Range(1, 2500)
            .Select(index => index == 2499 ? "ERROR needle" : "[INFO] line " + index)
            .ToArray();
        var file = WriteFile("tail.log", string.Join('\n', lines) + "\n");
        var source = Source(file);
        var rule = Rule("needle", atoms: [new DiagnosticRuleAtom("needle")]);

        var result = await EvaluateAsync([rule], [source], tailLines: 5000);

        result.Truncated.Should().BeTrue();
        result.Warnings.Should().Contain(warning => warning.Contains("clamped", StringComparison.Ordinal));
        result.Findings.Should().ContainSingle()
            .Which.Evidence.Single().Line.Should().BeLessThan(2000);
    }

    [Fact]
    public async Task LargeWindowReadSetsTruncatedAndBoundedWarning()
    {
        var lines = Enumerable.Range(0, 2000)
            .Select(index => index == 1999
                ? "ERROR trigger"
                : "[INFO] " + new string('x', 300))
            .ToArray();
        var file = WriteFile("large-window.log", string.Join('\n', lines) + "\n");
        var source = Source(file);
        var rule = Rule("trigger", atoms: [new DiagnosticRuleAtom("trigger")]);

        var result = await EvaluateAsync([rule], [source], tailLines: 2000);

        result.Truncated.Should().BeTrue();
        result.Warnings.Should().Contain(warning =>
            warning.Contains("'log'", StringComparison.Ordinal)
            && warning.Contains("truncated", StringComparison.OrdinalIgnoreCase));
        result.Findings.Should().ContainSingle();
    }

    [Fact]
    public async Task CanonicalLoaderTokenInInstanceFactsMatchesLoaderFilter()
    {
        var file = WriteFile("loader.log", "[ERROR] trigger\n");
        var source = Source(file);
        var rule = Rule(
            "loader",
            filters: new DiagnosticRuleFilters(
                Loaders: ["bepinex5.loader"],
                Sides: ["client"],
                Os: null,
                Arch: null,
                GameVersions: null,
                SourceKinds: null,
                Levels: null),
            atoms: [new DiagnosticRuleAtom("trigger")]);
        var instance = new LauncherInstanceView(
            "main",
            "Main",
            "eco:example",
            "1.0.0",
            Selected: true,
            Installed: true,
            PendingInstall: false,
            AccountId: null)
        {
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["loader"] = "bepinex5.loader",
                ["side"] = "client",
            },
        };
        var context = DiagnosticEvaluationContext.Create("eco:example", "main", instance);

        var result = await EvaluateAsync([rule], [source], context);

        result.Findings.Should().ContainSingle();
    }

    [Fact]
    public async Task ProbeBudgetStopsDeterministicallyAndKeepsMatchedFindings()
    {
        var file = WriteFile(
            "budget.log",
            string.Join("\n", Enumerable.Repeat("aaaaaaaaaa", 2000)) + "\n");
        var source = Source(file);
        var first = Rule("first", atoms: [new DiagnosticRuleAtom("aaaaaaaaaa")]);
        var mismatchAtoms = new DiagnosticRuleAtom[]
        {
            new("zzz1"), new("zzz2"), new("zzz3"), new("zzz4"),
        };
        var mismatchClauses = Enumerable.Range(0, 8)
            .Select(_ => new DiagnosticRuleClause(mismatchAtoms))
            .ToArray();
        var rules = new List<DiagnosticPackRule>
        {
            new(Pack("library.budget", first), first),
        };
        for (var index = 0; index < 140; index++)
        {
            var rule = Rule($"miss{index}", clauses: mismatchClauses);
            rules.Add(new DiagnosticPackRule(Pack("library.budget", rule), rule));
        }

        var result = await EvaluatePackRulesAsync(rules, [source], tailLines: 2000);

        result.Findings.Should().ContainSingle()
            .Which.Rule.Code.Should().Be("library.first");
        result.Truncated.Should().BeTrue();
        result.Warnings.Should().Contain(DiagnosticRuleEngine.BudgetExhaustedWarning);
        result.RulesEvaluated.Should().BeLessThan(140);
    }

    [Fact]
    public async Task SourceCountIsCappedAtEightWithBudgetWarning()
    {
        var sources = new List<DiagnosticSource>();
        for (var index = 0; index < 9; index++)
        {
            var file = WriteFile(
                $"source-{index}.log",
                index == 8 ? "ERROR needle\n" : "[INFO] nothing\n");
            sources.Add(Source(file, id: $"source-{index}"));
        }
        var rule = Rule("needle", atoms: [new DiagnosticRuleAtom("needle")]);

        var result = await EvaluateAsync([rule], sources);

        result.Findings.Should().BeEmpty();
        result.SourcesRead.Should().Be(8);
        result.Truncated.Should().BeTrue();
        result.Warnings.Should().Contain(DiagnosticRuleEngine.BudgetExhaustedWarning);
    }

    [Fact]
    public async Task SourceOutsideRootOrWithoutRootIsSkippedWithWarning()
    {
        var outsideDir = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outsideDir);
        var outside = Path.Combine(outsideDir, "outside.log");
        await File.WriteAllTextAsync(outside, "ERROR trigger\n");
        var escaped = new DiagnosticSource(
            "escaped",
            DiagnosticSourceKinds.SessionLog,
            outside,
            "outside.log")
        {
            Root = Path.Combine(_root, "instance"),
        };
        var noRoot = new DiagnosticSource(
            "noroot",
            DiagnosticSourceKinds.SessionLog,
            outside,
            "outside.log");
        var rule = Rule("trigger", atoms: [new DiagnosticRuleAtom("trigger")]);

        var result = await EvaluateAsync([rule], [escaped, noRoot]);

        result.Findings.Should().BeEmpty();
        result.Warnings.Should().Contain(warning =>
            warning.Contains("outside its declared containment root", StringComparison.Ordinal));
        result.Warnings.Should().Contain(warning =>
            warning.Contains("no containment root", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SymlinkInsideRootIsRefused()
    {
        var root = Path.Combine(_root, "symlink-instance");
        Directory.CreateDirectory(root);
        var target = Path.Combine(root, "real.log");
        await File.WriteAllTextAsync(target, "ERROR trigger\n");
        var link = Path.Combine(root, "link.log");
        File.CreateSymbolicLink(link, target);
        var source = new DiagnosticSource(
            "linked",
            DiagnosticSourceKinds.SessionLog,
            link,
            "link.log")
        {
            Root = root,
        };
        var rule = Rule("trigger", atoms: [new DiagnosticRuleAtom("trigger")]);

        var result = await EvaluateAsync([rule], [source]);

        result.Findings.Should().BeEmpty();
        result.Warnings.Should().Contain(warning =>
            warning.Contains("link", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DirectoryAndConfigSourcesAreSkipped()
    {
        var directory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(directory);
        var dirSource = new DiagnosticSource(
            "dir",
            DiagnosticSourceKinds.SessionLog,
            directory,
            "logs")
        {
            Root = _root,
        };
        var configFile = WriteFile("config.log", "ERROR trigger\n");
        var configSource = Source(configFile, id: "config", kind: DiagnosticSourceKinds.Config);
        var rule = Rule("trigger", atoms: [new DiagnosticRuleAtom("trigger")]);

        var result = await EvaluateAsync([rule], [dirSource, configSource]);

        result.Findings.Should().BeEmpty();
        result.Warnings.Should().Contain(warning =>
            warning.Contains("not a regular file", StringComparison.Ordinal));
        result.Warnings.Should().NotContain(warning => warning.Contains("'config'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SessionOutputWithoutRootRequiresVerifiedLatestPathUnderLaunchRoot()
    {
        var launchRoot = Path.Combine(_root, "run", "launch-outputs");
        Directory.CreateDirectory(launchRoot);
        var latestPath = Path.Combine(launchRoot, "session.log");
        await File.WriteAllTextAsync(latestPath, "ERROR trigger\n");
        var otherPath = Path.Combine(launchRoot, "older.log");
        await File.WriteAllTextAsync(otherPath, "ERROR trigger\n");
        var outsidePath = Path.Combine(_root, "outside-output.log");
        await File.WriteAllTextAsync(outsidePath, "ERROR trigger\n");
        var outputs = new FakeOutputs(new LaunchSessionOutput(
            "eco:example",
            "main",
            "session-1",
            latestPath,
            0,
            DateTimeOffset.UtcNow));
        var rule = Rule("trigger", atoms: [new DiagnosticRuleAtom("trigger")]);

        var acceptedSource = new DiagnosticSource(
            "launch-output",
            DiagnosticSourceKinds.SessionOutput,
            latestPath,
            "Supervised launch output");
        var accepted = await EvaluateAsync([rule], [acceptedSource], outputs: outputs, launchRoot: launchRoot);
        accepted.Findings.Should().ContainSingle();

        var mismatchedSource = acceptedSource with { Path = otherPath };
        var mismatched = await EvaluateAsync(
            [rule], [mismatchedSource], outputs: outputs, launchRoot: launchRoot);
        mismatched.Findings.Should().BeEmpty();
        mismatched.Warnings.Should().Contain(warning =>
            warning.Contains("latest launch output", StringComparison.Ordinal));

        var outsideSource = acceptedSource with { Path = outsidePath };
        var outside = await EvaluateAsync(
            [rule],
            [outsideSource],
            outputs: new FakeOutputs(new LaunchSessionOutput(
                "eco:example", "main", "session-1", outsidePath, 0, DateTimeOffset.UtcNow)),
            launchRoot: launchRoot);
        outside.Findings.Should().BeEmpty();
        outside.Warnings.Should().Contain(warning =>
            warning.Contains("launch-output root", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RequestedSourceIdLimitsEvaluation()
    {
        var first = WriteFile("one.log", "ERROR trigger\n");
        var second = WriteFile("two.log", "ERROR other\n");
        var rule = Rule("trigger", atoms: [new DiagnosticRuleAtom("trigger")]);

        var result = await EvaluateAsync(
            [rule],
            [Source(first, id: "one"), Source(second, id: "two")],
            requestedSourceId: "two");

        result.Findings.Should().BeEmpty();
        result.SourcesRead.Should().Be(1);
    }

    private static DiagnosticEvaluationContext Context(
        string? loader = "fabric",
        string? side = "client",
        string? gameVersion = "1.20.4",
        string os = "linux",
        string? arch = "x64") =>
        new("eco:example", "main", gameVersion, loader, side, os, arch);

    private static DiagnosticRule Rule(
        string id,
        DiagnosticRuleAtom[]? atoms = null,
        IReadOnlyList<DiagnosticRuleClause>? clauses = null,
        DiagnosticRuleFilters? filters = null)
    {
        var all = atoms ?? [new DiagnosticRuleAtom("unused")];
        var match = clauses ?? [new DiagnosticRuleClause(all)];
        return new DiagnosticRule(
            id,
            "library." + id,
            DiagnosticRule.SeverityError,
            "Title " + id,
            "Detail " + id,
            0.9,
            filters,
            match,
            null);
    }

    private static DiagnosticRulePack Pack(string id, params DiagnosticRule[] rules) =>
        new(
            id,
            "1.0.0",
            "Test pack",
            "library",
            ["eco:example"],
            [],
            rules);

    private async Task<DiagnosticEngineResult> EvaluateAsync(
        IReadOnlyList<DiagnosticRule> rules,
        IReadOnlyList<DiagnosticSource> sources,
        DiagnosticEvaluationContext? context = null,
        string? requestedSourceId = null,
        int tailLines = 200,
        ILaunchSessionOutputs? outputs = null,
        string? launchRoot = null)
    {
        var packRules = rules
            .Select(rule => new DiagnosticPackRule(Pack("library." + rule.Id, rule), rule))
            .ToArray();
        return await EvaluatePackRulesAsync(
            packRules, sources, context, requestedSourceId, tailLines, outputs, launchRoot);
    }

    private static async Task<DiagnosticEngineResult> EvaluatePackRulesAsync(
        IReadOnlyList<DiagnosticPackRule> rules,
        IReadOnlyList<DiagnosticSource> sources,
        DiagnosticEvaluationContext? context = null,
        string? requestedSourceId = null,
        int tailLines = 200,
        ILaunchSessionOutputs? outputs = null,
        string? launchRoot = null)
    {
        var engine = new DiagnosticRuleEngine();
        return await engine.EvaluateAsync(
            rules,
            sources,
            context ?? Context(),
            requestedSourceId,
            tailLines,
            outputs,
            launchRoot,
            CancellationToken.None);
    }

    private DiagnosticSource Source(
        string path,
        string id = "log",
        string kind = DiagnosticSourceKinds.SessionLog,
        string? root = null) =>
        new(id, kind, path, Path.GetFileName(path))
        {
            Root = root ?? _root,
        };

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class FakeOutputs(LaunchSessionOutput output) : ILaunchSessionOutputs
    {
        public Task<LaunchSessionOutput?> LatestAsync(
            string gameId,
            string? instanceId = null,
            CancellationToken ct = default) =>
            Task.FromResult<LaunchSessionOutput?>(output);
    }
}
