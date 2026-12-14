using Re.Application.Product;
using Re.Product;

namespace Re.Application.Diagnostics;

/// <summary>Discovers a game's <see cref="IDiagnostics"/> capability from the same registration as
/// its <see cref="IGameStatus"/>, validates the declared sources, and normalizes the game's report
/// into one bounded, stable shape. The game owns its rules and file access; the platform owns the
/// contract, source validation, deduplication and caps, so every surface sees the same report.</summary>
public sealed class DiagnosticsWorkflow(IGameStatusRegistry games)
{
    /// <summary>The largest tail a game may be asked to read.</summary>
    public const int MaximumTailLines = 5_000;

    /// <summary>The most findings one report may carry after normalization.</summary>
    public const int MaximumFindings = 100;

    private const int MaximumEvidencePerFinding = 5;
    private const int MaximumExcerptCharacters = 500;

    private readonly IGameStatusRegistry _games =
        games ?? throw new ArgumentNullException(nameof(games));

    /// <summary>Runs one diagnostic pass. <paramref name="gameId"/> is required only when more than
    /// one installed game exposes diagnostics. An omitted instance id resolves the game's selected
    /// instance, its single instance, or the shared single-install id; an ambiguous game refuses
    /// with <see cref="DiagnosticErrorCodes.NoInstance"/>.</summary>
    public async Task<DiagnosticReport> DiagnoseAsync(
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
        var instanceId = await ResolveInstanceAsync(
            game, statusContribution, request.InstanceId, ct).ConfigureAwait(false);
        var sources = await game.ListSourcesAsync(instanceId, ct).ConfigureAwait(false)
            ?? [];
        ValidateSources(sources);
        if (request.SourceId is { Length: > 0 } requested
            && !sources.Any(source =>
                string.Equals(source.Id, requested, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                $"Game '{game.GameId}' declares no diagnostic source '{requested}' for instance "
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
        var findings = Normalize(report.Findings ?? []);
        return new DiagnosticReport(
            game.GameId,
            instanceId,
            string.IsNullOrWhiteSpace(report.GeneratedUtc)
                ? DateTimeOffset.UtcNow.ToString("O")
                : report.GeneratedUtc,
            findings,
            warnings.Distinct(StringComparer.Ordinal).ToArray())
        {
            Sources = sources,
        };
    }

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

    private static async Task<string> ResolveInstanceAsync(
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
            return requested;
        }

        if (status is not null)
        {
            var resolved = GameInstanceResolver.ResolveDefault(status);
            if (!string.IsNullOrWhiteSpace(resolved))
                return resolved;
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                $"Game '{game.GameId}' has multiple instances and none is selected; "
                + "pass --instance to choose one.");
        }

        return ContentInstanceIds.Single;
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

    private static IReadOnlyList<DiagnosticFinding> Normalize(
        IReadOnlyList<DiagnosticFinding> findings)
    {
        return findings
            .Where(finding => !string.IsNullOrWhiteSpace(finding.Code))
            .GroupBy(finding => finding.Code, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(finding => SeverityRank(finding.Severity))
                .ThenByDescending(finding => Math.Clamp(finding.Confidence, 0, 1))
                .First())
            .OrderByDescending(finding => SeverityRank(finding.Severity))
            .ThenByDescending(finding => Math.Clamp(finding.Confidence, 0, 1))
            .ThenBy(finding => finding.Code, StringComparer.Ordinal)
            .Take(MaximumFindings)
            .Select(finding => finding with
            {
                Confidence = Math.Clamp(finding.Confidence, 0, 1),
                Evidence = (finding.Evidence ?? [])
                    .Take(MaximumEvidencePerFinding)
                    .Select(evidence => evidence with
                    {
                        Excerpt = Bound(evidence.Excerpt),
                    })
                    .ToArray(),
            })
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
}
