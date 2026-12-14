using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Deployment use cases over <see cref="IContentDeployment"/>. They discover the
/// capability on the same contribution as <see cref="IGameStatus"/>, never require an
/// <see cref="IContentGame"/> profile, and keep consent in the CLI before any game call.</summary>
internal sealed partial class ContentOperationsAdapter
{
    private async Task<ProductCommandResult> StatusAsync(
        ContentStatusInput input,
        CancellationToken ct)
    {
        var deployment = await ResolveDeploymentAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var state = Normalize(await deployment.InspectAsync(input.Instance!, deep: false, ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment state."));
        return DeploymentStateResult(state);
    }

    private async Task<ProductCommandResult> DiffAsync(
        ContentDiffInput input,
        CancellationToken ct)
    {
        ValidateDeploymentMethod(input.Method);
        var deployment = await ResolveDeploymentAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var plan = Normalize(await deployment.PlanAsync(input.Instance!, input.Method, ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment plan."));
        return DeploymentPlanResult(plan);
    }

    private async Task<ProductCommandResult> ConflictsAsync(
        ContentConflictsInput input,
        CancellationToken ct)
    {
        ValidateDeploymentMethod(input.Method);
        var deployment = await ResolveDeploymentAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var plan = Normalize(await deployment.PlanAsync(input.Instance!, input.Method, ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment plan."));
        var state = Normalize(await deployment.InspectAsync(input.Instance!, deep: false, ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment state."));
        return DeploymentPlanResult(MergeConflicts(plan, state));
    }

    private static ContentDeploymentPlan MergeConflicts(
        ContentDeploymentPlan plan,
        ContentDeploymentState state)
    {
        if (state.Conflicts.Count == 0)
            return plan;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<ContentFileConflict>(plan.Conflicts.Count + state.Conflicts.Count);
        foreach (var conflict in plan.Conflicts.Concat(state.Conflicts)
                     .Where(conflict => conflict is not null))
        {
            var key = string.Join('\0',
            [
                conflict.Target.RootId,
                conflict.Target.RelativePath,
                conflict.Kind,
                string.Join(',', conflict.EntryIds.OrderBy(id => id, StringComparer.Ordinal)),
            ]);
            if (seen.Add(key))
                merged.Add(conflict);
        }

        var ordered = merged
            .OrderBy(conflict => conflict.Target.RootId, StringComparer.Ordinal)
            .ThenBy(conflict => conflict.Target.RelativePath, StringComparer.Ordinal)
            .ThenBy(conflict => conflict.Kind, StringComparer.Ordinal)
            .ToArray();
        return plan with
        {
            CanApply = ordered.Length == 0 && plan.CanApply,
            Conflicts = ordered,
            Warnings = plan.Warnings.Concat(state.Warnings)
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
        };
    }

    private async Task<ProductCommandResult> DeployAsync(
        ContentDeployInput input,
        CancellationToken ct)
    {
        RequireYes(input.Yes, "Deploying content writes the instance; re-run with --yes.");
        ValidateDeploymentMethod(input.Method);
        if (string.IsNullOrWhiteSpace(input.PlanHash))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "Pass --plan-hash from `content diff` so the deploy is pinned to the approved plan.");
        }
        var deployment = await ResolveDeploymentAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var result = Normalize(await deployment.ApplyAsync(
                new ContentDeploymentRequest(
                    input.Instance!,
                    Confirmed: true,
                    Method: input.Method,
                    ExpectedPlanHash: input.PlanHash),
                progress: _applyProgress,
                ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment result."));
        return DeploymentResult(result);
    }

    private async Task<ProductCommandResult> IngestAsync(
        ContentIngestInput input,
        CancellationToken ct)
    {
        RequireYes(input.Yes, "Adopting external files writes the ownership record; re-run with --yes.");
        if (!input.AllModified && !input.AllUntracked)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "Pass --all-modified, --all-untracked, or both; no target is guessed.");
        }
        var deployment = await ResolveDeploymentAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        if (deployment is not IContentDeploymentIngest ingest)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' exposes no external-change adoption capability.");
        }
        if (!string.Equals(ingest.GameId, deployment.GameId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' publishes adoption under a different game id.");
        }

        var state = Normalize(await deployment.InspectAsync(input.Instance!, deep: false, ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment state."));
        var selected = state.Files
            .Where(file => (input.AllModified
                    && file.State == ContentDeploymentStates.Modified)
                || (input.AllUntracked
                    && file.State == ContentDeploymentStates.Untracked
                    && file.EntryId is null))
            .OrderBy(file => file.Target.RootId, StringComparer.Ordinal)
            .ThenBy(file => file.Target.RelativePath, StringComparer.Ordinal)
            .ToArray();
        if (selected.Length == 0)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "No modified or untracked targets match the requested adoption.");
        }

        var result = Normalize(await ingest.IngestAsync(
                new ContentDeploymentIngestRequest(
                    input.Instance!,
                    Confirmed: true,
                    selected.Select(file => new ContentDeploymentIngestTarget(
                        file.Target,
                        file.State == ContentDeploymentStates.Modified ? file.EntryId : null))
                        .ToArray()),
                ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{ingest.GameId}' returned no adoption result."));
        return IngestResult(result);
    }

    private async Task<ProductCommandResult> VerifyAsync(
        ContentVerifyInput input,
        CancellationToken ct)
    {
        var deployment = await ResolveDeploymentAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var state = Normalize(await deployment.InspectAsync(input.Instance!, deep: true, ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment state."));
        return DeploymentVerificationResult(state);
    }

    private async Task<ProductCommandResult> PurgeAsync(
        ContentPurgeInput input,
        CancellationToken ct)
    {
        RequireYes(input.Yes, "Purging content removes deployed files; re-run with --yes.");
        var deployment = await ResolveDeploymentAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var result = Normalize(await deployment.PurgeAsync(
                new ContentDeploymentPurgeRequest(
                    input.Instance!,
                    Confirmed: true,
                    Force: input.Force),
                progress: _applyProgress,
                ct)
            .ConfigureAwait(false)
            ?? throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.NoCapability,
                $"'{deployment.GameId}' returned no deployment result."));
        return DeploymentResult(result);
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
                "Pass --instance so the deployment instance is never guessed.");
        }

        var statuses = await games.ListAsync(ct).ConfigureAwait(false);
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

        // Two games may expose the same instance id. Use their own profiles only to choose; the
        // deployment still validates the id and owns the file set.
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
                + "pass --game to choose one.");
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

    private static ContentDeploymentState Normalize(ContentDeploymentState state) =>
        state with
        {
            Files = (state.Files ?? []).Where(file => file is not null).ToArray(),
            Conflicts = (state.Conflicts ?? []).Where(conflict => conflict is not null).ToArray(),
            Warnings = (state.Warnings ?? []).Where(warning => !string.IsNullOrWhiteSpace(warning)).ToArray(),
        };

    private static ContentDeploymentPlan Normalize(ContentDeploymentPlan plan) =>
        plan with
        {
            Operations = (plan.Operations ?? []).Where(operation => operation is not null).ToArray(),
            Conflicts = (plan.Conflicts ?? []).Where(conflict => conflict is not null).ToArray(),
            Warnings = (plan.Warnings ?? []).Where(warning => !string.IsNullOrWhiteSpace(warning)).ToArray(),
        };

    private static ContentDeploymentResult Normalize(ContentDeploymentResult result) =>
        result with
        {
            Warnings = (result.Warnings ?? []).Where(warning => !string.IsNullOrWhiteSpace(warning)).ToArray(),
        };

    private static ContentDeploymentIngestResult Normalize(ContentDeploymentIngestResult result) =>
        result with
        {
            Warnings = (result.Warnings ?? []).Where(warning => !string.IsNullOrWhiteSpace(warning)).ToArray(),
        };

    private static void RequireYes(bool yes, string message)
    {
        if (!yes)
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ConsentRequired, message);
    }

    private static ProductCommandResult DeploymentStateResult(ContentDeploymentState state)
    {
        var tracked = state.Files.Where(file => file.EntryId is not null).ToArray();
        var fields = new List<ResultField>
        {
            new("Instance", state.InstanceId),
            new("Revision", state.Revision ?? "none"),
            new("Method", state.Method ?? "none"),
            new("Tracked", tracked.Length.ToString()),
            new("Untracked", (state.Files.Count - tracked.Length).ToString()),
            new("Conflicts", state.Conflicts.Count.ToString()),
        };
        fields.AddRange(state.Warnings.Select(warning => new ResultField("Warning", warning)));
        var rows = state.Files.Select(file => new[]
        {
            ProductPresentation.Cell($"{file.Target.RootId}/{file.Target.RelativePath}",
                Emphasis.Muted),
            ProductPresentation.Cell(file.State, Emphasis.Accent),
            ProductPresentation.Cell(file.EntryId),
            ProductPresentation.Cell(file.Detail),
        });
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                $"Deployment state for {state.InstanceId}",
                ["Target", "State", "Entry", "Detail"],
                rows),
            state);
    }

    private static ProductCommandResult DeploymentPlanResult(ContentDeploymentPlan plan)
    {
        var fields = new List<ResultField>
        {
            new("Instance", plan.InstanceId),
            new("Plan hash", plan.PlanHash),
            new("Method", plan.Method),
            new("Can apply", plan.CanApply ? "yes" : "no"),
            new("Operations", plan.Operations.Count.ToString()),
            new("Conflicts", plan.Conflicts.Count.ToString()),
        };
        fields.AddRange(plan.Conflicts.Select(conflict =>
            new ResultField("Conflict", $"{conflict.Kind}: {conflict.Message}")));
        fields.AddRange(plan.Warnings.Select(warning => new ResultField("Warning", warning)));
        var rows = plan.Operations.Select(operation => new[]
        {
            ProductPresentation.Cell(operation.Kind, Emphasis.Accent),
            ProductPresentation.Cell($"{operation.Target.RootId}/{operation.Target.RelativePath}",
                Emphasis.Muted),
            ProductPresentation.Cell(operation.EntryId),
            ProductPresentation.Cell(operation.Reason),
        });
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                $"Deployment plan for {plan.InstanceId}",
                ["Operation", "Target", "Entry", "Reason"],
                rows),
            plan);
    }

    private static ProductCommandResult IngestResult(ContentDeploymentIngestResult result)
    {
        var fields = new List<ResultField>
        {
            new("Applied", result.Applied ? "yes" : "no"),
            new("Operation", result.OperationId),
            new("Revision", result.Revision ?? "none"),
            new("Adopted", result.Adopted.ToString()),
            new("Missing", result.Missing.ToString()),
        };
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "External adoption result",
                ["Effect", "Count"],
                [
                    [
                        ProductPresentation.Cell("Adopted", Emphasis.Accent),
                        ProductPresentation.Cell(result.Adopted.ToString()),
                    ],
                    [
                        ProductPresentation.Cell("Missing", Emphasis.Accent),
                        ProductPresentation.Cell(result.Missing.ToString()),
                    ],
                ]),
            result);
    }

