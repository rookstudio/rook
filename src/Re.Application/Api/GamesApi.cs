using Re.Application.Launching;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using ApiEffect = Re.Product.Api.Effect;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public Task<Page<GameTarget>> QueryTargetsAsync(
        TargetsQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            var games = await ListGamesForModuleOperationAsync(
                "targets.query", query.GameId, token).ConfigureAwait(false);
            var state = Snapshot();
            var all = await ListTargetsForSnapshotAsync(games, query.GameId, token)
                .ConfigureAwait(false);
            var filtered = all.Where(target =>
                (query.Kind is null || target.Kind == query.Kind.Value)
                && (string.IsNullOrWhiteSpace(query.Capability)
                    || target.HasCapability(query.Capability)));
            var key = EffectPlanner.Fingerprint(
                "targets",
                query.GameId,
                query.Kind?.ToString(),
                query.Capability);
            return ApiPaging.Slice(filtered, query.Page, key, state);
        }, ct);
    }

    /// <inheritdoc />
    public async Task<GameTarget> GetTargetAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default)
    {
        var game = RequireText(gameId, nameof(gameId));
        var target = RequireText(targetId, nameof(targetId));
        var games = await ListGamesForModuleOperationAsync("target.get", game, ct)
            .ConfigureAwait(false);
        return await FindTargetForSnapshotAsync(games, game, target, ct).ConfigureAwait(false)
            ?? throw new ApiException(new ApiError(
                ApiErrorCodes.TargetNotFound,
                $"Game '{game}' has no target '{target}'."));
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanTargetSwitchAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default)
    {
        var game = RequireText(gameId, nameof(gameId));
        var target = RequireText(targetId, nameof(targetId));
        var state = Snapshot();
        return await PlanTargetSwitchCoreAsync(game, target, state, ct).ConfigureAwait(false);
    }

    private async Task<EffectPlanView> PlanTargetSwitchCoreAsync(
        string gameId,
        string targetId,
        StateSnapshot state,
        CancellationToken ct)
    {
        var games = await ListGamesForModuleOperationAsync(
            "target.select.plan", gameId, ct).ConfigureAwait(false);
        var target = await FindTargetForSnapshotAsync(games, gameId, targetId, ct)
            .ConfigureAwait(false)
            ?? throw new ApiException(new ApiError(
                ApiErrorCodes.TargetNotFound,
                $"Game '{gameId}' has no target '{targetId}'."));
        var diagnostics = target.Rules.CanSelect
            ? Array.Empty<ApiDiagnostic>()
            : Diagnostic(
                GameTargetErrorCodes.NoSwitch,
                ApiSeverity.Error,
                $"'{target.Name}' does not expose a selection rule.",
                details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gameId"] = gameId,
                    ["targetId"] = targetId,
                });
        var effects = new[] { new ApiEffect(EffectKind.Write, TargetScope(gameId, targetId)) };
        var input = EffectPlanner.Fingerprint(
            "target.select",
            gameId,
            targetId,
            target.Kind.ToString(),
            target.Active ? "active" : "inactive",
            target.Version ?? string.Empty);
        return EffectPlanner.Plan(
            "target.select",
            input,
            null,
            target.Rules.CanSelect,
            effects,
            [EffectKind.Write],
            diagnostics,
            state);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<GameTarget>> SelectTargetAsync(
        TargetSelectCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var game = RequireText(command.GameId, nameof(command.GameId));
        var targetId = RequireText(command.TargetId, nameof(command.TargetId));
        EffectPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanTargetSwitchCoreAsync(game, targetId, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint("target.select", game, targetId);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "target.select", input, preflightState, preflight.PlanHash, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Select target {targetId}",
            "target.select",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanTargetSwitchCoreAsync(
                        game, targetId, Snapshot(), locked).ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, command.Consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var targets = Require(_deps.Targets, "targets");
                    var existing = await targets.FindAsync(game, targetId, inner).ConfigureAwait(false);
                    if (_deps.Checkpoints is not null
                        && existing?.HasCapability(GameTargetCapabilities.Backup) == true)
                    {
                        AuthorizeDependency(_deps.Checkpoints, "target.select");
                        await _deps.Checkpoints.CreateAsync(
                            game, existing.Id, "before target switch", inner).ConfigureAwait(false);
                        _state.PublishDomain(
                            "checkpoints",
                            gameId: game,
                            targetId: existing.Id,
                            operationId: context.OperationId);
                    }
                    var selected = await targets.SelectAsync(game, targetId, inner).ConfigureAwait(false);
                    _state.PublishDomain(
                        "targets",
                        gameId: game,
                        targetId: selected.Id,
                        operationId: context.OperationId);
                    return OperationRunResult<GameTarget>.Success(selected);
                }, token).ConfigureAwait(false);
            },
            gameId: game,
            targetId: targetId);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<GameTarget>> CreateTargetAsync(
        GameTargetCreateCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var game = RequireText(command.GameId, nameof(command.GameId));
        var name = RequireText(command.Name, nameof(command.Name));
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        await EnsureModulePlacementAsync("target.create", game, ct).ConfigureAwait(false);
        var options = command.Options is null
            ? string.Empty
            : string.Join(";", command.Options
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}"));
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint(
            "target.create", game, name, command.Kind.ToString(), options);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "target.create", input, state, null, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Create target {name}",
            "target.create",
            async (context, token) => await RunOperationAsync(async inner =>
            {
                var targets = Require(_deps.Targets, "targets");
                var created = await targets.CreateAsync(
                    game,
                    new GameTargetCreateRequest(name, command.Kind, command.Options),
                    inner).ConfigureAwait(false);
                _state.PublishDomain(
                    "targets",
                    gameId: game,
                    targetId: created.Id,
                    operationId: context.OperationId);
                return OperationRunResult<GameTarget>.Success(created);
            }, token).ConfigureAwait(false),
            gameId: game);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<GameTarget>> DeleteTargetAsync(
        GameTargetDeleteCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var game = RequireText(command.GameId, nameof(command.GameId));
        var targetId = RequireText(command.TargetId, nameof(command.TargetId));
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Delete);
        await EnsureModulePlacementAsync("target.delete", game, ct).ConfigureAwait(false);
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint("target.delete", game, targetId);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "target.delete", input, state, null, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Delete target {targetId}",
            "target.delete",
            async (context, token) => await RunOperationAsync(async inner =>
            {
                var targets = Require(_deps.Targets, "targets");
                var existing = await targets.FindAsync(game, targetId, inner).ConfigureAwait(false)
                    ?? throw new ApiException(new ApiError(
                        ApiErrorCodes.TargetNotFound,
                        $"Game '{game}' has no target '{targetId}'."));
                await targets.DeleteAsync(game, targetId, inner).ConfigureAwait(false);
                _state.PublishDomain(
                    "targets",
                    gameId: game,
                    targetId: targetId,
                    operationId: context.OperationId);
                return OperationRunResult<GameTarget>.Success(existing);
            }, token).ConfigureAwait(false),
            gameId: game,
            targetId: targetId);
    }

    /// <inheritdoc />
    public Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(
        CheckpointQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("checkpoints.query", query.GameId, token).ConfigureAwait(false);
            var checkpoints = Require(_deps.Checkpoints, "checkpoints");
            var state = Snapshot();
            var all = await checkpoints.ListAsync(query.GameId, query.TargetId, token)
                .ConfigureAwait(false);
            var key = EffectPlanner.Fingerprint("checkpoints", query.GameId, query.TargetId);
            return ApiPaging.Slice(all, query.Page, key, state);
        }, ct);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(
        CheckpointCreateCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var game = RequireText(command.GameId, nameof(command.GameId));
        var targetId = RequireText(command.TargetId, nameof(command.TargetId));
        var reason = RequireText(command.Reason, nameof(command.Reason));
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        await EnsureModulePlacementAsync("checkpoint.create", game, ct).ConfigureAwait(false);
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint("checkpoint.create", game, targetId, reason);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "checkpoint.create", input, state, null, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Create checkpoint for {targetId}",
            "checkpoint.create",
            async (context, token) => await RunOperationAsync(async inner =>
            {
                var checkpoints = Require(_deps.Checkpoints, "checkpoints");
                var checkpoint = await checkpoints.CreateAsync(game, targetId, reason, inner)
                    .ConfigureAwait(false);
                _state.PublishDomain(
                    "checkpoints",
                    gameId: game,
                    targetId: targetId,
                    operationId: context.OperationId);
                return OperationRunResult<GameTargetCheckpoint>.Success(checkpoint);
            }, token).ConfigureAwait(false),
            gameId: game,
            targetId: targetId);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(
        CheckpointRestoreCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var checkpointId = RequireText(command.CheckpointId, nameof(command.CheckpointId));
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        await EnsureModulePlacementAsync("checkpoint.restore", null, ct).ConfigureAwait(false);
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint("checkpoint.restore", checkpointId);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "checkpoint.restore", input, state, null, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Restore checkpoint {checkpointId}",
            "checkpoint.restore",
            async (context, token) => await RunOperationAsync(async inner =>
            {
                var checkpoints = Require(_deps.Checkpoints, "checkpoints");
                var restored = await checkpoints.RestoreAsync(checkpointId, inner)
                    .ConfigureAwait(false);
                _state.PublishDomain(
                    "checkpoints",
                    operationId: context.OperationId);
                return OperationRunResult<GameTargetCheckpointRestore>.Success(restored);
            }, token).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task<LaunchPlanView> PreviewLaunchAsync(
        LaunchCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return GuardAsync(
            token => PlanLaunchCoreAsync(command, Snapshot(), token), ct);
    }

    private async Task<LaunchPlanView> PlanLaunchCoreAsync(
        LaunchCommand command,
        StateSnapshot state,
        CancellationToken ct)
    {
        var gameId = RequireText(command.GameId, nameof(command.GameId));
        var targetId = RequireText(command.TargetId, nameof(command.TargetId));
        var games = await ListGamesForModuleOperationAsync("launch.plan", gameId, ct)
            .ConfigureAwait(false);
        var workflow = Require(_deps.Launch, "launch");
        var target = await FindTargetForSnapshotAsync(games, gameId, targetId, ct)
            .ConfigureAwait(false)
            ?? throw new ApiException(new ApiError(
                ApiErrorCodes.TargetNotFound,
                $"Game '{gameId}' has no target '{targetId}'."));
        var request = new ApplicationLaunchRequest(
            new LaunchTarget(target.Id, command.SubjectKind),
            command.IdentityId is { Length: > 0 } identity ? LaunchIdentity.Named(identity) : null,
            command.Executable,
            AllowLaunch: false,
            command.Offline,
            command.ServerAddress,
            command.ServerPort,
            command.Detach);
        var result = await workflow.LaunchAsync(request, ct).ConfigureAwait(false);
        var preview = result.Preview;
        var diagnostics = new List<ApiDiagnostic>();
        if (result.Refusal is { } refusal)
        {
            diagnostics.Add(new ApiDiagnostic(refusal.Code, ApiSeverity.Error, refusal.Message));
        }
        else if (preview is null)
        {
            diagnostics.Add(new ApiDiagnostic(
                "launch.undescribable",
                ApiSeverity.Error,
                "No process effect can be proposed until the launch is describable."));
        }

        var effects = preview is null
            ? Array.Empty<ApiEffect>()
            : preview.Effects.Select(MapLaunchEffect).Distinct().ToArray();
        var required = effects
            .Select(effect => effect.Kind)
            .Where(kind => kind != EffectKind.Read)
            .Distinct()
            .OrderBy(kind => kind)
            .ToArray();
        var canApply = result.Refusal is null && preview is not null;
        var input = EffectPlanner.Fingerprint(
            "launch",
            gameId,
            target.Id,
            target.Kind.ToString(),
            target.Version ?? string.Empty,
            command.IdentityId,
            command.Executable,
            command.Offline.ToString(),
            command.ServerAddress,
            command.ServerPort?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            command.SubjectKind,
            command.Detach.ToString());
        var payload = preview is null
            ? null
            : EffectPlanner.Fingerprint(
                preview.Source.Value,
                preview.Subject.Kind,
                preview.Subject.Id,
                preview.Consent,
                preview.Caveat,
                string.Join(",", effects.Select(effect =>
                    $"{effect.Kind}:{effect.Scope}:{effect.Detail}")));
        var plan = EffectPlanner.Plan(
            "launch",
            input,
            payload,
            canApply,
            effects,
            required,
            diagnostics,
            state);
        return new LaunchPlanView(
            plan.PlanId,
            plan.PlanHash,
            plan.CanApply,
            plan.Effects,
            plan.RequiredGrants,
            plan.Diagnostics,
            preview?.Source.Value ?? result.Source.Value,
            preview?.Subject.Kind ?? result.Subject.Kind,
            preview?.Subject.Id ?? result.Subject.Id,
            preview?.Consent,
            preview?.Caveat);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<LaunchOutcome>> LaunchAsync(
        LaunchCommand command,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var gameId = RequireText(command.GameId, nameof(command.GameId));
        var targetId = RequireText(command.TargetId, nameof(command.TargetId));
        await EnsureModulePlacementAsync("launch", gameId, ct).ConfigureAwait(false);
        LaunchPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanLaunchCoreAsync(command, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint(
            "launch",
            gameId,
            targetId,
            command.IdentityId,
            command.Executable,
            command.Offline.ToString(),
            command.ServerAddress,
            command.ServerPort?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            command.SubjectKind,
            command.Detach.ToString());
        var fingerprint = EffectPlanner.RequestFingerprint(
            "launch", input, preflightState, preflight.PlanHash, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Launch {gameId}/{targetId}",
            "launch",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanLaunchCoreAsync(command, Snapshot(), locked)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var workflow = Require(_deps.Launch, "launch");
                    var request = new ApplicationLaunchRequest(
                        new LaunchTarget(targetId, command.SubjectKind),
                        command.IdentityId is { Length: > 0 } identity
                            ? LaunchIdentity.Named(identity)
                            : null,
                        command.Executable,
                        AllowLaunch: true,
                        command.Offline,
                        command.ServerAddress,
                        command.ServerPort,
                        command.Detach);
                    var result = await workflow.LaunchAsync(request, inner).ConfigureAwait(false);
                    var outcome = MapLaunchOutcome(result);
                    _state.PublishDomain(
                        "games",
                        gameId: gameId,
                        targetId: targetId,
                        operationId: context.OperationId,
                        diagnostics: outcome.Diagnostics);
                    if (result.Refusal is { } refusal)
                    {
                        return OperationRunResult<LaunchOutcome>.Failure(
                            new ApiError(refusal.Code, refusal.Message, Diagnostics: outcome.Diagnostics),
                            outcome,
                            outcome.Diagnostics);
                    }
                    if (result.RecoveryRequired)
                    {
                        return OperationRunResult<LaunchOutcome>.RecoveryRequired(
                            new ApiError(
                                "launch.recovery-required",
                                "The launch needs explicit recovery.",
                                Diagnostics: outcome.Diagnostics),
                            outcome,
                            outcome.Diagnostics);
                    }
                    if (result.Approved && !result.Successful)
                    {
                        return OperationRunResult<LaunchOutcome>.Failure(
                            new ApiError(
                                "launch.failed",
                                result.Error ?? "The launch did not complete.",
                                Diagnostics: outcome.Diagnostics),
                            outcome,
                            outcome.Diagnostics);
                    }
                    return OperationRunResult<LaunchOutcome>.Success(outcome, outcome.Diagnostics);
                }, token).ConfigureAwait(false);
            },
            gameId: gameId,
            targetId: targetId);
    }

    private static LaunchOutcome MapLaunchOutcome(ApplicationLaunchResult result)
    {
        var diagnostics = new List<ApiDiagnostic>();
        if (result.Refusal is { } refusal)
        {
            diagnostics.Add(new ApiDiagnostic(
                refusal.Code, ApiSeverity.Error, ApiRedaction.RedactText(refusal.Message)));
        }
        else if (!string.IsNullOrWhiteSpace(result.Diagnostics))
        {
            diagnostics.Add(new ApiDiagnostic(
                "launch.diagnostics",
                ApiSeverity.Warning,
                ApiRedaction.RedactText(result.Diagnostics)));
        }
        var outcome = new LaunchOutcome(
            result.Approved,
            result.Started,
            result.Successful,
            result.ExitCode,
            result.Error,
            result.Consent,
            result.Caveat,
            result.Recovered,
            result.Refusal is null
                ? null
                : new LaunchRefusalView(result.Refusal.Code, result.Refusal.Message),
            result.RecoveryRequired,
            diagnostics,
            result.SessionId,
            result.Detached);
        return ApiRedaction.Redact(outcome);
    }

    private async Task<IReadOnlyList<GameTarget>> ListTargetsForSnapshotAsync(
        IReadOnlyList<IGameStatus> games,
        string? gameId,
        CancellationToken ct)
    {
        var targets = Require(_deps.Targets, "targets");
        return targets is GameTargetRegistry registry
            ? await registry.ListAsync(games, gameId, ct).ConfigureAwait(false)
            : await targets.ListAsync(gameId, ct).ConfigureAwait(false);
    }

    private async Task<GameTarget?> FindTargetForSnapshotAsync(
        IReadOnlyList<IGameStatus> games,
        string gameId,
        string targetId,
        CancellationToken ct)
    {
        var targets = Require(_deps.Targets, "targets");
        return targets is GameTargetRegistry registry
            ? await registry.FindAsync(games, gameId, targetId, ct).ConfigureAwait(false)
            : await targets.FindAsync(gameId, targetId, ct).ConfigureAwait(false);
    }

    private static ApiEffect MapLaunchEffect(Re.Kernel.Contracts.Effect effect)
    {
        var kind = effect.Kind switch
        {
            EffectKinds.FileSystem when effect.Write => EffectKind.Write,
            EffectKinds.FileSystem => EffectKind.Read,
            EffectKinds.FileDelete => EffectKind.Delete,
            "proc" => EffectKind.Process,
            "net" => EffectKind.Network,
            "secret" => EffectKind.Secret,
            _ => effect.Write ? EffectKind.Write : EffectKind.Read,
        };
        return new ApiEffect(kind, effect.Target, effect.Kind);
    }

    private static string TargetScope(string gameId, string targetId) =>
        $"game:{gameId}/target:{targetId}";

    private static async Task<T> GuardAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        try
        {
            return await action(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not ApiException)
        {
            throw new ApiException(ApiErrorMapper.Map(exception));
        }
    }

    private static async Task<OperationRunResult<T>> RunOperationAsync<T>(
        Func<CancellationToken, Task<OperationRunResult<T>>> action,
        CancellationToken ct)
    {
        try
        {
            return await action(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var mapped = ApiErrorMapper.Map(exception);
            return OperationRunResult<T>.Failure(mapped);
        }
    }
}
