using Re.Application.Product;
using Re.Product;

namespace Re.Application.Diagnostics;

/// <summary>Discovers a game's <see cref="IDiagnostics"/> capability from the same registration as
/// its <see cref="IGameStatus"/>, validates the declared sources, evaluates installed data-only rule
/// packs over contained sources, and normalizes the merged result into one bounded, stable shape.
/// The game owns its compiled rules and file access; the host owns the pack engine, source
/// containment, deduplication and caps, so every surface sees the same report.</summary>
public sealed class DiagnosticsWorkflow
{
    /// <summary>The largest tail a game may be asked to read.</summary>
    public const int MaximumTailLines = 5_000;

    /// <summary>The most findings one report may carry after normalization.</summary>
    public const int MaximumFindings = 100;

    private const int MaximumEvidencePerFinding = 5;
    private const int MaximumExcerptCharacters = 500;
    private const int MaximumWarnings = 64;

    private readonly IGameStatusRegistry _games;
    private readonly DiagnosticPackCatalog? _packs;
    private readonly ILaunchSessionOutputs? _launchOutputs;
    private readonly string? _launchOutputRoot;

    /// <summary>Creates a workflow that runs each game's compiled diagnostics without host rule
    /// packs.</summary>
    public DiagnosticsWorkflow(IGameStatusRegistry games)
        : this(games, packs: null, launchOutputs: null, launchOutputRoot: null)
    {
        ArgumentNullException.ThrowIfNull(games);
    }

    internal DiagnosticsWorkflow(
        IGameStatusRegistry games,
        DiagnosticPackCatalog? packs,
        ILaunchSessionOutputs? launchOutputs = null,
        string? launchOutputRoot = null)
    {
        _games = games ?? throw new ArgumentNullException(nameof(games));
        _packs = packs;
        _launchOutputs = launchOutputs;
        _launchOutputRoot = launchOutputRoot;
    }

    /// <summary>Runs one diagnostic pass. <paramref name="gameId"/> is required only when more than
    /// one installed game exposes diagnostics. An omitted instance id resolves the game's selected
    /// instance, its single instance, or the shared single-install id; an ambiguous game refuses
    /// with <see cref="DiagnosticErrorCodes.NoInstance"/>.</summary>
    public async Task<DiagnosticReport> DiagnoseAsync(
        string? gameId,
        DiagnosticRequest request,
        CancellationToken ct = default) =>
        (await DiagnoseRunAsync(gameId, request, ct).ConfigureAwait(false)).Report;

