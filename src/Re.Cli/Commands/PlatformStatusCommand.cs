using System.Globalization;
using Re.Abi;
using Re.Application.Product;
using Re.Product;

namespace Re.Cli.Commands;

/// <summary>Shows what to do next across every installed game. The core owns the aggregation and
/// the words; each game contributes one <see cref="IGameStatus"/> through its startup module, so
/// this command never names a game.</summary>
[Payload(typeof(PlatformStatusPayload))]
[Command(
    "re.platform/status",
    Summary = "Show what to do next across installed games",
    Description =
        "Inspect every installed game's first-run setup and name the next command for each, so a "
        + "newcomer can start without knowing which game is installed. Use --json for "
        + "machine-readable results.",
    Examples = new[] { "rl status" })]
public sealed class PlatformStatusCommand(PlatformStatusSource source)
    : ICommand<PlatformStatusInput, PlatformStatusOutput>
{
    /// <summary>Root-help one-line summary: a newcomer-facing description that names no game.</summary>
    public const string ApplicationSummary =
        "Convenient terminal launcher for installed games";

    /// <summary>Root-help description: the discovery path a first run points at.</summary>
    public const string ApplicationDescription =
        "New here? Run 'rl status' — it names the next command for each installed game. "
        + "Run 'rl overview' for accounts and every game in one snapshot. "
        + "Use --json for machine-readable results.";

    internal const string BrowseGames = "rl module registry list";
    internal const string PackageAdvice = "Already have a package? Use rl module install <package>.";

    /// <inheritdoc />
    public async Task<PlatformStatusOutput> HandleAsync(
        PlatformStatusInput input, IExecutionContext context, CancellationToken ct)
    {
        // One broken module must not hide every other game's next step: the shared projection
        // isolates a failed inspection as a typed "unknown" row and reads each game exactly once.
        var results = await GameStatusProjection.InspectAsync(
            source.Games, source.Stats, ct).ConfigureAwait(false);
        return new PlatformStatusOutput(new LauncherGameList(results.Select(ProjectView).ToArray()));
    }

    internal static string SummaryForTerminal(LauncherGameView game)
    {
        // Storefront probes can append a machine-local search trace after the actual failure.
        // Keep that evidence in the payload; on the overview use the provider's short reason.
        if (game.InstallState == LauncherGameInstallState.Unavailable
            && game.Next is { Length: > 0 } and not Ready
            && game.Summary.Contains("; searched ", StringComparison.Ordinal)
            && game.Summary.IndexOf(". ", StringComparison.Ordinal) is var end && end >= 0)
            return game.Summary[..(end + 1)];
        return game.Summary;
    }

    internal const string Ready = "ready";

    /// <summary>Projects one typed inspection result into the CLI wire view. Formatting, argv hints
    /// and store grouping belong to the terminal adapter, never to <c>Re.Application</c>.</summary>
    internal static LauncherGameView ProjectView(GameStatusProjectionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var status = result.Status;
        return new LauncherGameView(
            status.Id,
            status.DisplayName,
            status.Ready,
            status.Summary,
            result.InspectionError is null ? Next(status) : null,
            status.Steps.Select(step => new LauncherStepView(step.Label, step.Done, step.Command))
                .ToArray(),
            status.Instances,
            status.SelectedInstanceId,
            status.SelectedAccountId)
        {
            Targets = status.Targets
                .Select(target => GameTargetTokens.View(target) with { Activity = target.Activity })
                .ToArray(),
            Capabilities = status.Capabilities,
            InstallState = status.InstallState,
            InstallDetail = status.InstallDetail,
            InstallEvidence = status.InstallEvidence,
            InspectionError = result.InspectionError,
            Image = status.Image,
            SelectedSubject = status.SelectedSubject,
            SelectedIdentity = status.SelectedIdentity,
            NextCommand = status.NextCommand,
            Facts = status.Facts,
            OwningStore = status.OwningStore,
            Source = status.Source,
            Kind = status.Kind,
            ExternalIdentity = status.ExternalIdentity,
            Stats = result.Stats,
        };
    }

    /// <summary>The next thing a person should run: the first undone step that names a command,
    /// otherwise the last step that names one, otherwise <c>ready</c>.</summary>
    internal static string Next(GameStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (status.NextCommand is { } command)
            return CommandLine(command);
        if (!string.IsNullOrWhiteSpace(status.Next))
            return status.Next!;
        foreach (var step in status.Steps)
        {
            if (!step.Done && !string.IsNullOrWhiteSpace(step.Command))
                return step.Command!;
        }

        for (var index = status.Steps.Count - 1; index >= 0; index--)
        {
            if (!string.IsNullOrWhiteSpace(status.Steps[index].Command))
                return status.Steps[index].Command!;
        }

        return Ready;
    }

    /// <summary>Renders the typed next command as the shell line terminal surfaces show.</summary>
    internal static string CommandLine(LauncherNextCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.ToCommandLine();
    }

    /// <summary>A compact human duration. The typed payload keeps raw seconds.</summary>
    internal static string Playtime(long seconds)
    {
        if (seconds <= 0)
            return "never";
        var hours = seconds / 3600;
        var minutes = seconds % 3600 / 60;
        return hours > 0 ? $"{hours}h {minutes}m" : $"{minutes}m";
    }

    /// <summary>A stable local timestamp for cards and fields.</summary>
    internal static string When(DateTimeOffset value) =>
        value.ToLocalTime().ToString("u", CultureInfo.InvariantCulture);

    /// <summary>The store label a card groups under: the store that owns the install when named,
    /// otherwise the first external store the game declares.</summary>
    internal static string? StoreOf(LauncherGameView game)
    {
        if (!string.IsNullOrWhiteSpace(game.OwningStore))
            return game.OwningStore.Trim();
        foreach (var store in game.Capabilities.ExternalStores ?? [])
        {
            if (!string.IsNullOrWhiteSpace(store))
                return store.Trim();
        }
        return null;
    }
}

/// <summary>Output of <see cref="PlatformStatusCommand"/>: the typed game list plus the
/// snapshot state the passive path may attach.</summary>
public sealed record PlatformStatusOutput(
    LauncherGameList Games,
    string Status = "fresh",
    string? Age = null,
    string? Observed = null,
    string? Detail = null);

/// <summary>Typed machine payload of <c>status</c>: the games plus the snapshot metadata the
/// passive path reads, so a script can tell fresh, stale and unknown reads apart.</summary>
public sealed record PlatformStatusPayload(
    IReadOnlyList<LauncherGameView> Games,
    string Status,
    string? Age,
    string? Observed,
    string? Reason);

/// <summary>Input for <see cref="PlatformStatusCommand"/>: it takes none.</summary>
public sealed record PlatformStatusInput();

/// <summary>The live game registry and play-time sources one platform status read aggregates.</summary>
public sealed record PlatformStatusSource(
    IGameStatusRegistry Games,
    IPlayStats? Stats = null);
