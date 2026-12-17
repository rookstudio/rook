using System.Globalization;
using Re.Abi;
using Re.Application.Product;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows what to do next across every installed game. The core owns the aggregation and
/// the words; each game contributes one <see cref="IGameStatus"/> through its startup module, so
/// this command never names a game.</summary>
[Payload(typeof(LauncherGameList))]
[Command(
    "re.platform/status",
    Summary = "Show what to do next across installed games",
    Description =
        "Inspect every installed game's first-run setup and name the next command for each, so a "
        + "newcomer can start without knowing which game is installed. Use --json for "
        + "machine-readable results.",
    Examples = new[] { "rl status" })]
public sealed class PlatformStatusCommand(PlatformStatusSource source)
    : ICommand<PlatformStatusInput, ProductCommandResult>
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
    public async Task<ProductCommandResult> HandleAsync(
        PlatformStatusInput input, IExecutionContext context, CancellationToken ct)
    {
        // One broken module must not hide every other game's next step: the shared projection
        // isolates a failed inspection as a typed "unknown" row and reads each game exactly once.
        var results = await GameStatusProjection.InspectAsync(
            source.Games, source.Stats, ct).ConfigureAwait(false);
        var views = results.Select(ProjectView).ToArray();
        if (views.Length == 0)
        {
            return new RichProductResult(
                true,
                [
                    new ResultField("Games", "no game modules installed"),
                    new ResultField("Next", BrowseGames),
                    new ResultField(
                        "Advice",
                        PackageAdvice),
                ],
                PresentationView.Detail("Game library", [
                    PresentedField.Of("Games", "no game modules installed"),
                    PresentedField.Of("Next", BrowseGames, Emphasis.Accent),
                    PresentedField.Of("Advice", PackageAdvice,
                        Emphasis.Muted),
                ]),
                new LauncherGameList([]));
        }

        var fields = new List<ResultField>(views.Length * 4);
        var needsSetup = new List<LauncherGameView>();
        var ready = new List<LauncherGameView>();
        var passive = new List<LauncherGameView>();
        // A storefront can report every app it knows, so a single missing app is not enough
        // evidence that a card is catalogue filler. Collapse only a group large enough to be a
        // catalogue; a dedicated module's one "not installed" card stays actionable.
        var catalogIds = views
            .Where(IsStorefrontRow)
            .GroupBy(game => StoreOf(game)!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() >= CatalogGroupThreshold)
            .SelectMany(group => group.Select(game => game.Id))
            .ToHashSet(StringComparer.Ordinal);
        var catalog = new List<LauncherGameView>();
        foreach (var view in views)
        {
            var next = view.Next ?? Ready;
            fields.Add(new ResultField("Ecosystem", view.DisplayName));
            fields.Add(new ResultField("Ready", view.Ready ? "ready" : "not ready"));
            fields.Add(new ResultField("Summary", view.Summary));
            fields.Add(new ResultField("Next", next));
            if (view.Stats is { } stats)
            {
                fields.Add(new ResultField("Playtime", Playtime(stats.TotalSeconds)));
                if (stats.LastPlayedAt is { } last)
                    fields.Add(new ResultField("Last played", When(last)));
            }

            // Status is an action list for this machine, not a catalogue: keep installed/local
            // cards and collapse the rest into one count.
            if (catalogIds.Contains(view.Id))
                catalog.Add(view);
            else if (IsPassiveStoreCard(view))
                passive.Add(view);
            else
                (view.Ready ? ready : needsSetup).Add(view);
        }

        var sections = new List<PresentationSection>();
        if (needsSetup.Count > 0)
            sections.Add(StatusList("Needs attention", needsSetup));
        if (ready.Count > 0)
            sections.Add(StatusList("Ready", ready));
        if (passive.Count > 0)
            sections.Add(PassiveStoreSection(passive));
        if (catalog.Count > 0)
        {
            var store = catalog
                .Select(StoreOf)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var where = store.Length == 1 ? StoreName(store[0]!) : "your game store";
            sections.Add(new FieldsSection([
                PresentedField.Of(
                    "Advice", $"Install one in {where} to add it here.", Emphasis.Muted),
            ]) { Title = $"Not installed ({catalog.Count})" });
        }
        return new RichProductResult(
            true,
            fields,
            new PresentationView(sections),
            new LauncherGameList(views));
    }

    /// <summary>One row a storefront adds for an app without local content. Rows like this are
    /// only collapsed when their store contributes several; a lone card remains actionable.</summary>
    private static bool IsStorefrontRow(LauncherGameView game) =>
        !game.Ready
        && game.InstallState == LauncherGameInstallState.NotInstalled
        && StoreOf(game) is not null
        && game.Stats is null
        && game.Instances.Count == 0
        && string.IsNullOrWhiteSpace(game.SelectedInstanceId);

    /// <summary>A ready storefront card with no launcher-owned setup is a library entry, not a
    /// play-next card. Collapse those into one count instead of repeating the store's build prose.
    /// </summary>
    private static bool IsPassiveStoreCard(LauncherGameView game) =>
        game.Ready
        && !game.Capabilities.HasMods
        && !game.Capabilities.ManagesInstall
        && !game.Capabilities.CanLaunch
        && StoreOf(game) is not null;

    private static FieldsSection PassiveStoreSection(IReadOnlyList<LauncherGameView> games)
    {
        var store = games
            .Select(StoreOf)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var where = store.Length == 1 ? StoreName(store[0]!) : "your game store";
        return new FieldsSection([
            PresentedField.Of(
                "Advice", $"Launch these from {where}; they have no launcher-managed setup.",
                Emphasis.Muted),
        ]) { Title = $"{where} library ({games.Count})" };
    }

    // Status is a reading order, not a comparison grid: the reason and the module's actual next
    // step each get a full line. Never infer a runnable command from a prose prerequisite.
    private static CardsSection StatusList(string title, IReadOnlyList<LauncherGameView> games)
    {
        var cards = games.Select(game =>
        {
            var playtime = game.Stats is { TotalSeconds: > 0 } stats
                ? $" ({Playtime(stats.TotalSeconds)})" : string.Empty;
            var fields = new List<PresentedField>();
            var next = game.Next is Ready ? null : game.Next;
            var summary = SummaryForTerminal(game);
            if (!string.IsNullOrWhiteSpace(summary) && summary != next)
                fields.Add(PresentedField.Of(string.Empty, summary));
            if (!string.IsNullOrWhiteSpace(next))
                fields.Add(PresentedField.Of("Next", next));
            var progress = !game.Ready && game.Steps.Count > 1
                ? $"  {game.Steps.Count(step => step.Done)}/{game.Steps.Count} steps complete" : "";
            return new PresentedCard(game.DisplayName + playtime + progress, null, fields)
            {
                TitleEmphasis = game.Ready ? Emphasis.Positive : Emphasis.Warning,
            };
        }).ToArray();
        return new CardsSection(cards) { Title = $"{title} ({cards.Length})" };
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

    /// <summary>A storefront group must be at least this large before its uninstalled rows are
    /// treated as catalogue noise rather than individual games worth naming.</summary>
    private const int CatalogGroupThreshold = 3;

    /// <summary>A capitalized store token for a plain sentence; no game or module name leaks into
    /// the core.</summary>
    private static string StoreName(string value) =>
        char.ToUpperInvariant(value[0]) + value[1..];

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

/// <summary>Input for <see cref="PlatformStatusCommand"/>: it takes none.</summary>
public sealed record PlatformStatusInput();

/// <summary>The live game registry and play-time sources one platform status read aggregates.</summary>
public sealed record PlatformStatusSource(
    IGameStatusRegistry Games,
    IPlayStats? Stats = null);