    private static ProductCommandResult DeploymentResult(ContentDeploymentResult result)
    {
        var fields = new List<ResultField>
        {
            new("Applied", result.Applied ? "yes" : "no"),
            new("Operation", result.OperationId),
            new("Revision", result.Revision ?? "none"),
            new("Linked", result.Linked.ToString()),
            new("Backed up", result.BackedUp.ToString()),
            new("Removed", result.Removed.ToString()),
        };
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Deployment result",
                ["Effect", "Count"],
                [
                    [
                        ProductPresentation.Cell("Linked or written", Emphasis.Accent),
                        ProductPresentation.Cell(result.Linked.ToString()),
                    ],
                    [
                        ProductPresentation.Cell("Backed up", Emphasis.Accent),
                        ProductPresentation.Cell(result.BackedUp.ToString()),
                    ],
                    [
                        ProductPresentation.Cell("Removed", Emphasis.Accent),
                        ProductPresentation.Cell(result.Removed.ToString()),
                    ],
                ]),
            result);
    }

    private static ProductCommandResult DeploymentVerificationResult(ContentDeploymentState state)
    {
        var tracked = state.Files.Where(file => file.EntryId is not null).ToArray();
        var findings = tracked
            .Where(file => file.State is ContentDeploymentStates.Missing
                or ContentDeploymentStates.Modified
                or ContentDeploymentStates.Conflict
                or ContentDeploymentStates.Unhashed)
            .ToArray();
        var ok = findings.Length == 0 && state.Conflicts.Count == 0;
        var verification = new LauncherContentDeploymentVerification(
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
        var fields = new List<ResultField>
        {
            new("Instance", verification.InstanceId),
            new("Ok", verification.Ok ? "yes" : "no"),
            new("Revision", verification.Revision ?? "none"),
            new("Tracked", verification.Tracked.ToString()),
            new("Deployed", verification.Deployed.ToString()),
            new("Modified", verification.Modified.ToString()),
            new("Missing", verification.Missing.ToString()),
            new("Unverified", verification.Unverified.ToString()),
            new("Conflicts", verification.Conflicts.Count.ToString()),
        };
        fields.AddRange(verification.Findings.Select(finding => new ResultField(
            $"{finding.State}: {finding.Target.RootId}/{finding.Target.RelativePath}",
            finding.Detail ?? finding.EntryId ?? string.Empty)));
        fields.AddRange(verification.Conflicts.Select(conflict =>
            new ResultField("Conflict", $"{conflict.Kind}: {conflict.Message}")));
        fields.AddRange(verification.Warnings.Select(warning => new ResultField("Warning", warning)));
        var rows = verification.Findings.Select(finding => new[]
        {
            ProductPresentation.Cell(
                $"{finding.Target.RootId}/{finding.Target.RelativePath}", Emphasis.Muted),
            ProductPresentation.Cell(finding.State, Emphasis.Accent),
            ProductPresentation.Cell(finding.EntryId),
            ProductPresentation.Cell(finding.Detail),
        });
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                verification.Ok
                    ? $"Deployment verified for {verification.InstanceId}"
                    : $"Deployment drift for {verification.InstanceId}",
                ["Target", "State", "Entry", "Detail"],
                rows),
            verification);
    }
}
