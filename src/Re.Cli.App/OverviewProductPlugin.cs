using Re.Abi;
using Re.Accounts;
using Re.Cli.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The one home-screen read a GUI needs: every game's readiness and instances plus every
/// account, gathered from the same module contributions the terminal surfaces use. The core owns
/// the aggregation; a game supplies its <see cref="ILauncherGame"/> snapshot and never names a
/// terminal.</summary>
[Command("re.platform/overview", Summary = "Show accounts and every game in one snapshot",
    PayloadType = "LauncherOverview",
    Description =
        "Read every installed game's readiness, selected account and instances, plus the account "
        + "list, in one command. It reads local durable state only. This is the single read a "
        + "graphical launcher starts from; use --json for the typed payload.",
    Examples = new[] { "rl overview", "rl --json overview" })]
internal sealed class OverviewCommand(OverviewSource source)
    : ICommand<OverviewInput, ProductCommandResult>
{
    /// <inheritdoc />
    public async Task<ProductCommandResult> HandleAsync(
        OverviewInput input, IExecutionContext context, CancellationToken ct)
    {
        var accountList = await AccountsAsync(source.Accounts, ct).ConfigureAwait(false);
        var provided = await Task.WhenAll(source.Games.Select(async game =>
        {
            try
            {
                return await game.InspectGameAsync(ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Failed(game.Id, game.DisplayName, exception.Message);
            }
        })).ConfigureAwait(false);
        var byId = provided.ToDictionary(game => game.Id, StringComparer.Ordinal);
        var readiness = await Task.WhenAll(source.Readiness.Select(async report =>
        {
            if (byId.TryGetValue(report.Id, out var existing))
                return existing;
            try
            {
                var inspected = await report.InspectAsync(ct).ConfigureAwait(false);
                return new LauncherGameState(
                    inspected.EcosystemId,
                    inspected.DisplayName,
                    inspected.Ready,
                    inspected.Summary,
                    inspected.Next ?? Next(inspected),
                    inspected.Steps.Select(step => new LauncherStepView(
                        step.Label, step.Done, step.Command)).ToArray(),
                    SelectedAccountId: null,
                    SelectedInstanceId: null,
                    Instances: [])
                {
                    Capabilities = inspected.Capabilities,
                    InstallState = inspected.InstallState,
                    InstallDetail = inspected.InstallDetail,
                    InstallEvidence = inspected.InstallEvidence,
                    Image = inspected.Image,
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Failed(report.Id, report.DisplayName, exception.Message);
            }
        })).ConfigureAwait(false);
        var readinessIds = source.Readiness.Select(report => report.Id)
            .ToHashSet(StringComparer.Ordinal);
        var games = Deduplicate(readiness
            .Concat(provided.Where(game => !readinessIds.Contains(game.Id)))
            .ToArray());
        var payload = new LauncherOverview(accountList.Views, accountList.SelectedId, games);

        var fields = new List<ResultField>();
        if (games.Length == 0)
        {
            fields.Add(new ResultField("Games", "no game modules installed"));
            fields.Add(new ResultField("Next", "rl module install <package>"));
            fields.Add(new ResultField(
                "Advice",
                "Install a game package, then run 'rl overview' again."));
        }
        foreach (var game in games)
        {
            fields.Add(new ResultField("Game", $"{game.DisplayName} ({game.Id})"));
            fields.Add(new ResultField("Ready", game.Ready ? "ready" : "not ready"));
            fields.Add(new ResultField("Summary", game.Summary));
            fields.Add(new ResultField("Next", game.Next ?? "ready"));
        }
        foreach (var account in accountList.Views)
        {
            fields.Add(new ResultField(
                "Account",
                $"{account.Username} — {account.Provider}"
                + (account.Selected ? " (selected)" : string.Empty)));
        }
        if (accountList.Error is not null)
            fields.Add(new ResultField("Accounts", $"unavailable: {accountList.Error}"));

        var sections = new List<PresentationSection>();
        if (games.Length > 0)
        {
            // A summary and a shell command are both sentences: squeezing them into adjacent
            // table cells makes even an 80-column terminal break the command into fragments.
            var cards = games.OrderBy(game => game.Ready).Select(game =>
            {
                var details = new List<PresentedField>();
                var install = game.InstallState != LauncherGameInstallState.Unknown;
                details.Add(PresentedField.Of("Setup", game.Ready ? "ready" : "not ready",
                    game.Ready ? Emphasis.Positive : Emphasis.Warning));
                if (install)
                    details.Add(PresentedField.Of("Installation", string.IsNullOrWhiteSpace(game.InstallDetail)
                        ? game.InstallState : $"{game.InstallState} ({game.InstallDetail})"));
                else
                    details.Add(PresentedField.Of("Summary", game.Summary));
                if (game.Capabilities.ContributesInstances)
                {
                    var selected = game.Instances.FirstOrDefault(instance => instance.Id == game.SelectedInstanceId);
                    details.Add(PresentedField.Of("Instances", selected is null ? $"{game.Instances.Count}"
                        : $"{game.Instances.Count} (selected: {selected.Name})"));
                }
                if (game.Capabilities.UsesAccounts && game.SelectedAccountId is { } id)
                    details.Add(PresentedField.Of("Account", accountList.Views.FirstOrDefault(a => a.Id == id)?.Username ?? id));
                if (!string.IsNullOrWhiteSpace(game.Next) && game.Next != "ready")
                    details.Add(PresentedField.Of("Next", game.Next, Emphasis.Accent));
                return new PresentedCard(game.DisplayName, game.Image, details);
            }).ToArray();
            sections.Add(new CardsSection(cards) { Title = $"Game library ({cards.Length})" });
        }
        else
        {
            sections.Add(new FieldsSection([
                PresentedField.Of("Games", "No game modules installed."),
                PresentedField.Of("Next", "rl module install <package>", Emphasis.Accent),
                PresentedField.Of("Advice", "Install a game package, then run 'rl overview' again.",
                    Emphasis.Muted),
            ]) { Title = "Games" });
        }
        if (accountList.Views.Count > 0)
        {
            sections.Add(new TableSection(
                ["Account", "Provider", "Selected"],
                accountList.Views.Select(account => (IReadOnlyList<PresentedValue>)
                [
                    new(account.Username, account.Selected ? Emphasis.Positive : Emphasis.Neutral),
                    new(account.Provider),
                    new(account.Selected ? "yes" : null,
                        account.Selected ? Emphasis.Positive : Emphasis.Muted),
                ]).ToList())
            {
                Title = "Accounts",
            });
        }
        else
        {
            sections.Add(new FieldsSection([PresentedField.Of("Accounts",
                accountList.Error ?? "No accounts available.",
                accountList.Error is null ? Emphasis.Muted : Emphasis.Warning)]) { Title = "Accounts" });
        }
        return new RichProductResult(true, fields, new PresentationView(sections), payload);
    }

    /// <summary>A failed inspection is a typed unavailable row, not a failed platform read: one
    /// broken game must not hide the other games or the account list.</summary>
    private static LauncherGameState Failed(string id, string displayName, string error) =>
        new(id, displayName, Ready: false, Summary: $"inspection failed: {error}", Next: null,
            Steps: [], SelectedAccountId: null, SelectedInstanceId: null, Instances: []);

    /// <summary>The first undone command, then the last command, matching the terminal status
    /// surface's order without depending on it.</summary>
    private static LauncherGameState[] Deduplicate(LauncherGameState[] games)
    {
        var result = new List<LauncherGameState>(games.Length);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games)
        {
            if (!byName.TryGetValue(game.DisplayName, out var index))
            {
                byName[game.DisplayName] = result.Count;
                result.Add(game);
                continue;
            }

            var existing = result[index];
            if (IsExternal(existing) && !IsExternal(game))
                result[index] = game;
        }

        return result.ToArray();
    }

    private static bool IsExternal(LauncherGameState game) =>
        !string.IsNullOrWhiteSpace(game.Capabilities.ExternalStore);

    private static string Next(EcosystemReadinessReport report) =>
        report.Next
        ?? report.Steps.FirstOrDefault(step => !step.Done && step.Command is not null)?.Command
        ?? report.Steps.LastOrDefault(step => step.Command is not null)?.Command
        ?? "ready";

    /// <summary>Accounts are a picker convenience; an unavailable account store must not hide the
    /// game snapshots, so a failure is carried as data plus a field instead of failing the read.</summary>
    private static async Task<AccountRead> AccountsAsync(
        IAccountDirectory? accounts, CancellationToken ct)
    {
        if (accounts is null)
            return new AccountRead([], null, null);
        try
        {
            var all = await accounts.ListAsync(ct).ConfigureAwait(false);
            var selected = (await accounts.GetSelectedAsync("default", ct).ConfigureAwait(false))?.Id;
            return new AccountRead(
                all.Select(account => new LauncherAccountView(
                    account.Id,
                    account.Provider,
                    account.Username,
                    account.ProfileId,
                    account.IsOffline,
                    account.Id == selected,
                    account.ExpiryUtc)).ToArray(),
                selected,
                null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new AccountRead([], null, exception.Message);
        }
    }

    private sealed record AccountRead(
        IReadOnlyList<LauncherAccountView> Views,
        string? SelectedId,
        string? Error);
}

/// <summary>Input for the single home-screen snapshot: it takes none.</summary>
internal sealed record OverviewInput();

/// <summary>Registered by the composition root with the game contributions and account directory
/// the loaded modules produced.</summary>
internal sealed class OverviewProductPlugin(
    IReadOnlyList<ILauncherGame> games,
    IReadOnlyList<IEcosystemReadiness> readiness,
    IAccountDirectory? accounts) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.overview");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new OverviewSource(games, readiness, accounts));
        builder.AddCommand<OverviewCommand, OverviewInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The game and account sources one overview read aggregates.</summary>
internal sealed record OverviewSource(
    IReadOnlyList<ILauncherGame> Games,
    IReadOnlyList<IEcosystemReadiness> Readiness,
    IAccountDirectory? Accounts);
