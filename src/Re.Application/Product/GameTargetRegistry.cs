using Re.Application.Product;
using Re.Product;

namespace Re.Application;

/// <summary>The live catalog over game contributions. A new module publishes its canonical
/// <see cref="GameStatus.Targets"/>; an older module is projected from its instance rows or its
/// selected subject, so the platform never has two independent target lists.</summary>
public sealed class GameTargetRegistry(IGameStatusRegistry games, IPlayStats? stats = null)
    : IGameTargetRegistry
{
    private readonly IGameStatusRegistry _games =
        games ?? throw new ArgumentNullException(nameof(games));
    private readonly IPlayStats? _stats = stats;

    /// <inheritdoc />
    public async Task<IReadOnlyList<GameTarget>> ListAsync(
        string? gameId = null,
        CancellationToken ct = default)
    {
        var games = await _games.ListAsync(ct).ConfigureAwait(false);
        return await InspectGamesAsync(games, gameId, ct).ConfigureAwait(false);
    }

    /// <summary>Projects targets from an already-authorized game snapshot so the placement gate
    /// and the read that inspects module code operate on the same instances.</summary>
    internal Task<IReadOnlyList<GameTarget>> ListAsync(
        IReadOnlyList<IGameStatus> games,
        string? gameId,
        CancellationToken ct = default) =>
        InspectGamesAsync(games, gameId, ct);

    private async Task<IReadOnlyList<GameTarget>> InspectGamesAsync(
        IReadOnlyList<IGameStatus> games,
        string? gameId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(games);
        var statsById = await GameStatusPlayProjection.ReadAllAsync(_stats, ct).ConfigureAwait(false);
        var result = new List<GameTarget>();
        foreach (var game in games)
        {
            if (!string.IsNullOrWhiteSpace(gameId)
                && !string.Equals(game.Id, gameId, StringComparison.Ordinal))
            {
                continue;
            }
            try
            {
                var status = await game.InspectAsync(ct).ConfigureAwait(false);
                status = GameStatusPlayProjection.Apply(
                    status, statsById.GetValueOrDefault(status.Id));
                var published = (status.Targets ?? [])
                    .Where(target => target is not null && string.Equals(
                        target.GameId, game.Id, StringComparison.Ordinal))
                    .ToArray();
                result.AddRange(published.Length > 0
                    ? published
                    : Project(status, game));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A broken game must not hide another game's targets; its card already carries
                // the inspection failure.
            }
        }
        return result
            .OrderBy(target => target.GameId, StringComparer.Ordinal)
            .ThenBy(target => target.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(target => target.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<GameTarget?> FindAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(targetId))
            return null;
        return (await ListAsync(gameId, ct).ConfigureAwait(false))
            .FirstOrDefault(target => string.Equals(
                target.Id, targetId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Finds a target from an already-authorized game snapshot without re-listing.</summary>
    internal async Task<GameTarget?> FindAsync(
        IReadOnlyList<IGameStatus> games,
        string gameId,
        string targetId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(targetId))
            return null;
        return (await ListAsync(games, gameId, ct).ConfigureAwait(false))
            .FirstOrDefault(target => string.Equals(
                target.Id, targetId, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public async Task<GameTarget> SelectAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default)
    {
        var game = await RequireGameAsync(gameId, ct).ConfigureAwait(false);

        if (game is IGameTargetSwitch selection)
        {
            GameTarget selected;
            try
            {
                selected = await selection.SelectTargetAsync(targetId, ct).ConfigureAwait(false);
            }
            catch (GameTargetException)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.SelectFailed,
                    $"'{game.DisplayName}' could not activate '{targetId}': {exception.Message}");
            }
            if (!string.Equals(selected.Id, targetId, StringComparison.OrdinalIgnoreCase))
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.NoTarget,
                    $"'{game.DisplayName}' selected '{selected.Id}', not the requested target "
                    + $"'{targetId}'.");
            }
            return selected;
        }

        var target = (await ListAsync(gameId, ct).ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(
                candidate.Id, targetId, StringComparison.OrdinalIgnoreCase))
            ?? throw new GameTargetException(
                GameTargetErrorCodes.NoTarget,
                $"'{game.DisplayName}' has no target '{targetId}'.");
        if (target.Rules.CanSelect && target.Active)
            return target;
        throw new GameTargetException(
            GameTargetErrorCodes.NoSwitch,
            $"'{game.DisplayName}' does not expose a selection rule for '{targetId}'. "
            + "Use the game's own command for this global target.");
    }

    /// <inheritdoc />
    public async Task<GameTarget> CreateAsync(
        string gameId,
        GameTargetCreateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var game = await RequireGameAsync(gameId, ct).ConfigureAwait(false);
        if (game is not IGameTargetLifecycle lifecycle)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoLifecycle,
                $"'{game.DisplayName}' does not expose a target creation rule.");
        }
        if (request.Source is { } source)
        {
            var target = await FindAsync(gameId, source.TargetId, ct).ConfigureAwait(false);
            if (target is null || target.Id != source.TargetId || target.Kind != request.Kind
                || source.Action is not (GameTargetCapabilities.Rename or GameTargetCapabilities.Duplicate)
                || !target.HasCapability(source.Action) || request.ImportPath is not null
                || request.Options is { Count: > 0 } || request.AllowDownload)
                throw new GameTargetException(GameTargetErrorCodes.NoCreate,
                    $"'{game.DisplayName}' does not support this change to '{source.TargetId}'.");
        }
        try
        {
            var created = await lifecycle.CreateTargetAsync(request, ct).ConfigureAwait(false);
            if (request.Source is { } original
                && (original.Action == GameTargetCapabilities.Rename) != (created.Id == original.TargetId))
                throw new GameTargetException(GameTargetErrorCodes.CreateFailed,
                    $"'{game.DisplayName}' returned an unexpected target identity.");
            if (!string.Equals(created.GameId, game.Id, StringComparison.Ordinal))
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.CreateFailed,
                    $"'{game.DisplayName}' returned a target owned by '{created.GameId}'.");
            }
            return created;
        }
        catch (GameTargetException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.CreateFailed,
                $"'{game.DisplayName}' could not create the target: {exception.Message}");
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default)
    {
        var game = await RequireGameAsync(gameId, ct).ConfigureAwait(false);
        var target = (await ListAsync(gameId, ct).ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(
                candidate.Id, targetId, StringComparison.OrdinalIgnoreCase))
            ?? throw new GameTargetException(
                GameTargetErrorCodes.NoTarget,
                $"'{game.DisplayName}' has no target '{targetId}'.");
        if (!target.Rules.CanDelete)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoDelete,
                $"'{game.DisplayName}' does not allow deleting '{target.Name}'.");
        }
        if (game is not IGameTargetLifecycle lifecycle)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoLifecycle,
                $"'{game.DisplayName}' does not expose a target deletion rule.");
        }
        try
        {
            await lifecycle.DeleteTargetAsync(target.Id, ct).ConfigureAwait(false);
        }
        catch (GameTargetException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.DeleteFailed,
                $"'{game.DisplayName}' could not delete '{target.Name}': {exception.Message}");
        }
    }

    private async Task<IGameStatus> RequireGameAsync(string gameId, CancellationToken ct) =>
        (await _games.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(candidate.Id, gameId, StringComparison.Ordinal))
        ?? throw new GameTargetException(
            GameTargetErrorCodes.NoGame,
            $"No installed game contribution owns '{gameId}'.");

    /// <summary>Compatibility projection for a module compiled before <see cref="GameTarget"/>.
    /// The canonical list wins as soon as the module publishes it.</summary>
    private static IReadOnlyList<GameTarget> Project(GameStatus status, IGameStatus game)
    {
        var capabilities = Capabilities(game, status);
        var rules = new GameTargetRules(
            CanSelect: status.SelectedSubject is not null || status.Instances.Count > 1,
            CanCreate: game is IGameTargetLifecycle,
            AllowsAutoApply: status.Instances.Count > 0);
        if (status.Instances.Count > 0)
        {
            return status.Instances
                .Select(instance => GameTargetProjection.FromInstance(
                    instance,
                    status.DisplayName,
                    capabilities,
                    rules))
                .ToArray();
        }

        var id = status.SelectedSubject?.Id ?? "install";
        var name = status.SelectedSubject?.DisplayName ?? status.DisplayName;
        var kind = status.SelectedSubject is null
            ? GameTargetKind.Global
            : GameTargetKind.Profile;
        return
        [
            new GameTarget(
                status.Id,
                status.DisplayName,
                id,
                name,
                kind,
                kind == GameTargetKind.Global
                    ? GameTargetIsolation.GlobalMutation
                    : GameTargetIsolation.Switched,
                null,
                0,
                Active: true,
                Installed: status.InstallState
                    is not LauncherGameInstallState.NotInstalled)
            {
                Detail = status.InstallDetail,
                Capabilities = capabilities,
                Rules = rules,
            },
        ];
    }

    private static string[] Capabilities(IGameStatus game, GameStatus status)
    {
        var capabilities = new List<string>();
        if (game is IContentGame or IContentApply or IContentDeployment)
            capabilities.Add(GameTargetCapabilities.Content);
        if (game is ISaveGame)
            capabilities.Add(GameTargetCapabilities.Saves);
        if (game is ICaptureSource)
            capabilities.Add(GameTargetCapabilities.Capture);
        if (game is IDiagnostics)
            capabilities.Add(GameTargetCapabilities.Diagnostics);
        if (game is IBackupGame)
            capabilities.Add(GameTargetCapabilities.Backup);
        if (status.Capabilities.CanLaunch)
            capabilities.Add(GameTargetCapabilities.Launch);
        return capabilities.ToArray();
    }
}
