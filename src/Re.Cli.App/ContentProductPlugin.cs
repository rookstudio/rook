using Re.Abi;
using Re.Application;
using Re.Application.Product;
using Re.Contracts.Commands;
using Re.Product;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The platform-wide content surface. It discovers <see cref="IContentGame"/> and
/// <see cref="IContentApply"/> capabilities on the game contributions the host already registered,
/// so a game needs no second registration. Listing and planning are read-only; install delegates
/// the consented apply to the game that owns the instance format.</summary>
[Payload(typeof(LauncherContentProfileList))]
[Command("re.platform/content.list", Summary = "List installed content profiles",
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

[Payload(typeof(LauncherContentPackageList))]
[Command("re.platform/content.search", Summary = "Search an instance's content catalog",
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

[Payload(typeof(ContentResolution))]
[Command("re.platform/content.plan", Summary = "Resolve desired content without installing",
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

[Payload(typeof(ContentProfile))]
[Command("re.platform/content.show", Summary = "Show one instance's content profile",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Reads one instance's installed content with its load order, enabled state, conflicts and "
        + "the edits the game allows. It never fetches metadata or writes an instance.",
    Examples = new[] { "rl content show --instance main", "rl content show --game eco:example --instance main" })]
internal sealed class ContentShowCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentShowInput>(service, "content.show");

internal sealed record ContentShowInput(
    [property: Option("--game", help: "Game whose profile to read; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose content to read.")]
    string? Instance = null);

[Payload(typeof(ContentProfile))]
[Command("re.platform/content.enable", Summary = "Enable content in an instance",
    Description =
        "Enables comma-separated entry ids through the game's own edit capability and returns the "
        + "profile as it stands after the write. The game must expose IContentEdit with the "
        + "Enabled edit; the command refuses without --yes.",
    Examples = new[] { "rl content enable author.mod,other.mod --instance main --yes" })]
internal sealed class ContentEnableCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentEditToggleInput>(service, "content.enable");

[Payload(typeof(ContentProfile))]
[Command("re.platform/content.disable", Summary = "Disable content in an instance",
    Description =
        "Disables comma-separated entry ids through the game's own edit capability. The game is "
        + "closed by the game's own rule, not by the platform.",
    Examples = new[] { "rl content disable author.mod --instance main --yes" })]
internal sealed class ContentDisableCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentEditToggleInput>(service, "content.disable");

internal sealed record ContentEditToggleInput(
    [property: Argument("entries", help: "Comma-separated entry ids from the profile.")]
    string Entries,
    [property: Option("--game", help: "Game whose edit to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the content.")]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm writing the game's own enabled state.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Payload(typeof(ContentProfile))]
[Command("re.platform/content.order", Summary = "Write an instance's content order",
    Description =
        "Replaces the active order with exactly these entry ids, first to last, through the game's "
        + "own edit capability. A game whose content has no order refuses. The command refuses "
        + "without --yes.",
    Examples = new[] { "rl content order core.mod,a.mod,b.mod --instance main --yes" })]
internal sealed class ContentOrderCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentOrderInput>(service, "content.order");

internal sealed record ContentOrderInput(
    [property: Argument("entries", help: "Comma-separated entry ids in load order.")]
    string Entries,
    [property: Option("--game", help: "Game whose edit to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the content.")]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm writing the game's own load order.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Payload(typeof(ContentProfile))]
[Command("re.platform/content.sort", Summary = "Sort an instance's content with the game's rule",
    Description =
        "Asks the game to compute its own load order and write it. The game's algorithm, its "
        + "refusals and its cycles stay the game's; the platform only carries the request.",
    Examples = new[] { "rl content sort --instance main --yes", "rl content sort --instance main --yes --force" })]
internal sealed class ContentSortCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentSortInput>(service, "content.sort");

internal sealed record ContentSortInput(
    [property: Option("--game", help: "Game whose edit to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the content.")]
    string? Instance = null,
    [property: Flag("--force", help: "Write even when the game reports a cycle or a gap.",
        Effect = ParamEffect.Write)]
    bool Force = false,
    [property: Flag("--yes", help: "Confirm writing the game's own load order.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Payload(typeof(ContentApplyResult))]
[Command("re.platform/content.install", Summary = "Install content into an instance",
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

internal sealed class ContentProductPlugin(
    IGameStatusRegistry games,
    IGameTargetRegistry? targets = null,
    IGameTargetCheckpoints? checkpoints = null,
    IProgress<OperationProgress>? progress = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.content");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IContentOperations>(
            _ => new ContentOperationsAdapter(games, targets, checkpoints, progress));
        // The attribute is the route declaration: register every content command in this assembly
        // instead of maintaining a second list that can silently omit a command.
        builder.AddCommandsFromAssembly(
            typeof(ContentProductPlugin).Assembly, typeof(IContentOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed partial class ContentOperationsAdapter(
    IGameStatusRegistry games,
    IGameTargetRegistry? targets = null,
    IGameTargetCheckpoints? checkpoints = null,
    IProgress<OperationProgress>? progress = null) : IContentOperations
{
    private readonly IGameTargetRegistry? _targets = targets;
    private readonly IGameTargetCheckpoints? _checkpoints = checkpoints;
    private readonly IProgress<ContentApplyProgress>? _applyProgress =
        progress is null ? null : new ContentProgressAdapter(progress);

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
                ("content.show", ContentShowInput value) => await ShowAsync(value, ct),
                ("content.enable", ContentEditToggleInput value) => await ToggleAsync(value, true, ct),
                ("content.disable", ContentEditToggleInput value) => await ToggleAsync(value, false, ct),
                ("content.order", ContentOrderInput value) => await OrderAsync(value, ct),
                ("content.sort", ContentSortInput value) => await SortAsync(value, ct),
                ("content.search", ContentSearchInput value) => await SearchAsync(value, ct),
                ("content.plan", ContentPlanInput value) => await PlanAsync(value, ct),
                ("content.install", ContentInstallInput value) => await InstallAsync(value, ct),
                ("content.status", ContentStatusInput value) => await StatusAsync(value, ct),
                ("content.diff", ContentDiffInput value) => await DiffAsync(value, ct),
                ("content.conflicts", ContentConflictsInput value) => await ConflictsAsync(value, ct),
                ("content.deploy", ContentDeployInput value) => await DeployAsync(value, ct),
                ("content.verify", ContentVerifyInput value) => await VerifyAsync(value, ct),
                ("content.ingest", ContentIngestInput value) => await IngestAsync(value, ct),
                ("content.purge", ContentPurgeInput value) => await PurgeAsync(value, ct),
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
            var gameProfiles = (await game.ListProfilesAsync(ct).ConfigureAwait(false) ?? [])
                .Where(profile => profile is not null)
                .ToArray();
            if (input.Instance is { Length: > 0 } requested)
            {
                var trimmed = requested.Trim();
                var match = FindProfile(
                    gameProfiles,
                    trimmed,
                    allowActiveFallback: string.Equals(
                        trimmed, ContentInstanceIds.Single, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                    profiles.Add(StampEdits(game, match));
                continue;
            }

            foreach (var profile in gameProfiles)
                profiles.Add(StampEdits(game, profile));
        }

        var fields = profiles.Count == 0
            ? [new ResultField("Content", "none")]
            : profiles.Select(profile => new ResultField(
                $"{profile.GameId}/{profile.InstanceId}",
                $"{profile.DisplayName} — {profile.Entries.Count} entr(y/ies)"
                + (profile.HasPack ? " — pack-owned" : string.Empty))).ToArray();
        var view = profiles.Count == 0
            ? PresentationView.Detail("Content profiles", [
                PresentedField.Of("", "No content profiles match this selection."),
                PresentedField.Of("Next", "rl targets list"),
            ])
            : ProductPresentation.Table(
                $"Content profiles ({profiles.Count})",
                ["Game", "Instance", "ID", "Entries", "Policy"],
                profiles.Select(profile => new[]
                {
                    ProductPresentation.Cell(profile.GameId, Emphasis.Muted),
                    ProductPresentation.Cell(profile.DisplayName),
                    ProductPresentation.Cell(profile.InstanceId, Emphasis.Accent),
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
        var packages = (await game.SearchAsync(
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
            ct).ConfigureAwait(false) ?? [])
            .Where(package => package is not null)
            .ToArray();
        var fields = packages.Length == 0
            ? [new ResultField("Results", "none")]
            : packages.Select(package => new ResultField(
                $"{package.Id}",
                $"{package.Name}"
                + (package.Version is null ? string.Empty : $" — {package.Version}")
                + (package.Summary is null ? string.Empty : $" — {package.Summary}")))
                .ToArray();
        var view = packages.Length == 0
            ? PresentationView.Detail("Content search", [
                PresentedField.Of("", $"No matches for “{input.Query}”. Try a shorter search term."),
                PresentedField.Of("Next", "rl content search --help"),
            ])
            : ProductPresentation.Table(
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
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"{profile.DisplayName} returned no content plan.");
        var packages = (resolution.Packages ?? [])
            .Where(package => package is not null)
            .ToArray();
        var conflicts = (resolution.Conflicts ?? [])
            .Where(conflict => conflict is not null)
            .ToArray();
        var warnings = (resolution.Warnings ?? [])
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .ToArray();
        resolution = resolution with
        {
            Packages = packages,
            Conflicts = conflicts,
            Warnings = warnings,
        };
        var fields = new List<ResultField>
        {
            new("Instance", profile.InstanceId),
            new("Packages", packages.Length.ToString()),
        };
        fields.AddRange(packages.Select(package => new ResultField(
            package.Id,
            $"{package.Version ?? "—"} — {package.Source ?? "unknown"}")));
        fields.AddRange(conflicts.Select(conflict =>
            new ResultField("Conflict", $"{conflict.Kind}: {conflict.Message}")));
        fields.AddRange(warnings.Select(warning => new ResultField("Warning", warning)));
        var view = ProductPresentation.Table(
            $"Content plan for {profile.DisplayName}",
            ["Package", "Version", "Source", "Dependencies"],
            packages.Select(package => new[]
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
        string? checkpointId = null;
        if (_targets is not null && _checkpoints is not null)
        {
            var target = await _targets.FindAsync(game.GameId, profile.InstanceId, ct)
                .ConfigureAwait(false);
            if (target?.HasCapability(GameTargetCapabilities.Backup) == true)
            {
                try
                {
                    checkpointId = (await _checkpoints.CreateAsync(
                        game.GameId,
                        target.Id,
                        $"content install {profile.InstanceId}",
                        ct).ConfigureAwait(false)).Id;
                }
                catch (GameTargetException exception)
                {
                    return ProductCommandResult.Refusal(
                        exception.Code == GameTargetErrorCodes.NoCheckpoint
                            ? GameTargetErrorCodes.NoCheckpoint
                            : GameTargetErrorCodes.CheckpointFailed,
                        exception.Message);
                }
            }
        }

        ContentApplyResult result;
        try
        {
            result = await game.ApplyAsync(
                new ContentApplyRequest(
                    profile.InstanceId,
                    selections,
                    input.Policy,
                    input.AllowDownload,
                    Confirmed: true),
                progress: _applyProgress,
                ct).ConfigureAwait(false)
                ?? throw new ContentCapabilityException(
                    ContentErrorCodes.NoApply,
                    $"{profile.DisplayName} returned no content apply result.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var restore = await RestoreCheckpointAsync(checkpointId, ct).ConfigureAwait(false);
            return ProductCommandResult.Refusal(
                ContentErrorCodes.NoApply,
                exception.Message + restore);
        }
        if (!result.Applied && checkpointId is not null)
        {
            var restore = await RestoreCheckpointAsync(checkpointId, ct).ConfigureAwait(false);
            var detail = (result.Next ?? "The game reported no applied change.") + restore;
            return new RichProductResult(
                false,
                [new ResultField("Instance", profile.InstanceId)],
                ProductPresentation.Panel(
                    "Content install did not apply",
                    [new ResultField("Detail", detail)]),
                result)
            {
                Error = new ProductError(ContentErrorCodes.NoApply, detail),
            };
        }

        var appliedPackages = (result.Packages ?? [])
            .Where(package => package is not null)
            .ToArray();
        var appliedWarnings = (result.Warnings ?? [])
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .ToArray();
        var fields = new List<ResultField>
        {
            new("Instance", $"{profile.DisplayName} ({profile.InstanceId})"),
            new("Applied", result.Applied ? "yes" : "no"),
            new("Packages", appliedPackages.Length.ToString()),
        };
        fields.AddRange(appliedPackages.Select(package => new ResultField(
            package.Id,
            $"{package.Version ?? "—"} — {package.Source ?? "unknown"}")));
        fields.AddRange(appliedWarnings.Select(warning => new ResultField("Warning", warning)));
        if (result.NextCommand is { } nextCommand)
            fields.Add(new ResultField("Next", nextCommand.ToCommandLine()));
        else if (!string.IsNullOrWhiteSpace(result.Next))
            fields.Add(new ResultField("Next", result.Next));

        var view = ProductPresentation.Table(
            $"Content applied to {profile.DisplayName}",
            ["Package", "Name", "Version", "Source"],
            appliedPackages.Select(package => new[]
            {
                ProductPresentation.Cell(package.Id, Emphasis.Accent),
                ProductPresentation.Cell(package.Name),
                ProductPresentation.Cell(package.Version),
                ProductPresentation.Cell(package.Source, Emphasis.Muted),
            }));
        return new RichProductResult(true, fields, view, result);
    }

    private async Task<ProductCommandResult> ShowAsync(
        ContentShowInput input,
        CancellationToken ct)
    {
        var (game, profile) = await ResolveAsync(input.Game, input.Instance, ct).ConfigureAwait(false);
        return ProfileResult(StampEdits(game, profile), "Content");
    }

    private async Task<ProductCommandResult> ToggleAsync(
        ContentEditToggleInput input,
        bool enabled,
        CancellationToken ct)
    {
        var (edit, profile) = await ResolveEditAsync(
            input.Game,
            input.Instance,
            edits => edits.Enabled,
            enabled ? "enable" : "disable",
            ct).ConfigureAwait(false);
        if (!input.Yes)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Changing enabled content writes the game's own state; re-run with --yes.");
        }

        var updated = await edit.SetEnabledAsync(
                new ContentToggleRequest(
                    profile.InstanceId, ParseIds(input.Entries), enabled, Confirmed: true),
                ct)
            .ConfigureAwait(false);
        return ProfileResult(updated, enabled ? "Content enabled" : "Content disabled");
    }

    private async Task<ProductCommandResult> OrderAsync(
        ContentOrderInput input,
        CancellationToken ct)
    {
        var (edit, profile) = await ResolveEditAsync(
            input.Game,
            input.Instance,
            edits => edits.Order,
            "order",
            ct).ConfigureAwait(false);
        if (!input.Yes)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Writing a load order changes the game's own state; re-run with --yes.");
        }

        var updated = await edit.ReorderAsync(
                new ContentOrderRequest(profile.InstanceId, ParseIds(input.Entries), Confirmed: true),
                ct)
            .ConfigureAwait(false);
        return ProfileResult(updated, "Content order written");
    }

    private async Task<ProductCommandResult> SortAsync(
        ContentSortInput input,
        CancellationToken ct)
    {
        var (edit, profile) = await ResolveEditAsync(
            input.Game,
            input.Instance,
            edits => edits.Sort,
            "sort",
            ct).ConfigureAwait(false);
        if (!input.Yes)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Writing a computed order changes the game's own state; re-run with --yes.");
        }

        var updated = await edit.SortAsync(
                new ContentSortRequest(profile.InstanceId, Confirmed: true, input.Force),
                ct)
            .ConfigureAwait(false);
        return ProfileResult(updated, "Content sorted");
    }

    private async Task<(IContentEdit Edit, ContentProfile Profile)> ResolveEditAsync(
        string? gameId,
        string? instanceId,
        Func<ContentEditView, bool> supports,
        string verb,
        CancellationToken ct)
    {
        var (game, profile) = await ResolveAsync(gameId, instanceId, ct).ConfigureAwait(false);
        if (game is not IContentEdit edit)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoEdit,
                $"'{game.GameId}' exposes content listing but no edit capability.");
        }

        if (!supports(edit.Edits))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.EditUnsupported,
                $"'{game.GameId}' does not let the launcher {verb} its content.");
        }

        return (edit, StampEdits(game, profile));
    }

    private static ContentProfile StampEdits(IContentGame game, ContentProfile profile) =>
        game is IContentEdit edit ? profile with { Edit = edit.Edits } : profile;

    private static IReadOnlyList<string> ParseIds(string entries)
    {
        var ids = entries.Split(
            [',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids.Length == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one entry id from the profile.");
        }

        return ids.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static ProductCommandResult ProfileResult(ContentProfile profile, string title)
    {
        var fields = new List<ResultField>
        {
            new("Instance", $"{profile.DisplayName} ({profile.InstanceId})"),
            new("Entries", profile.Entries.Count.ToString()),
        };
        fields.AddRange(profile.Entries.Select(entry => new ResultField(
            entry.Id,
            string.Join(" · ", new[]
            {
                entry.Name,
                entry.Version is null ? null : "v" + entry.Version,
                entry.Enabled ? "enabled" : "disabled",
                entry.Order is { } order ? "#" + (order + 1).ToString() : null,
                entry.Source,
            }.Where(part => !string.IsNullOrEmpty(part))))));
        fields.AddRange(profile.Conflicts.Select(conflict =>
            new ResultField("Conflict (" + conflict.Kind + ")", conflict.Message)));
        fields.AddRange(profile.Warnings.Select(warning => new ResultField("Warning", warning)));
        var edits = new List<string>();
        if (profile.Edit.Enabled) edits.Add("enable/disable");
        if (profile.Edit.Order) edits.Add("order");
        if (profile.Edit.Sort) edits.Add("sort");
        fields.Add(new ResultField("Edits", edits.Count == 0 ? "read-only" : string.Join(", ", edits)));

        var rows = profile.Entries
            .OrderBy(entry => entry.Order ?? int.MaxValue)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(entry => new[]
            {
                ProductPresentation.Cell(entry.Order is { } order ? (order + 1).ToString() : "—"),
                ProductPresentation.Cell(entry.Name, Emphasis.Accent),
                ProductPresentation.Cell(entry.Id, Emphasis.Muted),
                ProductPresentation.Cell(entry.Version),
                ProductPresentation.Cell(entry.Enabled ? "enabled" : "disabled"),
                ProductPresentation.Cell(
                    profile.ConflictsFor(entry.Id) is { Count: > 0 } conflicts
                        ? string.Join("; ", conflicts.Select(conflict => conflict.Kind))
                        : null),
            });
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                title,
                ["Order", "Name", "Entry", "Version", "State", "Conflicts"],
                rows),
            profile);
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

    private async Task<string> RestoreCheckpointAsync(
        string? checkpointId,
        CancellationToken ct)
    {
        if (checkpointId is null || _checkpoints is null)
            return string.Empty;
        try
        {
            var restored = await _checkpoints.RestoreAsync(checkpointId, ct).ConfigureAwait(false);
            return restored.Failures.Count == 0
                ? " The content checkpoint was restored."
                : " Checkpoint restore reported: " + string.Join("; ", restored.Failures);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return $" The content checkpoint could not be restored: {exception.Message}";
        }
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
        var candidates = await CandidatesAsync(gameId, ct).ConfigureAwait(false);
        var statuses = (await games.ListAsync(ct).ConfigureAwait(false))
            .Where(status => status is not null)
            .GroupBy(status => status.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var requestedExplicit = !string.IsNullOrWhiteSpace(instanceId);
        var requested = requestedExplicit ? instanceId!.Trim() : null;
        var matches = new List<(IContentGame Game, ContentProfile Profile)>();
        var unresolvedDefault = new List<string>();
        foreach (var game in candidates)
        {
            var profiles = (await game.ListProfilesAsync(ct).ConfigureAwait(false) ?? [])
                .Where(item => item is not null)
                .ToArray();
            var target = requested;
            if (target is null)
            {
                if (!statuses.TryGetValue(game.GameId, out var status))
                    continue;
                var inspected = await status.InspectAsync(ct).ConfigureAwait(false);
                target = GameInstanceResolver.ResolveDefault(inspected);
                if (string.IsNullOrWhiteSpace(target))
                {
                    unresolvedDefault.Add(game.GameId);
                    continue;
                }
            }

            var explicitInstall = requested is not null
                && string.Equals(
                    requested, ContentInstanceIds.Single, StringComparison.OrdinalIgnoreCase);
            var profile = FindProfile(profiles, target, explicitInstall);
            if (profile is not null)
                matches.Add((game, profile));
        }

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                NoInstanceMessage(gameId, requested, unresolvedDefault)),
            _ => throw new ContentCapabilityException(
                ContentErrorCodes.Ambiguous,
                $"Several games expose instance '{requested ?? "default"}'; pass --game to choose one."),
        };
    }

    private static ContentProfile? FindProfile(
        IReadOnlyList<ContentProfile> profiles,
        string requested,
        bool allowActiveFallback)
    {
        if (string.Equals(requested, ContentInstanceIds.Single, StringComparison.OrdinalIgnoreCase))
        {
            if (allowActiveFallback)
            {
                var active = profiles.Where(profile => profile.IsActive).ToArray();
                if (active.Length == 1)
                    return active[0];
            }
            return profiles.FirstOrDefault(profile => string.Equals(
                profile.InstanceId, ContentInstanceIds.Single, StringComparison.OrdinalIgnoreCase));
        }

        return profiles.FirstOrDefault(profile => string.Equals(
            profile.InstanceId, requested, StringComparison.OrdinalIgnoreCase));
    }

    private static string NoInstanceMessage(
        string? gameId,
        string? requested,
        IReadOnlyList<string> unresolvedDefault)
    {
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            if (requested is null && unresolvedDefault.Count > 0)
            {
                return $"Game '{gameId}' has multiple instances and no default; pass --instance "
                    + "to choose one.";
            }
            if (requested is not null)
                return $"No installed game has content for instance '{requested}'.";
            return $"Game '{gameId}' exposes no content profile.";
        }

        if (requested is null && unresolvedDefault.Count > 0)
            return "No installed game resolves a default content instance; pass --instance.";
        if (requested is null)
            return "Pass --instance so the game version and loader are never guessed.";
        return $"No installed game has content for instance '{requested}'.";
    }
}


/// <summary>Maps the engine's neutral apply stage onto the operation surface. The engine already
/// emits stable stage tokens and file counts; no UI or wire change is needed.</summary>
internal sealed class ContentProgressAdapter(IProgress<OperationProgress> sink)
    : IProgress<ContentApplyProgress>
{
    public void Report(ContentApplyProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var total = value.Total;
        var fraction = value.Fraction
            ?? (total > 0 ? Math.Clamp(value.Done / (double)total, 0, 1) : 0);
        sink.Report(new OperationProgress(
            "content",
            OperationStatus.Running,
            $"content.{value.Stage}",
            value.Stage,
            fraction,
            value.Done,
            total,
            0,
            0));
    }
}
