using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The platform-wide content surface. It discovers <see cref="IContentGame"/> and
/// <see cref="IContentApply"/> capabilities on the game contributions the host already registered,
/// so a game needs no second registration. Listing and planning are read-only; install delegates
/// the consented apply to the game that owns the instance format.</summary>
[Command("re.platform/content.list", Summary = "List installed content profiles",
    PayloadType = "LauncherContentProfileList",
    Description =
        "Reads every installed game's content profile: mods, packs and other entries, with the "
        + "version the game's own desired state resolved. It never fetches metadata or writes an "
        + "instance.",
    Examples = new[] { "rl content list", "rl content list --game eco:example --instance main" })]
internal sealed class ContentListCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentListInput>(service, "content.list");

internal sealed record ContentListInput(
    [property: Option("--game", help: "Only list profiles from this game.")]
    string? Game = null,
    [property: Option("--instance", help: "Only list this instance's profile.")]
    string? Instance = null);

[Command("re.platform/content.search", Summary = "Search an instance's content catalog",
    PayloadType = "LauncherContentPackageList",
    Description =
        "Searches the providers the game exposes for one instance's game version and loader. A "
        + "game without a catalog, or a vanilla instance with no loader, returns no results rather "
        + "than inventing compatibility.",
    Examples = new[] { "rl content search sodium --game eco:example --instance main" })]
internal sealed class ContentSearchCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentSearchInput>(service, "content.search");

internal sealed record ContentSearchInput(
    [property: Argument("query", help: "Search terms.")]
    string Query,
    [property: Option("--game", help: "Game whose catalog to query; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose game version and loader filter results.")]
    string? Instance = null,
    [property: Option("--kind", help: "Only this content kind, for example mod.")]
    string? Kind = null,
    [property: Option("--source", help: "Catalog token, for example modifold or curseforge.")]
    string? Source = null,
    [property: Option("--page", help: "One-based result page.")]
    int Page = 1,
    [property: Option("--limit", help: "Maximum results (1-100).")]
    int Limit = 50);

[Command("re.platform/content.plan", Summary = "Resolve desired content without installing",
    PayloadType = "ContentResolution",
    Description =
        "Resolves comma-separated provider:project[@version] selectors through the game's own "
        + "planner and returns the exact packages and conflicts it would install. It writes no "
        + "instance; the game's install command is the mutation path.",
    Examples = new[] { "rl content plan modrinth:sodium,modrinth:iris --game eco:example --instance main" })]
internal sealed class ContentPlanCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentPlanInput>(service, "content.plan");

internal sealed record ContentPlanInput(
    [property: Argument("packages", help: "Comma-separated provider:project[@version] selectors.")]
    string Packages,
    [property: Option("--game", help: "Game whose planner to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose game version and loader filter resolution.")]
    string? Instance = null,
    [property: Option("--policy", help: "exact, latest or latest-compatible.")]
    string Policy = ContentVersionPolicies.LatestCompatible);

[Command("re.platform/content.install", Summary = "Install content into an instance",
    PayloadType = "ContentApplyResult",
    Execution = CommandExecution.LongRunning,
    Description =
        "Applies comma-separated provider:project[@version] selectors through the game's own "
        + "consented content apply. The game must expose IContentApply; the command refuses "
        + "without --yes and passes --allow-download to the game's network gate. The game's "
        + "specific install command remains available for advanced options.",
    Examples = new[]
    {
        "rl content install modrinth:sodium,modrinth:iris --game eco:example --instance main "
            + "--allow-download --yes",
    })]
internal sealed class ContentInstallCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentInstallInput>(service, "content.install");

