using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Product;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public async Task<OverviewSnapshot> GetOverviewAsync(
        OverviewQuery? query = null,
        CancellationToken ct = default)
    {
        var request = query ?? new OverviewQuery();
        var gameSnapshot = await ListGamesForModuleOperationAsync("overview", null, ct)
            .ConfigureAwait(false);
        var snapshot = Snapshot();
        var diagnostics = new List<ApiDiagnostic>();
        if (request.IncludeStats)
            AuthorizeDependency(_deps.Stats, "overview");
        var games = request.IncludeStats
            ? await GameStatusProjection.InspectAsync(gameSnapshot, _deps.Stats, ct)
                .ConfigureAwait(false)
            : await GameStatusProjection.InspectAsync(gameSnapshot, null, ct)
                .ConfigureAwait(false);
        IReadOnlyList<AccountSummary>? accounts = null;
        string? selectedAccountId = null;
        if (request.IncludeAccounts && _deps.Accounts is not null)
        {
            AuthorizeDependency(_deps.Accounts, "overview.accounts");
            AuthorizeDependency(_deps.AccountBroker ?? _deps.AccountService, "overview.accounts");
            await EnsureAccountProvidersDispatchableAsync("overview.accounts", ct)
                .ConfigureAwait(false);
            (accounts, selectedAccountId, var accountDiagnostics) =
                await ReadAccountsAsync(null, ct).ConfigureAwait(false);
            diagnostics.AddRange(accountDiagnostics);
        }

        var cards = games
            .Select(game => ProjectCard(game, request.IncludeStats, snapshot))
            .ToArray();
        foreach (var card in cards)
        {
            if (card.UnavailableReason is { } reason)
                diagnostics.Add(reason);
        }
        IReadOnlyList<ModuleSurface> surfaces = [];
        if (request.IncludeSurfaces)
        {
            var surfaceResult = await ReadSurfacesAsync(ct).ConfigureAwait(false);
            surfaces = surfaceResult.Surfaces;
            diagnostics.AddRange(surfaceResult.Diagnostics);
        }
        return new OverviewSnapshot(
            cards,
            accounts,
            selectedAccountId,
            snapshot.CatalogGeneration,
            snapshot.Revision,
            _time.GetUtcNow(),
            ApiRedaction.RedactDiagnostics(diagnostics))
        {
            DaemonEpoch = snapshot.DaemonEpoch,
            Surfaces = surfaces,
        };
    }

    /// <inheritdoc />
    public async Task<GameCard> GetGameAsync(
        string gameId,
        CancellationToken ct = default)
    {
        var id = RequireText(gameId, nameof(gameId));
        var games = await ListGamesForModuleOperationAsync("game.card", id, ct)
            .ConfigureAwait(false);
        AuthorizeDependency(_deps.Stats, "game.card");
        var snapshot = Snapshot();
        var game = games.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.Ordinal))
            ?? throw new ApiException(new ApiError(
                ApiErrorCodes.GameNotFound,
                $"No installed game contribution owns '{id}'."));
        var result = await GameStatusProjection.InspectAsync(game, _deps.Stats, ct)
            .ConfigureAwait(false);
        return ProjectCard(result, includeStats: true, snapshot);
    }

    /// <inheritdoc />
    public async Task<DoctorReport> GetDoctorReportAsync(CancellationToken ct = default)
    {
        await EnsureModulePlacementAsync("doctor", null, ct).ConfigureAwait(false);
        var doctor = Require(_deps.Doctor, "doctor");
        var report = await doctor.InspectAsync(new DoctorRequest(), ct).ConfigureAwait(false);
        return report with
        {
            Diagnostics = report.Diagnostics.Select(item => item with
            {
                Message = item.Message is null ? null : ApiRedaction.RedactText(item.Message),
                Details = ApiRedaction.Redact(item.Details),
            }).ToArray(),
        };
    }

    internal async Task<(List<AccountSummary> Accounts, string? SelectedId, List<ApiDiagnostic> Diagnostics)>
        ReadAccountsAsync(string? consumerId, CancellationToken ct)
    {
        var diagnostics = new List<ApiDiagnostic>();
        var accounts = new List<AccountSummary>();
        if (_deps.Accounts is null)
            return (accounts, null, diagnostics);
        AuthorizeDependency(_deps.Accounts, "accounts.read");
        AuthorizeDependency(_deps.AccountBroker ?? _deps.AccountService, "accounts.read");
        var consumer = string.IsNullOrWhiteSpace(consumerId) ? "default" : consumerId;
        try
        {
            var all = await _deps.Accounts.ListAsync(ct).ConfigureAwait(false);
            var selected = (await _deps.Accounts.GetSelectedAsync(consumer, ct).ConfigureAwait(false))?.Id;
            var broker = _deps.AccountBroker ?? _deps.AccountService;
            foreach (var account in all)
            {
                accounts.Add(ToSummary(account, account.Id == selected, broker));
            }
            return (accounts, selected, diagnostics);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            diagnostics.Add(new ApiDiagnostic(
                "account.unavailable",
                ApiSeverity.Warning,
                "Accounts could not be read; game cards remain available.",
                Details: ApiRedaction.Redact(new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = exception.Message,
                })));
            return ([], null, diagnostics);
        }
    }

    internal static AccountSummary ToSummary(
        Account account,
        bool selected,
        IAccountSessionBroker? broker)
    {
        ArgumentNullException.ThrowIfNull(account);
        AccountHealth? health = null;
        try
        {
            health = broker?.GetHealth(account);
        }
        catch (Exception)
        {
            health = null;
        }
        return new AccountSummary(
            account.Id,
            account.Provider,
            account.Username,
            account.ProfileId,
            account.Profiles,
            account.IsOffline,
            selected,
            account.ExpiryUtc,
            health);
    }

    private GameCard ProjectCard(
        GameStatusProjectionResult result,
        bool includeStats,
        StateSnapshot snapshot)
    {
        var status = result.Status;
        var facts = status.Facts;
        if (status.Capabilities.UsesAccounts && facts.TryGetValue("account.session", out var session)
            && _deps.AccountProviders is { } providers)
        {
            var matches = new Dictionary<string, string>(facts, StringComparer.Ordinal);
            var downloads = facts.GetValueOrDefault("account.download")?.Split(',') ?? [];
            foreach (var provider in providers.List())
            {
                if (!provider.Capabilities.Contains(session, StringComparer.Ordinal)) continue;
                matches["account.provider." + provider.Id] = downloads.Any(provider.Capabilities.Contains)
                    ? "download" : "play";
            }
            facts = matches;
        }
        var unavailable = result.InspectionError is { } error
            ? new ApiDiagnostic(
                "game.inspection-failed",
                ApiSeverity.Warning,
                ApiRedaction.RedactText(status.Summary),
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gameId"] = status.Id,
                })
            : null;
        var next = new NextAction(
            status.Ready
                ? status.Capabilities.CanLaunch ? "game.launch" : "game.ready"
                : "game.setup",
            Subject: status.Id);
        var card = new GameCard(
            status.Id,
            status.DisplayName,
            status.Ready,
            status.Summary,
            status.InstallState,
            status.InstallDetail,
            status.InstallEvidence,
            status.Capabilities,
            status.Image,
            status.SelectedInstanceId,
            status.SelectedAccountId,
            status.SelectedIdentity,
            status.SelectedSubject,
            status.Steps.Select(step => new GameReadinessStep(step.Label, step.Done)).ToArray(),
            status.Instances,
            facts,
            includeStats ? result.Stats : null,
            status.OwningStore,
            status.Source,
            status.Kind,
            status.ExternalIdentity,
            next,
            unavailable)
        {
            Branding = status.Branding,
            CatalogGeneration = snapshot.CatalogGeneration,
            StateRevision = snapshot.Revision,
            DaemonEpoch = snapshot.DaemonEpoch,
        };
        return ApiRedaction.Redact(card);
    }
}