    /// <summary>Runs one diagnostic pass and returns the public report plus internal pack provenance,
    /// text keys, typed actions, stats and pathless source views for a later typed API.</summary>
    internal async Task<DiagnosticRun> DiagnoseRunAsync(
        string? gameId,
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TailLines is < 1 or > MaximumTailLines)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.InvalidRequest,
                $"A tail must be between 1 and {MaximumTailLines} lines.");
        }

        var (game, statusContribution) = await ResolveAsync(gameId, ct).ConfigureAwait(false);
        var resolved = await ResolveInstanceAsync(
            game, statusContribution, request.InstanceId, ct).ConfigureAwait(false);
        var instanceId = resolved.InstanceId;
        var sources = await game.ListSourcesAsync(instanceId, ct).ConfigureAwait(false)
            ?? [];
        ValidateSources(sources);
        if (request.SourceId is { Length: > 0 } requested
            && !sources.Any(source =>
                string.Equals(source.Id, requested, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                $"Game '{game.GameId}' declares no diagnostic source "
                + $"'{DiagnosticProjection.SanitizeErrorText(requested, 128)}' for instance "
                + $"'{instanceId}'.");
        }

        var effectiveRequest = request with
        {
            InstanceId = instanceId,
            TailLines = Math.Clamp(request.TailLines, 1, MaximumTailLines),
        };
        var report = await game.DiagnoseAsync(effectiveRequest, ct)
            .ConfigureAwait(false)
            ?? throw new DiagnosticException(
                DiagnosticErrorCodes.InvalidReport,
                $"Game '{game.GameId}' returned no diagnostic report.");
        if (!string.Equals(report.GameId, game.GameId, StringComparison.Ordinal)
            || !string.Equals(report.InstanceId, instanceId, StringComparison.Ordinal))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.InvalidReport,
                $"Game '{game.GameId}' returned a report for "
                + $"'{report.GameId}/{report.InstanceId}' instead of "
                + $"'{game.GameId}/{instanceId}'.");
        }

        var warnings = new List<string>(report.Warnings ?? []);
        if (sources.Count == 0)
            warnings.Add("The game declared no diagnostic sources for this instance.");

        var candidates = new List<DiagnosticCandidate>();
        foreach (var finding in report.Findings ?? [])
            candidates.Add(new DiagnosticCandidate(finding, LegacyMetadata(finding)));

        var catalog = DiagnosticPackCatalogSnapshot.Empty;
        var engineResult = new DiagnosticEngineResult([], 0, 0, 0, false, []);
        if (_packs is not null)
        {
            try
            {
                catalog = _packs.Load(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add("Diagnostics rule packs could not be loaded.");
                catalog = DiagnosticPackCatalogSnapshot.Empty;
            }

            warnings.AddRange(catalog.Warnings);
            var rules = catalog.ApplicableRules(game.GameId);
            if (rules.Count > 0)
            {
                var context = DiagnosticEvaluationContext.Create(
                    game.GameId,
                    instanceId,
                    resolved.Instance,
                    resolved.TargetVersion,
                    resolved.GameFacts);
                engineResult = await new DiagnosticRuleEngine().EvaluateAsync(
                        rules,
                        sources,
                        context,
                        request.SourceId,
                        effectiveRequest.TailLines,
                        _launchOutputs,
                        _launchOutputRoot,
                        ct)
                    .ConfigureAwait(false);
                warnings.AddRange(engineResult.Warnings);
                foreach (var finding in engineResult.Findings)
                {
                    var rule = finding.Rule;
                    candidates.Add(new DiagnosticCandidate(
                        new DiagnosticFinding(
                            rule.Code,
                            rule.Severity,
                            rule.Title,
                            rule.Detail,
                            Next: null,
                            Confidence: rule.Confidence)
                        {
                            Evidence = finding.Evidence,
                        },
                        new DiagnosticFindingMetadata(
                            rule.Code,
                            rule.TitleKey,
                            rule.DetailKey,
                            rule.Next,
                            finding.Pack.Id)));
                }
            }
        }

        var normalized = Normalize(candidates);
        var findings = normalized.Select(item => item.Finding).ToArray();
        var detail = normalized.Select(item => item.Metadata).ToArray();
        var boundedWarnings = warnings
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Distinct(StringComparer.Ordinal)
            .Take(MaximumWarnings)
            .ToArray();
        var finalReport = new DiagnosticReport(
            game.GameId,
            instanceId,
            string.IsNullOrWhiteSpace(report.GeneratedUtc)
                ? DateTimeOffset.UtcNow.ToString("O")
                : report.GeneratedUtc,
            findings,
            boundedWarnings)
        {
            Sources = sources,
        };
        return new DiagnosticRun(
            finalReport,
            detail,
            sources
                .Where(source => source is not null)
                .Select(source => new DiagnosticSourceView(
                    source.Id,
                    source.Kind,
                    source.DisplayName))
                .ToArray(),
            new DiagnosticRunStats(
                engineResult.PacksEvaluated,
                engineResult.RulesEvaluated,
                engineResult.SourcesRead,
                engineResult.Truncated,
                catalog.RuleCatalogDigest));
    }

    /// <summary>Resolves one game and instance exactly as a diagnostic run does, returning only the
    /// validated declared diagnostic sources with their containment roots. Used by the typed log
    /// reader so it never guesses a file path the game did not declare.</summary>
    internal async Task<IReadOnlyList<DiagnosticSource>> ResolveDeclaredSourcesAsync(
        string gameId,
        string instanceId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var (game, statusContribution) = await ResolveAsync(gameId, ct).ConfigureAwait(false);
        var resolved = await ResolveInstanceAsync(game, statusContribution, instanceId, ct)
            .ConfigureAwait(false);
        var sources = await game.ListSourcesAsync(resolved.InstanceId, ct).ConfigureAwait(false)
            ?? [];
        ValidateSources(sources);
        return sources;
    }

    private static DiagnosticFindingMetadata LegacyMetadata(DiagnosticFinding finding) =>
        new(finding.Code, null, null, null, null);

    private async Task<(IDiagnostics Game, IGameStatus? Status)> ResolveAsync(
        string? gameId,
        CancellationToken ct)
    {
        var snapshot = await _games.ListAsync(ct).ConfigureAwait(false);
        var candidates = snapshot
            .OfType<IDiagnostics>()
            .Where(game => string.IsNullOrWhiteSpace(gameId)
                || string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(game => game.GameId, StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoCapability,
                string.IsNullOrWhiteSpace(gameId)
                    ? "No installed game exposes diagnostics."
                    : $"No installed game exposes diagnostics for '{gameId}'.");
        }

        if (string.IsNullOrWhiteSpace(gameId) && candidates.Length > 1)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.AmbiguousGame,
                "More than one installed game exposes diagnostics; pass --game to choose one: "
                + string.Join(", ", candidates.Select(game => game.GameId)));
        }

        var selected = candidates[0];
        var status = snapshot.FirstOrDefault(game =>
            ReferenceEquals(game, selected)
            || string.Equals(game.Id, selected.GameId, StringComparison.OrdinalIgnoreCase));
        return (selected, status);
    }

    private static async Task<ResolvedInstance> ResolveInstanceAsync(
        IDiagnostics game,
        IGameStatus? statusContribution,
        string? requested,
        CancellationToken ct)
    {
        GameStatus? status = null;
        if (statusContribution is not null)
        {
            try
            {
                status = await statusContribution.InspectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                status = null;
            }
        }

        string instanceId;
        if (!string.IsNullOrWhiteSpace(requested))
        {
            if (status is { Instances.Count: > 0 }
                && !status.Instances.Any(instance => instance is not null
                    && string.Equals(instance.Id, requested, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DiagnosticException(
                    DiagnosticErrorCodes.NoInstance,
                    $"Game '{game.GameId}' has no instance '{requested}'.");
            }
            instanceId = requested;
        }
        else if (status is not null)
        {
            var resolved = GameInstanceResolver.ResolveDefault(status);
            if (!string.IsNullOrWhiteSpace(resolved))
                instanceId = resolved;
            else
                throw new DiagnosticException(
                    DiagnosticErrorCodes.NoInstance,
                    $"Game '{game.GameId}' has multiple instances and none is selected; "
                    + "pass --instance to choose one.");
        }
        else
        {
            instanceId = ContentInstanceIds.Single;
        }

        var instance = status?.Instances?.FirstOrDefault(candidate =>
            candidate is not null
            && string.Equals(candidate.Id, instanceId, StringComparison.OrdinalIgnoreCase));
        var targetVersion = status?.Targets?.FirstOrDefault(candidate =>
            candidate is not null
            && string.Equals(candidate.Id, instanceId, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(candidate.Version))?.Version;
        return new ResolvedInstance(instanceId, instance, targetVersion, status?.Facts);
    }

    private static void ValidateSources(IReadOnlyList<DiagnosticSource> sources)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (source is null
                || string.IsNullOrWhiteSpace(source.Id)
                || !ids.Add(source.Id)
                || !Path.IsPathFullyQualified(source.Path))
            {
                throw new DiagnosticException(
                    DiagnosticErrorCodes.InvalidReport,
                    "A diagnostic source must have a unique non-empty id and an absolute path.");
            }
        }
    }

    private static IReadOnlyList<NormalizedCandidate> Normalize(
        IReadOnlyList<DiagnosticCandidate> findings)
    {
        return findings
            .Where(finding => !string.IsNullOrWhiteSpace(finding.Finding.Code))
            .GroupBy(finding => finding.Finding.Code, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(finding => SeverityRank(finding.Finding.Severity))
                .ThenByDescending(finding => Math.Clamp(finding.Finding.Confidence, 0, 1))
                .First())
            .OrderByDescending(finding => SeverityRank(finding.Finding.Severity))
            .ThenByDescending(finding => Math.Clamp(finding.Finding.Confidence, 0, 1))
            .ThenBy(finding => finding.Finding.Code, StringComparer.Ordinal)
            .Take(MaximumFindings)
            .Select(finding => new NormalizedCandidate(
                finding.Finding with
                {
                    Confidence = Math.Clamp(finding.Finding.Confidence, 0, 1),
                    Evidence = (finding.Finding.Evidence ?? [])
                        .Take(MaximumEvidencePerFinding)
                        .Select(evidence => evidence with
                        {
                            Excerpt = Bound(evidence.Excerpt),
                        })
                        .ToArray(),
                },
                finding.Metadata))
            .ToArray();
    }

    private static int SeverityRank(string? severity) => severity?.ToLowerInvariant() switch
    {
        DiagnosticSeverities.Error => 3,
        DiagnosticSeverities.Warning => 2,
        DiagnosticSeverities.Info => 1,
        _ => 0,
    };

    private static string Bound(string? excerpt)
    {
        if (string.IsNullOrWhiteSpace(excerpt))
            return string.Empty;
        var singleLine = excerpt.ReplaceLineEndings(" ").Trim();
        return singleLine.Length <= MaximumExcerptCharacters
            ? singleLine
            : singleLine[..MaximumExcerptCharacters] + "…";
    }

    private sealed record ResolvedInstance(
        string InstanceId,
        LauncherInstanceView? Instance,
        string? TargetVersion,
        IReadOnlyDictionary<string, string>? GameFacts);

    private sealed record DiagnosticCandidate(
        DiagnosticFinding Finding,
        DiagnosticFindingMetadata Metadata);

    private sealed record NormalizedCandidate(
        DiagnosticFinding Finding,
        DiagnosticFindingMetadata Metadata);
}