internal sealed record ContentInstallInput(
    [property: Argument("packages", help: "Comma-separated provider:project[@version] selectors.")]
    string Packages,
    [property: Option("--game", help: "Game whose apply to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that receives the exact resolved content.")]
    string? Instance = null,
    [property: Option("--policy", help: "exact, latest or latest-compatible.")]
    string Policy = ContentVersionPolicies.LatestCompatible,
    [property: Flag("--allow-download", help: "Allow any network access the game needs.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--yes", help: "Confirm writing content into the instance.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

internal sealed class ContentProductPlugin(IGameStatusRegistry games) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.content");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IContentOperations>(_ => new ContentOperationsAdapter(games));
        builder.AddCommand<ContentListCommand, ContentListInput, ProductCommandResult>();
        builder.AddCommand<ContentSearchCommand, ContentSearchInput, ProductCommandResult>();
        builder.AddCommand<ContentPlanCommand, ContentPlanInput, ProductCommandResult>();
        builder.AddCommand<ContentInstallCommand, ContentInstallInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class ContentOperationsAdapter(IGameStatusRegistry games) : IContentOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("content.list", ContentListInput value) => await ListAsync(value, ct),
                ("content.search", ContentSearchInput value) => await SearchAsync(value, ct),
                ("content.plan", ContentPlanInput value) => await PlanAsync(value, ct),
                ("content.install", ContentInstallInput value) => await InstallAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Content operation '{operation}' is not available in this build."),
            };
        }
        catch (ContentCapabilityException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        ContentListInput input,
        CancellationToken ct)
    {
        var candidates = await CandidatesAsync(input.Game, ct).ConfigureAwait(false);
        var profiles = new List<ContentProfile>();
        foreach (var game in candidates)
        {
            foreach (var profile in await game.ListProfilesAsync(ct).ConfigureAwait(false))
            {
                if (input.Instance is { Length: > 0 }
                    && !string.Equals(
                        profile.InstanceId, input.Instance, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                profiles.Add(profile);
            }
        }

        var fields = profiles.Count == 0
            ? [new ResultField("Content", "none")]
            : profiles.Select(profile => new ResultField(
                $"{profile.GameId}/{profile.InstanceId}",
                $"{profile.DisplayName} — {profile.Entries.Count} entr(y/ies)"
                + (profile.HasPack ? " — pack-owned" : string.Empty))).ToArray();
        var view = profiles.Count == 0
            ? ProductPresentation.Panel("Content profiles", fields)
            : ProductPresentation.Table(
                "Content profiles",
                ["Game", "Instance", "Entries", "Policy"],
                profiles.Select(profile => new[]
                {
                    ProductPresentation.Cell(profile.GameId, Emphasis.Muted),
                    ProductPresentation.Cell(profile.DisplayName, Emphasis.Accent),
                    ProductPresentation.Cell(profile.Entries.Count.ToString()),
                    ProductPresentation.Cell(
                        $"{profile.Policy.Install}/{profile.Policy.Pack}", Emphasis.Muted),
                }));
        return new RichProductResult(
            true, fields, view,
            new LauncherContentProfileList(profiles));
    }

    private async Task<ProductCommandResult> SearchAsync(
        ContentSearchInput input,
        CancellationToken ct)
    {
        var (game, profile) = await ResolveAsync(
            input.Game, input.Instance, ct).ConfigureAwait(false);
        var packages = await game.SearchAsync(
            new ContentQuery(
                profile.InstanceId,
                input.Query,
                input.Kind,
                Math.Clamp(input.Limit, 1, 100))
            {
                Source = string.IsNullOrWhiteSpace(input.Source) ? null : input.Source.Trim(),
                Page = Math.Max(1, input.Page),
                GameVersion = profile.GameVersion,
            },
            ct).ConfigureAwait(false);
        var fields = packages.Count == 0
            ? [new ResultField("Results", "none")]
            : packages.Select(package => new ResultField(
                $"{package.Id}",
                $"{package.Name}"
                + (package.Version is null ? string.Empty : $" — {package.Version}")
                + (package.Summary is null ? string.Empty : $" — {package.Summary}")))
                .ToArray();
        var view = ProductPresentation.Table(
            $"Content matching \"{input.Query}\"",
            ["Package", "Name", "Version"],
            packages.Select(package => new[]
            {
                ProductPresentation.Cell(package.Id, Emphasis.Muted),
                ProductPresentation.Cell(package.Name, Emphasis.Accent),
                ProductPresentation.Cell(package.Version),
            }));
        return new RichProductResult(
            true, fields, view, new LauncherContentPackageList(packages));
    }

    private async Task<ProductCommandResult> PlanAsync(
        ContentPlanInput input,
        CancellationToken ct)
    {
        var (game, profile) = await ResolveAsync(
            input.Game, input.Instance, ct).ConfigureAwait(false);
        var selections = ParseSelections(input.Packages);

        var resolution = await game.ResolveAsync(
            new ContentPlanRequest(profile.InstanceId, selections, input.Policy), ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", profile.InstanceId),
            new("Packages", resolution.Packages.Count.ToString()),
        };
        fields.AddRange(resolution.Packages.Select(package => new ResultField(
            package.Id,
            $"{package.Version ?? "—"} — {package.Source ?? "unknown"}")));
        fields.AddRange(resolution.Conflicts.Select(conflict =>
            new ResultField("Conflict", $"{conflict.Kind}: {conflict.Message}")));
        fields.AddRange(resolution.Warnings.Select(warning => new ResultField("Warning", warning)));
        var view = ProductPresentation.Table(
            $"Content plan for {profile.DisplayName}",
            ["Package", "Version", "Source", "Dependencies"],
            resolution.Packages.Select(package => new[]
            {
                ProductPresentation.Cell(package.Id, Emphasis.Accent),
                ProductPresentation.Cell(package.Version),
                ProductPresentation.Cell(package.Source, Emphasis.Muted),
                ProductPresentation.Cell(
                    package.Dependencies.Count == 0
                        ? null
                        : string.Join(", ", package.Dependencies.Select(dependency => dependency.Id))),
            }));
        return new RichProductResult(true, fields, view, resolution);
    }

    private async Task<ProductCommandResult> InstallAsync(
        ContentInstallInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Installing content writes an instance; re-run with --yes.");
        }

        var (game, profile) = await ResolveApplyAsync(
            input.Game, input.Instance, ct).ConfigureAwait(false);
        var selections = ParseSelections(input.Packages);
        var result = await game.ApplyAsync(
            new ContentApplyRequest(
                profile.InstanceId,
                selections,
                input.Policy,
                input.AllowDownload,
                Confirmed: true),
            progress: null,
            ct).ConfigureAwait(false);

        var fields = new List<ResultField>
        {
            new("Instance", $"{profile.DisplayName} ({profile.InstanceId})"),
            new("Applied", result.Applied ? "yes" : "no"),
            new("Packages", result.Packages.Count.ToString()),
        };
        fields.AddRange(result.Packages.Select(package => new ResultField(
            package.Id,
            $"{package.Version ?? "—"} — {package.Source ?? "unknown"}")));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        if (result.NextCommand is { } nextCommand)
            fields.Add(new ResultField("Next", nextCommand.ToCommandLine()));
        else if (!string.IsNullOrWhiteSpace(result.Next))
            fields.Add(new ResultField("Next", result.Next));

        var view = ProductPresentation.Table(
            $"Content applied to {profile.DisplayName}",
            ["Package", "Name", "Version", "Source"],
            result.Packages.Select(package => new[]
            {
                ProductPresentation.Cell(package.Id, Emphasis.Accent),
                ProductPresentation.Cell(package.Name),
                ProductPresentation.Cell(package.Version),
                ProductPresentation.Cell(package.Source, Emphasis.Muted),
            }));
        return new RichProductResult(true, fields, view, result);
    }

    private static IReadOnlyList<ContentSelection> ParseSelections(string packages)
    {
        var selections = new List<ContentSelection>();
        foreach (var token in packages.Split(
                     [',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var at = token.LastIndexOf('@');
            var id = at > 0 ? token[..at] : token;
            selections.Add(at > 0 && at < token.Length - 1
                ? new ContentSelection(id, token[(at + 1)..])
                : new ContentSelection(id));
        }

        if (selections.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one provider:project selector.");
        }

        return selections;
    }

    private async Task<(IContentApply Game, ContentProfile Profile)> ResolveApplyAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct)
    {
        var (game, profile) = await ResolveAsync(gameId, instanceId, ct).ConfigureAwait(false);
        if (game is not IContentApply apply)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                $"'{game.GameId}' exposes content listing and planning but not apply.");
        }

        return (apply, profile);
    }

    private async Task<IReadOnlyList<IContentGame>> CandidatesAsync(
        string? gameId,
        CancellationToken ct)
    {
        var candidates = (await games.ListAsync(ct).ConfigureAwait(false))
            .OfType<IContentGame>()
            .Where(game => string.IsNullOrWhiteSpace(gameId)
                || string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(game => game.GameId, StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoGame,
                string.IsNullOrWhiteSpace(gameId)
                    ? "No installed game exposes a content profile."
                    : $"No installed game exposes a content profile for '{gameId}'.");
        }

        return candidates;
    }

    private async Task<(IContentGame Game, ContentProfile Profile)> ResolveAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "Pass --instance so the game version and loader are never guessed.");
        }

        var matches = new List<(IContentGame Game, ContentProfile Profile)>();
        foreach (var game in await CandidatesAsync(gameId, ct).ConfigureAwait(false))
        {
            var profile = (await game.ListProfilesAsync(ct).ConfigureAwait(false))
                .FirstOrDefault(item => string.Equals(
                    item.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
            if (profile is not null)
                matches.Add((game, profile));
        }

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"No installed game has content for instance '{instanceId}'."),
            _ => throw new ContentCapabilityException(
                ContentErrorCodes.Ambiguous,
                $"Several games expose instance '{instanceId}'; pass --game to choose one."),
        };
    }
}
