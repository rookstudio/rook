using Re.Application.Product;
using Re.Product;
using Re.Product.Api;
using ApiEffect = Re.Product.Api.Effect;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public Task<Page<ContentProfile>> QueryContentProfilesAsync(
        ContentProfilesQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            var games = await ListGamesForModuleOperationAsync(
                "content.profiles", query.GameId, token).ConfigureAwait(false);
            var state = Snapshot();
            var candidates = games
                .OfType<IContentGame>()
                .Where(game => string.IsNullOrWhiteSpace(query.GameId)
                    || string.Equals(game.GameId, query.GameId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(game => game.GameId, StringComparer.Ordinal)
                .ToArray();
            if (candidates.Length == 0)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.NoGame,
                    string.IsNullOrWhiteSpace(query.GameId)
                        ? "No installed game exposes a content profile."
                        : $"No installed game exposes a content profile for '{query.GameId}'.");
            }

            var profiles = new List<ContentProfile>();
            foreach (var game in candidates)
            {
                var items = (await game.ListProfilesAsync(token).ConfigureAwait(false) ?? [])
                    .Where(profile => profile is not null);
                foreach (var profile in items)
                {
                    if (!string.IsNullOrWhiteSpace(query.InstanceId)
                        && !string.Equals(
                            profile.InstanceId,
                            query.InstanceId.Trim(),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(query.Kind)
                        && !profile.Entries.Any(entry => string.Equals(
                            entry.Kind,
                            query.Kind,
                            StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                    var stamped = StampEdits(game, profile);
                    if (!query.IncludeDisabled)
                    {
                        stamped = stamped with
                        {
                            Entries = stamped.Entries.Where(entry => entry.Enabled).ToArray(),
                        };
                    }
                    profiles.Add(stamped);
                }
            }

            var key = EffectPlanner.Fingerprint(
                "content.profiles",
                query.GameId,
                query.InstanceId,
                query.Kind,
                query.IncludeDisabled.ToString());
            return ApiPaging.Slice(profiles, query.Page, key, state);
        }, ct);
    }

    /// <inheritdoc />
    public Task<ContentProfile> GetContentProfileAsync(
        string gameId,
        string instanceId,
        CancellationToken ct = default)
    {
        var game = RequireText(gameId, nameof(gameId));
        var instance = RequireText(instanceId, nameof(instanceId));
        return GuardAsync(async token =>
        {
            var (content, profile) = await ResolveContentAsync(game, instance, token)
                .ConfigureAwait(false);
            return StampEdits(content, profile);
        }, ct);
    }

    /// <inheritdoc />
    public Task<Page<ContentPackage>> SearchContentAsync(
        ContentSearchQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var request = query.Page ?? new PageRequest();
        if (request.Limit < 1 || request.Limit > 100)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ArgumentInvalid,
                "Content search page limit must be between 1 and 100."));
        }
        var limit = request.Limit;
        return GuardAsync(async token =>
        {
            var state = Snapshot();
            var key = EffectPlanner.Fingerprint(
                "content.search",
                query.Query,
                query.GameId,
                query.InstanceId,
                query.Kind,
                query.Source,
                limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var offset = ApiPaging.DecodeOffset(request.Cursor, key, state);
            if (offset % limit != 0)
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.InvalidCursor,
                    "The search cursor is not aligned to the page size."));
            }
            var pageNumber = offset / limit + 1;
            var (game, profile) = await ResolveContentAsync(
                query.GameId, query.InstanceId, token).ConfigureAwait(false);
            var packages = (await game.SearchAsync(
                    new ContentQuery(
                        profile.InstanceId,
                        query.Query ?? string.Empty,
                        query.Kind,
                        limit)
                    {
                        Source = string.IsNullOrWhiteSpace(query.Source) ? null : query.Source.Trim(),
                        Page = pageNumber,
                        GameVersion = profile.GameVersion,
                    },
                    token).ConfigureAwait(false) ?? [])
                .Where(package => package is not null)
                .ToArray();
            var next = packages.Length == limit
                ? ApiPaging.Encode(key, state, offset + limit)
                : null;
            return new Page<ContentPackage>(
                packages, next, state.CatalogGeneration, state.Revision, state.DaemonEpoch);
        }, ct);
    }

    /// <inheritdoc />
    public Task<ContentPlanView> PlanContentAsync(
        ContentPlanCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return GuardAsync(token => PlanContentCoreAsync(command, Snapshot(), token), ct);
    }

    private async Task<ContentPlanView> PlanContentCoreAsync(
        ContentPlanCommand command,
        StateSnapshot state,
        CancellationToken ct)
    {
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        if (command.Selections is null || command.Selections.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one provider:project selector.");
        }
        var selections = command.Selections
            .Where(selection => selection is not null)
            .ToArray();
        if (selections.Length == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one provider:project selector.");
        }

        var (game, profile) = await ResolveContentAsync(command.GameId, instanceId, ct)
            .ConfigureAwait(false);
        var resolution = await game.ResolveAsync(
                new ContentPlanRequest(profile.InstanceId, selections, command.Policy), ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"{profile.DisplayName} returned no content plan.");
        var packages = (resolution.Packages ?? []).Where(item => item is not null).ToArray();
        var conflicts = (resolution.Conflicts ?? []).Where(item => item is not null).ToArray();
        var warnings = (resolution.Warnings ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToArray();
        var diagnostics = new List<ApiDiagnostic>();
        diagnostics.AddRange(conflicts.Select(conflict => new ApiDiagnostic(
            "content.conflict",
            ApiSeverity.Error,
            conflict.Message,
            Details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["kind"] = conflict.Kind,
                ["packageId"] = conflict.PackageId,
            })));
        diagnostics.AddRange(warnings.Select(warning => new ApiDiagnostic(
            "content.warning",
            ApiSeverity.Warning,
            warning)));
        var effects = new[]
        {
            new ApiEffect(EffectKind.Write, $"game:{game.GameId}/instance:{profile.InstanceId}"),
            new ApiEffect(EffectKind.Network, $"game:{game.GameId}/catalog"),
        };
        var input = EffectPlanner.Fingerprint(
            "content.apply",
            game.GameId,
            profile.InstanceId,
            command.Policy,
            SelectionsFingerprint(selections));
        var payload = EffectPlanner.Fingerprint(
            string.Join(";", packages.Select(package =>
                $"{package.Id}@{package.Version}:{package.Kind}:{package.Source}")));
        var plan = EffectPlanner.Plan(
            "content.apply",
            input,
            payload,
            resolution.CanApply && conflicts.Length == 0,
            effects,
            [EffectKind.Write, EffectKind.Network],
            diagnostics,
            state);
        return new ContentPlanView(
            plan.PlanId,
            plan.PlanHash,
            plan.CanApply,
            plan.Effects,
            plan.RequiredGrants,
            plan.Diagnostics,
            game.GameId,
            profile.InstanceId,
            profile.DisplayName,
            packages,
            conflicts.Select(ApiRedaction.Redact).ToArray(),
            ApiRedaction.RedactLines(warnings),
            profile.Sources);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentApplyOutcome>> ApplyContentAsync(
        ContentApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        ContentPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanContentCoreAsync(
                PlanCommand(command), preflightState, token).ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var gameId = preflight.GameId;
        var input = EffectPlanner.Fingerprint(
            "content.apply",
            gameId,
            instanceId,
            command.Policy,
            SelectionsFingerprint(command.Selections));
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.apply", input, preflightState, preflight.PlanHash, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Install content · {preflight.DisplayName ?? instanceId}",
            "content.apply",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanContentCoreAsync(
                        PlanCommand(command), Snapshot(), locked).ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, command.Consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var (game, profile) = await ResolveContentAsync(
                        command.GameId, instanceId, inner).ConfigureAwait(false);
                    if (game is not IContentApply apply)
                    {
                        throw new ContentCapabilityException(
                            ContentErrorCodes.NoApply,
                            $"'{game.GameId}' exposes content listing and planning but not apply.");
                    }
                    string? checkpointId = null;
                    if (_deps.Targets is not null && _deps.Checkpoints is not null)
                    {
                        AuthorizeDependency(_deps.Targets, "content.apply");
                        AuthorizeDependency(_deps.Checkpoints, "content.apply");
                        var target = await _deps.Targets.FindAsync(
                            game.GameId, profile.InstanceId, inner).ConfigureAwait(false);
                        if (target?.HasCapability(GameTargetCapabilities.Backup) == true)
                        {
                            checkpointId = (await _deps.Checkpoints.CreateAsync(
                                game.GameId,
                                target.Id,
                                $"content install {profile.InstanceId}",
                                inner).ConfigureAwait(false)).Id;
                            _state.PublishDomain(
                                "checkpoints",
                                gameId: game.GameId,
                                targetId: target.Id,
                                operationId: context.OperationId);
                        }
                    }
                    var allowDownload = command.Consent?.Granted?.Contains(EffectKind.Network) == true;
                    var progress = new Progress<ContentApplyProgress>(update =>
                        context.ReportProgress(new OperationProgress(
                            context.OperationId,
                            OperationStatus.Running,
                            update.Stage,
                            update.Stage,
                            update.Fraction ?? 0,
                            update.Done,
                            update.Total,
                            0,
                            0)));
                    ContentApplyResult result;
                    try
                    {
                        result = await apply.ApplyAsync(
                                new ContentApplyRequest(
                                    profile.InstanceId,
                                    command.Selections,
                                    command.Policy,
                                    allowDownload,
                                    Confirmed: true),
                                progress,
                                inner).ConfigureAwait(false)
                            ?? throw new ContentCapabilityException(
                                ContentErrorCodes.NoApply,
                                $"{profile.DisplayName} returned no content apply result.");
                    }
                    catch (Exception exception)
                    {
                        ApiDiagnostic? restoreFailure = null;
                        if (checkpointId is not null && _deps.Checkpoints is not null)
                        {
                            AuthorizeDependency(_deps.Checkpoints, "content.apply.restore");
                            restoreFailure = await TryRestoreCheckpointAsync(
                                _deps.Checkpoints, checkpointId, exception).ConfigureAwait(false);
                        }
                        if (restoreFailure is not null)
                        {
                            var original = ApiErrorMapper.Map(exception);
                            var diagnostics = (original.Diagnostics ?? [])
                                .Append(restoreFailure)
                                .ToArray();
                            return OperationRunResult<ContentApplyOutcome>.RecoveryRequired(
                                ApiRedaction.Redact(original with { Diagnostics = diagnostics }),
                                diagnostics: ApiRedaction.RedactDiagnostics(diagnostics));
                        }
                        if (exception is OperationCanceledException && inner.IsCancellationRequested)
                            throw;
                        throw;
                    }
                    var outcome = new ContentApplyOutcome(
                        result.Applied,
                        game.GameId,
                        profile.InstanceId,
                        (result.Packages ?? []).Where(item => item is not null).ToArray(),
                        ApiRedaction.RedactLines(result.Warnings));
                    _state.PublishDomain(
                        "content",
                        gameId: game.GameId,
                        instanceId: profile.InstanceId,
                        operationId: context.OperationId);
                    return OperationRunResult<ContentApplyOutcome>.Success(outcome);
                }, token).ConfigureAwait(false);
            },
            gameId: gameId,
            targetId: instanceId);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SetContentEnabledAsync(
        ContentToggleCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        var ids = RequireIds(command.EntryIds);
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        return await GuardAsync(async inner =>
        {
            var (edit, profile) = await ResolveEditAsync(
                command.GameId, instanceId, edits => edits.Enabled, "enable or disable", inner)
                .ConfigureAwait(false);
            var updated = await edit.SetEnabledAsync(
                    new ContentToggleRequest(
                        profile.InstanceId, ids, command.Enabled, Confirmed: true),
                    inner)
                .ConfigureAwait(false);
            _state.PublishDomain(
                "content",
                gameId: edit.GameId,
                instanceId: profile.InstanceId);
            return StampEdits(edit, updated);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> ReorderContentAsync(
        ContentOrderCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        var ids = RequireIds(command.EntryIds);
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        return await GuardAsync(async inner =>
        {
            var (edit, profile) = await ResolveEditAsync(
                command.GameId, instanceId, edits => edits.Order, "order", inner)
                .ConfigureAwait(false);
            var updated = await edit.ReorderAsync(
                    new ContentOrderRequest(
                        profile.InstanceId, ids, Confirmed: true),
                    inner)
                .ConfigureAwait(false);
            _state.PublishDomain(
                "content",
                gameId: edit.GameId,
                instanceId: profile.InstanceId);
            return StampEdits(edit, updated);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SortContentAsync(
        ContentSortCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        return await GuardAsync(async inner =>
        {
            var (edit, profile) = await ResolveEditAsync(
                command.GameId, instanceId, edits => edits.Sort, "sort", inner)
                .ConfigureAwait(false);
            var updated = await edit.SortAsync(
                    new ContentSortRequest(
                        profile.InstanceId, Confirmed: true, command.Force),
                    inner)
                .ConfigureAwait(false);
            _state.PublishDomain(
                "content",
                gameId: edit.GameId,
                instanceId: profile.InstanceId);
            return StampEdits(edit, updated);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<ContentDeploymentState> GetDeploymentStateAsync(
        DeploymentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            var deployment = await ResolveDeploymentAsync(
                query.GameId, query.InstanceId, token).ConfigureAwait(false);
            return Normalize(await deployment.InspectAsync(
                    query.InstanceId!, deep: false, token).ConfigureAwait(false)
                ?? throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.NoCapability,
                    $"'{deployment.GameId}' returned no deployment state."));
        }, ct);
    }

    /// <inheritdoc />
    public Task<ContentDeploymentPlanView> PlanDeploymentAsync(
        DeploymentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
            (await PlanDeploymentCoreAsync(query, Snapshot(), token).ConfigureAwait(false)).View, ct);
    }

    private sealed record DeploymentPlanOutcome(
        ContentDeploymentPlanView View,
        string DomainPlanHash);

    private async Task<DeploymentPlanOutcome> PlanDeploymentCoreAsync(
        DeploymentQuery query,
        StateSnapshot state,
        CancellationToken ct)
    {
        ValidateDeploymentMethod(query.Method);
        var instanceId = RequireText(query.InstanceId, nameof(query.InstanceId));
        var deployment = await ResolveDeploymentAsync(query.GameId, instanceId, ct)
            .ConfigureAwait(false);
        var plan = Normalize(await deployment.PlanAsync(instanceId, query.Method, ct)
                .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment plan."));
        var effectKinds = new List<EffectKind> { EffectKind.Write };
        if (plan.Operations.Any(operation =>
                string.Equals(operation.Kind, ContentDeploymentOperationKinds.Delete, StringComparison.Ordinal)
                || string.Equals(operation.Kind, ContentDeploymentOperationKinds.Unlink, StringComparison.Ordinal)))
        {
            effectKinds.Add(EffectKind.Delete);
        }
        var effects = effectKinds
            .Select(kind => new ApiEffect(kind, $"game:{deployment.GameId}/instance:{instanceId}"))
            .ToArray();
        var required = effectKinds.Distinct().OrderBy(kind => kind).ToArray();
        var diagnostics = new List<ApiDiagnostic>();
        diagnostics.AddRange(plan.Conflicts
            .Where(conflict => conflict.Blocking)
            .Select(conflict => new ApiDiagnostic(
                conflict.Kind,
                ApiSeverity.Error,
                conflict.Message,
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["target"] = $"{conflict.Target.RootId}/{conflict.Target.RelativePath}",
                    ["entries"] = string.Join(",", conflict.EntryIds),
                })));
        diagnostics.AddRange(plan.Warnings.Select(warning => new ApiDiagnostic(
            "content.deployment.warning",
            ApiSeverity.Warning,
            warning)));
        var input = EffectPlanner.Fingerprint(
            "content.deployment",
            deployment.GameId,
            instanceId,
            query.Method,
            plan.PlanHash);
        var payload = EffectPlanner.Fingerprint(string.Join(";", plan.Operations.Select(
            operation => $"{operation.Kind}:{operation.Target.RootId}/{operation.Target.RelativePath}")));
        var effectPlan = EffectPlanner.Plan(
            "content.deployment",
            input,
            payload,
            plan.CanApply,
            effects,
            required,
            diagnostics,
            state);
        var view = new ContentDeploymentPlanView(
            effectPlan.PlanId,
            effectPlan.PlanHash,
            effectPlan.CanApply,
            effectPlan.Effects,
            effectPlan.RequiredGrants,
            effectPlan.Diagnostics,
            deployment.GameId,
            instanceId,
            query.Method,
            plan.Operations,
            plan.Conflicts.Select(ApiRedaction.Redact).ToArray(),
            ApiRedaction.RedactLines(plan.Warnings));
        return new DeploymentPlanOutcome(view, plan.PlanHash);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(
        DeploymentApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        ValidateDeploymentMethod(command.Method);
        DeploymentPlanOutcome preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanDeploymentCoreAsync(
                new DeploymentQuery(instanceId, command.GameId, command.Method),
                preflightState,
                token).ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight.View, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var gameId = preflight.View.GameId;
        var input = EffectPlanner.Fingerprint(
            "content.deployment", gameId, instanceId, command.Method);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.deployment",
            input,
            preflightState,
            preflight.View.PlanHash,
            command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Deploy content for {instanceId}",
            "content.deployment.apply",
            async (context, token) =>
            {
                var approved = await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanDeploymentCoreAsync(
                        new DeploymentQuery(instanceId, command.GameId, command.Method),
                        Snapshot(),
                        locked).ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan.View, command.Consent);
                    return plan;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var deployment = await ResolveDeploymentAsync(
                        command.GameId, instanceId, inner).ConfigureAwait(false);
                    var progress = new Progress<ContentApplyProgress>(update =>
                        context.ReportProgress(new OperationProgress(
                            context.OperationId,
                            OperationStatus.Running,
                            update.Stage,
                            update.Stage,
                            update.Fraction ?? 0,
                            update.Done,
                            update.Total,
                            0,
                            0)));
                    var result = Normalize(await deployment.ApplyAsync(
                            new ContentDeploymentRequest(
                                instanceId,
                                Confirmed: true,
                                Method: command.Method,
                                ExpectedPlanHash: approved.DomainPlanHash),
                            progress,
                            inner).ConfigureAwait(false)
                        ?? throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.NoCapability,
                            $"'{deployment.GameId}' returned no deployment result."));
                    _state.PublishDomain(
                        "content",
                        gameId: deployment.GameId,
                        instanceId: instanceId,
                        operationId: context.OperationId);
                    return OperationRunResult<ContentDeploymentResult>.Success(result);
                }, token).ConfigureAwait(false);
            },
            gameId: gameId,
            targetId: instanceId);
    }

    /// <inheritdoc />
    public Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(
        DeploymentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            var deployment = await ResolveDeploymentAsync(
                query.GameId, query.InstanceId, token).ConfigureAwait(false);
            var state = Normalize(await deployment.InspectAsync(
                    query.InstanceId!, deep: true, token).ConfigureAwait(false)
                ?? throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.NoCapability,
                    $"'{deployment.GameId}' returned no deployment state."));
            var tracked = state.Files.Where(file => file.EntryId is not null).ToArray();
            var findings = tracked
                .Where(file => file.State is ContentDeploymentStates.Missing
                    or ContentDeploymentStates.Modified
                    or ContentDeploymentStates.Conflict
                    or ContentDeploymentStates.Unhashed)
                .ToArray();
            var ok = findings.Length == 0 && state.Conflicts.Count == 0;
            return new LauncherContentDeploymentVerification(
                state.InstanceId,
                ok,
                state.Revision,
                tracked.Length,
                tracked.Count(file => file.State == ContentDeploymentStates.Deployed),
                tracked.Count(file => file.State == ContentDeploymentStates.Modified),
                tracked.Count(file => file.State == ContentDeploymentStates.Missing),
                tracked.Count(file => file.State is ContentDeploymentStates.Unhashed
                    or ContentDeploymentStates.Conflict),
                findings,
                state.Conflicts,
                state.Warnings);
        }, ct);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(
        DeploymentIngestCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        await EnsureModulePlacementAsync("content.deployment.ingest", command.GameId, ct)
            .ConfigureAwait(false);
        var targetsFingerprint = command.Targets is null
            ? string.Empty
            : string.Join(";", command.Targets
                .OrderBy(target => target.Target.RootId, StringComparer.Ordinal)
                .ThenBy(target => target.Target.RelativePath, StringComparer.Ordinal)
                .Select(target => $"{target.Target.RootId}/{target.Target.RelativePath}:{target.EntryId}"));
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint(
            "content.ingest", command.GameId, instanceId, targetsFingerprint);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.ingest", input, state, null, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Adopt external files for {instanceId}",
            "content.deployment.ingest",
            async (context, token) => await RunOperationAsync(async inner =>
            {
                var deployment = await ResolveDeploymentAsync(
                    command.GameId, instanceId, inner).ConfigureAwait(false);
                if (deployment is not IContentDeploymentIngest ingest)
                {
                    throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.NoCapability,
                        $"'{deployment.GameId}' exposes no external-change adoption capability.");
                }
                var targets = command.Targets;
                if (targets is null || targets.Count == 0)
                {
                    var state = Normalize(await deployment.InspectAsync(instanceId, false, inner)
                        .ConfigureAwait(false)
                        ?? throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.NoCapability,
                            $"'{deployment.GameId}' returned no deployment state."));
                    targets = state.Files
                        .Where(file => file.State == ContentDeploymentStates.Modified
                            || (file.State == ContentDeploymentStates.Untracked && file.EntryId is null))
                        .OrderBy(file => file.Target.RootId, StringComparer.Ordinal)
                        .ThenBy(file => file.Target.RelativePath, StringComparer.Ordinal)
                        .Select(file => new ContentDeploymentIngestTarget(file.Target, file.EntryId))
                        .ToArray();
                }
                if (targets.Count == 0)
                {
                    throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.PlanMismatch,
                        "No modified or untracked targets match the requested adoption.");
                }
                var result = Normalize(await ingest.IngestAsync(
                        new ContentDeploymentIngestRequest(
                            instanceId, Confirmed: true, Targets: targets),
                        inner).ConfigureAwait(false)
                    ?? throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.NoCapability,
                        $"'{ingest.GameId}' returned no adoption result."));
                _state.PublishDomain(
                    "content",
                    gameId: deployment.GameId,
                    instanceId: instanceId,
                    operationId: context.OperationId);
                return OperationRunResult<ContentDeploymentIngestResult>.Success(result);
            }, token).ConfigureAwait(false),
            gameId: command.GameId,
            targetId: instanceId);
    }

    /// <inheritdoc />
    public Task<EffectPlanView> PlanDeploymentPurgeAsync(
        DeploymentPurgePlanQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(token => PlanDeploymentPurgeCoreAsync(query, Snapshot(), token), ct);
    }

    private async Task<EffectPlanView> PlanDeploymentPurgeCoreAsync(
        DeploymentPurgePlanQuery query,
        StateSnapshot snapshot,
        CancellationToken ct)
    {
        var instanceId = RequireText(query.InstanceId, nameof(query.InstanceId));
        var deployment = await ResolveDeploymentAsync(query.GameId, instanceId, ct)
            .ConfigureAwait(false);
        var deploymentState = Normalize(await deployment.InspectAsync(instanceId, false, ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment state."));
        var scope = $"game:{deployment.GameId}/instance:{instanceId}";
        var mode = query.Force ? "force=true" : "force=false";
        var effects = new[]
        {
            new ApiEffect(EffectKind.Delete, scope, mode),
            new ApiEffect(EffectKind.Write, scope, mode),
        };
        var diagnostics = deploymentState.Warnings
            .Select(warning => new ApiDiagnostic(
                "content.deployment.warning", ApiSeverity.Warning, warning))
            .ToArray();
        var input = EffectPlanner.Fingerprint(
            "content.deployment.purge",
            deployment.GameId,
            instanceId,
            deploymentState.Revision ?? string.Empty,
            deploymentState.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            query.Force.ToString());
        return EffectPlanner.Plan(
            "content.deployment.purge",
            input,
            null,
            true,
            effects,
            [EffectKind.Delete, EffectKind.Write],
            diagnostics,
            snapshot);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(
        DeploymentPurgeCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var instanceId = RequireText(command.InstanceId, nameof(command.InstanceId));
        var query = new DeploymentPurgePlanQuery(instanceId, command.GameId, command.Force);
        EffectPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanDeploymentPurgeCoreAsync(query, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint(
            "content.purge", command.GameId, instanceId, command.Force.ToString());
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.purge", input, preflightState, preflight.PlanHash, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Purge deployment for {instanceId}",
            "content.deployment.purge",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanDeploymentPurgeCoreAsync(query, Snapshot(), locked)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, command.Consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var deployment = await ResolveDeploymentAsync(
                        command.GameId, instanceId, inner).ConfigureAwait(false);
                    var progress = new Progress<ContentApplyProgress>(update =>
                        context.ReportProgress(new OperationProgress(
                            context.OperationId,
                            OperationStatus.Running,
                            update.Stage,
                            update.Stage,
                            update.Fraction ?? 0,
                            update.Done,
                            update.Total,
                            0,
                            0)));
                    var result = Normalize(await deployment.PurgeAsync(
                            new ContentDeploymentPurgeRequest(
                                instanceId, Confirmed: true, Force: command.Force),
                            progress,
                            inner).ConfigureAwait(false)
                        ?? throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.NoCapability,
                            $"'{deployment.GameId}' returned no purge result."));
                    _state.PublishDomain(
                        "content",
                        gameId: deployment.GameId,
                        instanceId: instanceId,
                        operationId: context.OperationId);
                    return OperationRunResult<ContentDeploymentResult>.Success(result);
                }, token).ConfigureAwait(false);
            },
            gameId: command.GameId,
            targetId: instanceId);
    }

    /// <inheritdoc />
    public Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(
        PackQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("content.pack.query", query.GameId, token)
                .ConfigureAwait(false);
            var packs = Require(_deps.ContentPacks, "content-packs");
            var state = Snapshot();
            var all = await packs.ListGenerationsAsync(query.GameId, query.InstanceId, token)
                .ConfigureAwait(false);
            var key = EffectPlanner.Fingerprint("content.packs", query.GameId, query.InstanceId);
            return ApiPaging.Slice(all, query.Page, key, state);
        }, ct);
    }

    /// <inheritdoc />
    public Task<ContentPackCheck> CheckPackAsync(
        PackCheckQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("content.pack.check", query.GameId, token)
                .ConfigureAwait(false);
            var packs = Require(_deps.ContentPacks, "content-packs");
            return ApiRedaction.Redact(await packs.CheckAsync(
                query.GameId, query.InstanceId, query.PackId, token).ConfigureAwait(false));
        }, ct);
    }

    /// <inheritdoc />
    public Task<EffectPlanView> PlanPackApplyAsync(
        PackApplyPlanQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("content.pack.apply.plan", query.GameId, token)
                .ConfigureAwait(false);
            return await PlanPackApplyCoreAsync(query, Snapshot(), token).ConfigureAwait(false);
        }, ct);
    }

    private async Task<EffectPlanView> PlanPackApplyCoreAsync(
        PackApplyPlanQuery query,
        StateSnapshot state,
        CancellationToken ct)
    {
        var packs = Require(_deps.ContentPacks, "content-packs");
        var check = await packs.CheckAsync(
            query.GameId, query.InstanceId, query.PackId, ct).ConfigureAwait(false);
        var diagnostics = new List<ApiDiagnostic>();
        if (!check.Available)
        {
            diagnostics.Add(new ApiDiagnostic(
                "pack.no-update",
                ApiSeverity.Warning,
                check.Summary,
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["packId"] = check.PackId,
                }));
        }
        var effects = new List<ApiEffect>
        {
            new(EffectKind.Write, $"game:{check.GameId}/pack:{check.PackId}"),
        };
        var grants = new List<EffectKind> { EffectKind.Write };
        if (query.AllowNetwork)
        {
            effects.Add(new ApiEffect(EffectKind.Network, $"game:{check.GameId}/pack:{check.PackId}"));
            grants.Add(EffectKind.Network);
        }
        var input = EffectPlanner.Fingerprint(
            "content.pack.apply",
            check.GameId,
            check.InstanceId ?? string.Empty,
            check.PackId,
            query.Generation ?? string.Empty,
            check.CurrentVersion ?? string.Empty,
            check.AvailableVersion ?? string.Empty,
            check.Pinned.ToString(),
            query.AllowNetwork.ToString());
        return EffectPlanner.Plan(
            "content.pack.apply",
            input,
            null,
            check.Available || query.Generation is not null,
            effects,
            grants,
            diagnostics,
            state);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentPackResult>> ApplyPackAsync(
        PackApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var packId = RequireText(command.PackId, nameof(command.PackId));
        await EnsureModulePlacementAsync("content.pack.apply", command.GameId, ct)
            .ConfigureAwait(false);
        var query = new PackApplyPlanQuery(
            command.GameId, command.InstanceId, packId, command.Generation, command.AllowNetwork);
        EffectPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanPackApplyCoreAsync(query, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint(
            "content.pack.apply",
            command.GameId,
            command.InstanceId,
            packId,
            command.Generation,
            command.AllowNetwork.ToString());
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.pack.apply",
            input,
            preflightState,
            preflight.PlanHash,
            command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Apply content pack {packId}",
            "content.pack.apply",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanPackApplyCoreAsync(query, Snapshot(), locked)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, command.Consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var packs = Require(_deps.ContentPacks, "content-packs");
                    var progress = new Progress<ContentUpdateProgress>(update =>
                        context.ReportProgress(new OperationProgress(
                            context.OperationId,
                            OperationStatus.Running,
                            update.Stage,
                            update.Stage,
                            update.Fraction ?? 0,
                            update.Done ?? 0,
                            update.Total ?? 0,
                            0,
                            0)));
                    var result = Redact(await packs.ApplyAsync(
                            new ContentPackApplyRequest(
                                command.GameId ?? string.Empty,
                                command.InstanceId,
                                packId,
                                Confirmed: true,
                                AllowNetwork: command.AllowNetwork,
                                Generation: command.Generation),
                            progress,
                            inner).ConfigureAwait(false));
                    _state.PublishDomain(
                        "content",
                        gameId: result.GameId,
                        instanceId: result.InstanceId,
                        operationId: context.OperationId);
                    return OperationRunResult<ContentPackResult>.Success(result);
                }, token).ConfigureAwait(false);
            },
            gameId: command.GameId);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentPackResult>> PinPackAsync(
        PackPinCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var packId = RequireText(command.PackId, nameof(command.PackId));
        EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
        await EnsureModulePlacementAsync("content.pack.pin", command.GameId, ct)
            .ConfigureAwait(false);
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint(
            "content.pack.pin", command.GameId, command.InstanceId, packId, command.Pinned.ToString());
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.pack.pin", input, state, null, command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"PIN content pack {packId}",
            "content.pack.pin",
            async (context, token) => await RunOperationAsync(async inner =>
            {
                var packs = Require(_deps.ContentPacks, "content-packs");
                var result = Redact(await packs.PinAsync(
                        new ContentPackPinRequest(
                            command.GameId ?? string.Empty,
                            command.InstanceId,
                            packId,
                            command.Pinned,
                            Confirmed: true),
                        inner).ConfigureAwait(false));
                _state.PublishDomain(
                    "content",
                    gameId: result.GameId,
                    instanceId: result.InstanceId,
                    operationId: context.OperationId);
                return OperationRunResult<ContentPackResult>.Success(result);
            }, token).ConfigureAwait(false),
            gameId: command.GameId);
    }

    /// <inheritdoc />
    public Task<EffectPlanView> PlanPackRollbackAsync(
        PackRollbackPlanQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("content.pack.rollback.plan", query.GameId, token)
                .ConfigureAwait(false);
            return await PlanPackRollbackCoreAsync(query, Snapshot(), token).ConfigureAwait(false);
        }, ct);
    }

    private async Task<EffectPlanView> PlanPackRollbackCoreAsync(
        PackRollbackPlanQuery query,
        StateSnapshot state,
        CancellationToken ct)
    {
        var packs = Require(_deps.ContentPacks, "content-packs");
        var check = await packs.CheckAsync(
            query.GameId, query.InstanceId, query.PackId, ct).ConfigureAwait(false);
        var effects = new[]
        {
            new ApiEffect(EffectKind.Write, $"game:{check.GameId}/pack:{check.PackId}"),
        };
        var input = EffectPlanner.Fingerprint(
            "content.pack.rollback",
            check.GameId,
            check.InstanceId ?? string.Empty,
            check.PackId,
            query.Generation ?? string.Empty,
            check.CurrentVersion ?? string.Empty);
        return EffectPlanner.Plan(
            "content.pack.rollback",
            input,
            null,
            true,
            effects,
            [EffectKind.Write],
            Array.Empty<ApiDiagnostic>(),
            state);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentPackResult>> RollbackPackAsync(
        PackRollbackCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var packId = RequireText(command.PackId, nameof(command.PackId));
        await EnsureModulePlacementAsync("content.pack.rollback", command.GameId, ct)
            .ConfigureAwait(false);
        var query = new PackRollbackPlanQuery(
            command.GameId, command.InstanceId, packId, command.Generation);
        EffectPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanPackRollbackCoreAsync(query, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint(
            "content.pack.rollback",
            command.GameId,
            command.InstanceId,
            packId,
            command.Generation);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.pack.rollback",
            input,
            preflightState,
            preflight.PlanHash,
            command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Roll back content pack {packId}",
            "content.pack.rollback",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanPackRollbackCoreAsync(query, Snapshot(), locked)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, command.Consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var packs = Require(_deps.ContentPacks, "content-packs");
                    var progress = new Progress<ContentUpdateProgress>(update =>
                        context.ReportProgress(new OperationProgress(
                            context.OperationId,
                            OperationStatus.Running,
                            update.Stage,
                            update.Stage,
                            update.Fraction ?? 0,
                            update.Done ?? 0,
                            update.Total ?? 0,
                            0,
                            0)));
                    var result = Redact(await packs.RollbackAsync(
                            new ContentPackRollbackRequest(
                                command.GameId ?? string.Empty,
                                command.InstanceId,
                                packId,
                                Confirmed: true,
                                Generation: command.Generation),
                            progress,
                            inner).ConfigureAwait(false));
                    _state.PublishDomain(
                        "content",
                        gameId: result.GameId,
                        instanceId: result.InstanceId,
                        operationId: context.OperationId);
                    return OperationRunResult<ContentPackResult>.Success(result);
                }, token).ConfigureAwait(false);
            },
            gameId: command.GameId);
    }

    /// <inheritdoc />
    public Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(
        ContentUpdatesQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("content.update.query", query.GameId, token)
                .ConfigureAwait(false);
            var updates = Require(_deps.ContentUpdates, "content-updates");
            var state = Snapshot();
            var rows = (await updates.ListCachedAsync(
                    query.GameId, query.InstanceId, token)
                .ConfigureAwait(false))
                .Select(Redact)
                .ToArray();
            var key = EffectPlanner.Fingerprint(
                "content.updates",
                query.GameId,
                query.InstanceId);
            return ApiPaging.Slice(rows, query.Page, key, state);
        }, ct);
    }

    /// <inheritdoc />
    public Task<EffectPlanView> PlanContentUpdateCheckAsync(
        ContentUpdateCheckQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("content.update.check.plan", query.GameId, token)
                .ConfigureAwait(false);
            return await PlanContentUpdateCheckCoreAsync(query, Snapshot(), token)
                .ConfigureAwait(false);
        }, ct);
    }

    private async Task<EffectPlanView> PlanContentUpdateCheckCoreAsync(
        ContentUpdateCheckQuery query,
        StateSnapshot state,
        CancellationToken ct)
    {
        var gameId = RequireText(query.GameId, nameof(query.GameId));
        var updates = Require(_deps.ContentUpdates, "content-updates");
        // Resolve ownership without calling the provider; the explicit operation performs the check.
        _ = await updates.ListCachedAsync(gameId, query.InstanceId, ct).ConfigureAwait(false);
        var scope = $"game:{gameId}";
        var effects = new[]
        {
            new ApiEffect(EffectKind.Network, scope),
            new ApiEffect(EffectKind.Write, $"{scope}/updates.check-cache"),
        };
        var input = EffectPlanner.Fingerprint("content.update.check", gameId, query.InstanceId);
        return EffectPlanner.Plan(
            "content.update.check",
            input,
            null,
            true,
            effects,
            [EffectKind.Network, EffectKind.Write],
            Array.Empty<ApiDiagnostic>(),
            state);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentUpdateCheckOutcome>> CheckContentUpdateAsync(
        ContentUpdateCheckCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var gameId = RequireText(command.GameId, nameof(command.GameId));
        await EnsureModulePlacementAsync("content.update.check", gameId, ct).ConfigureAwait(false);
        var query = new ContentUpdateCheckQuery(gameId, command.InstanceId);
        EffectPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanContentUpdateCheckCoreAsync(query, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint("content.update.check", gameId, command.InstanceId);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.update.check",
            input,
            preflightState,
            preflight.PlanHash,
            command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Check content updates for {gameId}",
            "content.update.check",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanContentUpdateCheckCoreAsync(query, Snapshot(), locked)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, command.Consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var updates = Require(_deps.ContentUpdates, "content-updates");
                    var snapshot = Snapshot();
                    var rows = (await updates.ListAsync(
                            gameId, command.InstanceId, check: true, inner, refresh: true)
                        .ConfigureAwait(false))
                        .Select(Redact)
                        .ToArray();
                    _state.PublishDomain(
                        "content-updates",
                        gameId: gameId,
                        instanceId: command.InstanceId,
                        operationId: context.OperationId);
                    return OperationRunResult<ContentUpdateCheckOutcome>.Success(
                        new ContentUpdateCheckOutcome(
                            rows, snapshot.CatalogGeneration, snapshot.Revision)
                        {
                            DaemonEpoch = snapshot.DaemonEpoch,
                        });
                }, token).ConfigureAwait(false);
            },
            gameId: gameId);
    }

    /// <inheritdoc />
    public Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(
        ContentUpdatePolicyCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var gameId = RequireText(command.GameId, nameof(command.GameId));
        return GuardAsync(async token =>
        {
            EffectPlanner.RequireSingleStep(command.Consent, EffectKind.Write);
            await EnsureModulePlacementAsync("content.update.policy", gameId, token)
                .ConfigureAwait(false);
            var updates = Require(_deps.ContentUpdates, "content-updates");
            var policy = await updates.SetPolicyAsync(gameId, command.Policy, token)
                .ConfigureAwait(false);
            _state.PublishDomain("content-updates", gameId: gameId);
            return policy;
        }, ct);
    }

    /// <inheritdoc />
    public Task<EffectPlanView> PlanContentUpdateAsync(
        ContentUpdatePlanQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GuardAsync(async token =>
        {
            await EnsureModulePlacementAsync("content.update.plan", query.GameId, token)
                .ConfigureAwait(false);
            return await PlanContentUpdateCoreAsync(query, Snapshot(), token).ConfigureAwait(false);
        }, ct);
    }

    private async Task<EffectPlanView> PlanContentUpdateCoreAsync(
        ContentUpdatePlanQuery query,
        StateSnapshot state,
        CancellationToken ct)
    {
        var gameId = RequireText(query.GameId, nameof(query.GameId));
        var updates = Require(_deps.ContentUpdates, "content-updates");
        var rows = await updates.ListCachedAsync(gameId, query.InstanceId, ct)
            .ConfigureAwait(false);
        var row = rows.FirstOrDefault(item => string.Equals(
                item.GameId, gameId, StringComparison.Ordinal))
            ?? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                $"No installed game exposes managed content updates for '{gameId}'.");
        var diagnostics = new List<ApiDiagnostic>();
        if (row.Warning is { Length: > 0 } warning)
        {
            diagnostics.Add(new ApiDiagnostic(
                "content.update.warning", ApiSeverity.Warning, ApiRedaction.RedactText(warning)));
        }
        var hasCachedCheck = row.CurrentVersion is not null || row.AvailableVersion is not null;
        if (!hasCachedCheck)
        {
            diagnostics.Add(new ApiDiagnostic(
                "content.update.check-required",
                ApiSeverity.Warning,
                "No cached update check exists; run the explicit content update check before planning.",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gameId"] = gameId,
                }));
        }
        else if (!row.Available)
        {
            diagnostics.Add(new ApiDiagnostic(
                "content.update.up-to-date",
                ApiSeverity.Info,
                ApiRedaction.RedactText(row.Summary)));
        }
        var effects = new[]
        {
            new ApiEffect(EffectKind.Write, $"game:{gameId}/instance:{row.InstanceId ?? query.InstanceId ?? "default"}"),
            new ApiEffect(EffectKind.Network, $"game:{gameId}/updates"),
        };
        var input = EffectPlanner.Fingerprint(
            "content.update",
            gameId,
            query.InstanceId ?? string.Empty,
            row.CurrentVersion ?? string.Empty,
            row.AvailableVersion ?? string.Empty,
            row.Available.ToString());
        return EffectPlanner.Plan(
            "content.update",
            input,
            null,
            row.Available,
            effects,
            [EffectKind.Write, EffectKind.Network],
            diagnostics,
            state);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(
        ContentUpdateApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var gameId = RequireText(command.GameId, nameof(command.GameId));
        await EnsureModulePlacementAsync("content.update.apply", gameId, ct).ConfigureAwait(false);
        var query = new ContentUpdatePlanQuery(gameId, command.InstanceId);
        EffectPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanContentUpdateCoreAsync(query, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, command.Consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint("content.update", gameId, command.InstanceId);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "content.update",
            input,
            preflightState,
            preflight.PlanHash,
            command.Consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Apply content update for {gameId}",
            "content.update.apply",
            async (context, token) =>
            {
                await _planner.ExclusiveAsync(async locked =>
                {
                    var plan = await PlanContentUpdateCoreAsync(query, Snapshot(), locked)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, command.Consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var updates = Require(_deps.ContentUpdates, "content-updates");
                    var progress = new Progress<ContentUpdateProgress>(update =>
                        context.ReportProgress(new OperationProgress(
                            context.OperationId,
                            OperationStatus.Running,
                            update.Stage,
                            update.Stage,
                            update.Fraction ?? 0,
                            update.Done ?? 0,
                            update.Total ?? 0,
                            0,
                            0)));
                    var result = Redact(await updates.ApplyAsync(
                            gameId, command.InstanceId, confirmed: true, progress, inner)
                        .ConfigureAwait(false));
                    _state.PublishDomain(
                        "content-updates",
                        gameId: gameId,
                        instanceId: result.InstanceId,
                        operationId: context.OperationId);
                    return OperationRunResult<ContentUpdateResult>.Success(result);
                }, token).ConfigureAwait(false);
            },
            gameId: gameId);
    }

    /// <summary>Runs a policy-consented scheduled content update as a normal planned typed
    /// operation: the durable stored policy is verified unchanged under the planner lock, the plan
    /// carries the policy revision/due window in its metadata and input fingerprint, and consent is
    /// validated through <see cref="EffectPlanner.RequirePlan"/> on both preflight and re-plan. The
    /// operation never calls the raw workflow outside the ledger and is placement-gated like every
    /// other typed module operation.</summary>
    internal async Task<OperationHandle<ContentUpdateResult>> ApplyScheduledContentUpdateAsync(
        string gameId,
        string? instanceId,
        ContentUpdatePolicy policy,
        string policyRevision,
        string dueWindow,
        string idempotencyKey,
        string? moduleId = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyRevision);
        ArgumentException.ThrowIfNullOrWhiteSpace(dueWindow);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        const string kind = "scheduled.content-update";
        await EnsureModulePlacementAsync(kind, gameId, ct).ConfigureAwait(false);

        EffectPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await PlanScheduledContentUpdateCoreAsync(
                gameId,
                instanceId,
                policy,
                policyRevision,
                dueWindow,
                preflightState,
                token).ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, ScheduledPolicyConsent(preflight));
            return true;
        }, ct).ConfigureAwait(false);

        var consent = ScheduledPolicyConsent(preflight);
        var input = EffectPlanner.Fingerprint(
            kind,
            gameId,
            instanceId ?? string.Empty,
            policyRevision,
            dueWindow,
            policy.Mode,
            policy.WindowStart ?? string.Empty,
            policy.WindowEnd ?? string.Empty);
        var fingerprint = EffectPlanner.RequestFingerprint(
            kind,
            input,
            preflightState,
            preflight.PlanHash,
            consent.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Scheduled content update for {gameId}",
            kind,
            async (context, token) =>
            {
                EffectPlanView lockedPlan = null!;
                await _planner.ExclusiveAsync(async locked =>
                {
                    var updates = Require(_deps.ContentUpdates, "content-updates");
                    var currentPolicy = await updates.GetPolicyAsync(gameId, locked).ConfigureAwait(false);
                    if (!currentPolicy.Equals(policy))
                    {
                        throw new ApiException(new ApiError(
                            "content.update.policy-changed",
                            "The durable content-update policy changed before the scheduled operation ran.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["gameId"] = gameId,
                                ["policyRevision"] = policyRevision,
                                ["dueWindow"] = dueWindow,
                            }));
                    }
                    lockedPlan = await PlanScheduledContentUpdateCoreAsync(
                        gameId,
                        instanceId,
                        policy,
                        policyRevision,
                        dueWindow,
                        Snapshot(),
                        locked).ConfigureAwait(false);
                    EffectPlanner.RequirePlan(lockedPlan, ScheduledPolicyConsent(lockedPlan));
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var updates = Require(_deps.ContentUpdates, "content-updates");
                    var progress = new Progress<ContentUpdateProgress>(update =>
                        context.ReportProgress(new OperationProgress(
                            context.OperationId,
                            OperationStatus.Running,
                            update.Stage,
                            update.Stage,
                            update.Fraction ?? 0,
                            update.Done ?? 0,
                            update.Total ?? 0,
                            0,
                            0)));
                    var result = Redact(await updates.ApplyAsync(
                            gameId, instanceId, confirmed: true, progress, inner)
                        .ConfigureAwait(false));
                    _state.PublishDomain(
                        "content-updates",
                        gameId: gameId,
                        instanceId: result.InstanceId,
                        operationId: context.OperationId);
                    var diagnostics = lockedPlan.Diagnostics
                        .Concat(new[]
                        {
                            new ApiDiagnostic(
                                "content.update.scheduled-consent",
                                ApiSeverity.Info,
                                "Applied under durable stored-policy consent.",
                                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                                {
                                    ["gameId"] = gameId,
                                    ["policyRevision"] = policyRevision,
                                    ["dueWindow"] = dueWindow,
                                    ["mode"] = policy.Mode,
                                    ["planId"] = lockedPlan.PlanId,
                                    ["planHash"] = lockedPlan.PlanHash,
                                    ["consentBasis"] = "stored-policy",
                                }),
                        })
                        .ToArray();
                    return OperationRunResult<ContentUpdateResult>.Success(result, diagnostics);
                }, token).ConfigureAwait(false);
            },
            gameId: gameId,
            moduleId: moduleId);
    }

    private async Task<EffectPlanView> PlanScheduledContentUpdateCoreAsync(
        string gameId,
        string? instanceId,
        ContentUpdatePolicy policy,
        string policyRevision,
        string dueWindow,
        StateSnapshot state,
        CancellationToken ct)
    {
        var updates = Require(_deps.ContentUpdates, "content-updates");
        var rows = await updates.ListCachedAsync(gameId, instanceId, ct).ConfigureAwait(false);
        var row = rows.FirstOrDefault(item => string.Equals(
                item.GameId, gameId, StringComparison.Ordinal))
            ?? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                $"No installed game exposes managed content updates for '{gameId}'.");
        var diagnostics = new List<ApiDiagnostic>
        {
            new(
                "content.update.scheduled-policy",
                ApiSeverity.Info,
                $"Scheduled content update authorized by durable policy '{policy.Mode}' in window '{dueWindow}'.",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gameId"] = gameId,
                    ["policyRevision"] = policyRevision,
                    ["dueWindow"] = dueWindow,
                    ["mode"] = policy.Mode,
                    ["windowStart"] = policy.WindowStart ?? string.Empty,
                    ["windowEnd"] = policy.WindowEnd ?? string.Empty,
                    ["consentBasis"] = "stored-policy",
                }),
        };
        if (row.Warning is { Length: > 0 } warning)
        {
            diagnostics.Add(new ApiDiagnostic(
                "content.update.warning", ApiSeverity.Warning, ApiRedaction.RedactText(warning)));
        }
        var effects = new[]
        {
            new ApiEffect(
                EffectKind.Write,
                $"game:{gameId}/instance:{row.InstanceId ?? instanceId ?? "default"}"),
            new ApiEffect(EffectKind.Network, $"game:{gameId}/updates"),
        };
        var input = EffectPlanner.Fingerprint(
            "scheduled.content-update",
            gameId,
            instanceId ?? string.Empty,
            policyRevision,
            dueWindow,
            policy.Mode,
            policy.WindowStart ?? string.Empty,
            policy.WindowEnd ?? string.Empty);
        return EffectPlanner.Plan(
            "scheduled.content-update",
            input,
            null,
            true,
            effects,
            [EffectKind.Write, EffectKind.Network],
            diagnostics,
            state);
    }

    private static ConsentGrant ScheduledPolicyConsent(EffectPlanView plan) =>
        new(plan.PlanId, plan.PlanHash, plan.RequiredGrants);

    private static IReadOnlyList<string> RequireIds(IReadOnlyList<string>? ids)
    {
        var cleaned = (ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (cleaned.Length == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one entry id from the profile.");
        }
        return cleaned;
    }

    private async Task<(IContentGame Game, ContentProfile Profile)> ResolveContentAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct)
    {
        var games = await ListGamesForModuleOperationAsync("content.resolve", gameId, ct)
            .ConfigureAwait(false);
        var candidates = games
            .OfType<IContentGame>()
            .Where(game => string.IsNullOrWhiteSpace(gameId)
                || string.Equals(game.GameId, gameId.Trim(), StringComparison.OrdinalIgnoreCase))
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

        var statuses = games
            .Where(status => status is not null)
            .GroupBy(status => status.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var requested = string.IsNullOrWhiteSpace(instanceId) ? null : instanceId.Trim();
        var matches = new List<(IContentGame Game, ContentProfile Profile)>();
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
                    continue;
            }
            var allowActive = requested is not null
                && string.Equals(
                    requested, ContentInstanceIds.Single, StringComparison.OrdinalIgnoreCase);
            var profile = FindContentProfile(profiles, target, allowActive);
            if (profile is not null)
                matches.Add((game, profile));
        }

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                string.IsNullOrWhiteSpace(instanceId)
                    ? "No installed game resolves a default content instance; pass an instance id."
                    : $"No installed game has content for instance '{instanceId}'."),
            _ => throw new ContentCapabilityException(
                ContentErrorCodes.Ambiguous,
                $"Several games expose instance '{requested ?? "default"}'; pass a game id to choose one."),
        };
    }

    private async Task<(IContentEdit Edit, ContentProfile Profile)> ResolveEditAsync(
        string? gameId,
        string instanceId,
        Func<ContentEditView, bool> supports,
        string verb,
        CancellationToken ct)
    {
        var (game, profile) = await ResolveContentAsync(gameId, instanceId, ct).ConfigureAwait(false);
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

    private static ContentProfile? FindContentProfile(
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

    private static ContentProfile StampEdits(IContentGame game, ContentProfile profile) =>
        game is IContentEdit edit ? profile with { Edit = edit.Edits } : profile;

    private static ContentProfile StampEdits(IContentEdit edit, ContentProfile profile) =>
        profile with { Edit = edit.Edits };

    private static ContentPlanCommand PlanCommand(ContentApplyCommand command) =>
        new(command.InstanceId, command.Selections, command.GameId, command.Policy);

    private static string SelectionsFingerprint(IReadOnlyList<ContentSelection>? selections) =>
        string.Join(";", (selections ?? [])
            .Where(item => item is not null)
            .OrderBy(selection => selection.PackageId, StringComparer.Ordinal)
            .ThenBy(selection => selection.Version, StringComparer.Ordinal)
            .ThenBy(selection => selection.Enabled)
            .Select(selection => $"{selection.PackageId}@{selection.Version}:{selection.Enabled}"));

    private static async Task<ApiDiagnostic?> TryRestoreCheckpointAsync(
        IGameTargetCheckpoints checkpoints,
        string checkpointId,
        Exception original)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await checkpoints.RestoreAsync(checkpointId, timeout.Token).ConfigureAwait(false);
            return null;
        }
        catch (Exception restoreException)
        {
            return new ApiDiagnostic(
                "content.apply.checkpoint-restore-failed",
                ApiSeverity.Error,
                "The automatic checkpoint restore failed; recovery is required.",
                Details: ApiRedaction.Redact(new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["checkpointId"] = checkpointId,
                    ["restoreError"] = restoreException.Message,
                    ["cause"] = original.Message,
                }));
        }
    }

    private async Task<IContentDeployment> ResolveDeploymentAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "An instance id is required so the deployment instance is never guessed.");
        }
        var statuses = await ListGamesForModuleOperationAsync("content.deployment", gameId, ct)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            var status = statuses.FirstOrDefault(game =>
                string.Equals(game.Id, gameId, StringComparison.OrdinalIgnoreCase));
            if (status is null)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.NoGame,
                    $"No installed game matches '{gameId}'.");
            }
            if (status is not IContentDeployment deployment)
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.NoCapability,
                    $"'{gameId}' exposes no content deployment capability.");
            }
            if (!string.Equals(deployment.GameId, status.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.NoCapability,
                    $"'{gameId}' publishes a deployment under a different game id.");
            }
            return deployment;
        }
        var candidates = statuses
            .OfType<IContentDeployment>()
            .Where(deployment => !string.IsNullOrWhiteSpace(deployment.GameId))
            .OrderBy(deployment => deployment.GameId, StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                "No installed game exposes content deployment.");
        }
        if (candidates.Length == 1)
            return candidates[0];
        var matches = new List<IContentDeployment>();
        var profileCapable = false;
        foreach (var candidate in candidates)
        {
            if (candidate is not IContentGame content)
                continue;
            profileCapable = true;
            var profiles = await content.ListProfilesAsync(ct).ConfigureAwait(false) ?? [];
            if (profiles.Any(profile => profile is not null && string.Equals(
                profile.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)))
            {
                matches.Add(candidate);
            }
        }
        if (!profileCapable)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Ambiguous,
                $"Several games expose content deployment for instance '{instanceId}'; "
                + "pass a game id to choose one.");
        }
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"No installed game has content for instance '{instanceId}'."),
            _ => throw new ContentCapabilityException(
                ContentErrorCodes.Ambiguous,
                $"Several games expose instance '{instanceId}'; pass a game id to choose one."),
        };
    }

    private static void ValidateDeploymentMethod(string method)
    {
        if (method is not (ContentDeploymentMethods.Auto
            or ContentDeploymentMethods.Hardlink
            or ContentDeploymentMethods.Symlink
            or ContentDeploymentMethods.Copy))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.UnsupportedMethod,
                $"The deployment method '{method}' is not supported.");
        }
    }

    private static ContentDeploymentState Normalize(ContentDeploymentState state) => state with
    {
        Files = (state.Files ?? []).Where(file => file is not null).ToArray(),
        Conflicts = (state.Conflicts ?? []).Where(conflict => conflict is not null).ToArray(),
        Warnings = ApiRedaction.RedactLines(state.Warnings),
    };

    private static ContentDeploymentPlan Normalize(ContentDeploymentPlan plan) => plan with
    {
        Operations = (plan.Operations ?? []).Where(operation => operation is not null).ToArray(),
        Conflicts = (plan.Conflicts ?? []).Where(conflict => conflict is not null).ToArray(),
        Warnings = ApiRedaction.RedactLines(plan.Warnings),
    };

    private static ContentDeploymentResult Normalize(ContentDeploymentResult result) => result with
    {
        Warnings = ApiRedaction.RedactLines(result.Warnings),
    };

    private static ContentDeploymentIngestResult Normalize(ContentDeploymentIngestResult result) =>
        result with
        {
            Warnings = ApiRedaction.RedactLines(result.Warnings),
        };

    private static ContentPackResult Redact(ContentPackResult result) => result with
    {
        Summary = ApiRedaction.RedactText(result.Summary),
        Changes = ApiRedaction.RedactLines(result.Changes),
    };

    private static ContentUpdateResult Redact(ContentUpdateResult result) => result with
    {
        Summary = ApiRedaction.RedactText(result.Summary),
        Changes = ApiRedaction.RedactLines(result.Changes),
    };

    private static ContentUpdateStatus Redact(ContentUpdateStatus row) => row with
    {
        Summary = ApiRedaction.RedactText(row.Summary),
        Warning = row.Warning is null ? null : ApiRedaction.RedactText(row.Warning),
    };
}
