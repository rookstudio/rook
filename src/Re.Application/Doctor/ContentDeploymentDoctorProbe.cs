using Re.Product;

namespace Re.Application.Doctor;

/// <summary>Read-only health of every discoverable file deployment. It inspects each game's
/// instances through <see cref="IContentDeployment"/> and reports bounded, path-relative evidence:
/// missing or changed targets, unowned files and file-level conflicts. It never plans, applies or
/// recovers; the remediation points at the explicit CLI path instead.</summary>
public sealed class ContentDeploymentDoctorProbe(IGameStatusRegistry games) : IDoctorProbe
{
    private const int MaxReportedPaths = 3;

    /// <inheritdoc />
    public string Id => "content-deployment";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.ContentDeployment;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(games);
        var statuses = await games.ListAsync(ct).ConfigureAwait(false);
        var deployments = statuses.OfType<IContentDeployment>().ToArray();
        if (deployments.Length == 0)
            return [new DoctorFinding(DoctorCodes.ContentDeploymentNone, DoctorSeverity.Information)];

        var findings = new List<DoctorFinding>();
        var inspected = 0;
        foreach (var deployment in deployments)
        {
            ct.ThrowIfCancellationRequested();
            if (statuses.FirstOrDefault(status => ReferenceEquals(status, deployment)) is not
                { } status || status is not IContentGame content)
            {
                // A single-install game may expose deployment without IContentGame, but this
                // probe has no neutral way to name its instance; leaving it out is honest.
                continue;
            }

            IReadOnlyList<ContentProfile> profiles;
            try
            {
                profiles = await content.ListProfilesAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                findings.Add(Failed(deployment.GameId, null));
                continue;
            }

            if (profiles is null)
            {
                findings.Add(Failed(deployment.GameId, null));
                continue;
            }
            foreach (var profile in profiles)
            {
                if (profile is null)
                {
                    findings.Add(Failed(deployment.GameId, null));
                    continue;
                }
                ct.ThrowIfCancellationRequested();
                inspected++;
                ContentDeploymentState state;
                try
                {
                    state = await deployment
                        .InspectAsync(profile.InstanceId, deep: false, ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    findings.Add(Failed(deployment.GameId, profile.InstanceId));
                    continue;
                }

                if (state is null)
                {
                    findings.Add(Failed(deployment.GameId, profile.InstanceId));
                    continue;
                }
                AddFindings(findings, deployment.GameId, profile.InstanceId, state);
            }
        }

        if (findings.Count == 0)
        {
            return inspected == 0
                ? [new DoctorFinding(DoctorCodes.ContentDeploymentNone, DoctorSeverity.Information)]
                : [new DoctorFinding(DoctorCodes.ContentDeploymentOk, DoctorSeverity.Information)];
        }
        return findings;
    }

    private static DoctorFinding Failed(string gameId, string? instanceId) =>
        new(
            DoctorCodes.ContentDeploymentInspectFailed,
            DoctorSeverity.Warning,
            DoctorRemediations.RetryOrInspectSubsystem,
            DoctorRepairDisposition.None)
        {
            Message = "A game's file deployment could not be inspected.",
            Details = Details(gameId, instanceId),
        };

    private static void AddFindings(
        List<DoctorFinding> findings,
        string gameId,
        string instanceId,
        ContentDeploymentState state)
    {
        var files = (state.Files ?? []).Where(file => file is not null).ToArray();
        AddState(findings, gameId, instanceId, files
            .Where(file => file.State == ContentDeploymentStates.Missing)
            .Select(file => file.Target), DoctorCodes.ContentDeploymentMissing,
            DoctorSeverity.Error, DoctorRemediations.RecoverContentDeployment,
            DoctorRepairDisposition.ManagedState);
        AddState(findings, gameId, instanceId, files
            .Where(file => file.State == ContentDeploymentStates.Modified)
            .Select(file => file.Target), DoctorCodes.ContentDeploymentModified,
            DoctorSeverity.Warning, DoctorRemediations.ReviewContentDeployment,
            DoctorRepairDisposition.UserOwnedData);
        AddState(findings, gameId, instanceId, files
            .Where(file => file.State == ContentDeploymentStates.Untracked)
            .Select(file => file.Target), DoctorCodes.ContentDeploymentUntracked,
            DoctorSeverity.Information, DoctorRemediations.ReviewContentDeployment,
            DoctorRepairDisposition.UserOwnedData);
        AddState(findings, gameId, instanceId, files
            .Where(file => file.State is ContentDeploymentStates.Unhashed
                or ContentDeploymentStates.Conflict)
            .Select(file => file.Target), DoctorCodes.ContentDeploymentUnverified,
            DoctorSeverity.Warning, DoctorRemediations.RecoverContentDeployment,
            DoctorRepairDisposition.None);

        var conflicts = (state.Conflicts ?? [])
            .Where(conflict => conflict is not null && conflict.Target is not null)
            .Take(8)
            .ToArray();
        foreach (var conflict in conflicts)
        {
            var details = Details(gameId, instanceId);
            details["target"] = Target(conflict.Target);
            details["kind"] = conflict.Kind;
            var entryIds = conflict.EntryIds ?? [];
            if (entryIds.Count > 0)
                details["entries"] = string.Join(',', entryIds.Take(8));
            if (!string.IsNullOrWhiteSpace(conflict.WinnerEntryId))
                details["winner"] = conflict.WinnerEntryId!;
            findings.Add(new DoctorFinding(
                DoctorCodes.ContentDeploymentConflict,
                DoctorSeverity.Error,
                DoctorRemediations.ReviewContentDeployment,
                DoctorRepairDisposition.None)
            {
                Message = $"File conflict '{conflict.Kind}' on '{Target(conflict.Target)}'.",
                Details = details,
            });
        }
    }

    private static void AddState(
        List<DoctorFinding> findings,
        string gameId,
        string instanceId,
        IEnumerable<ContentFileTarget> targets,
        string code,
        DoctorSeverity severity,
        string remediation,
        DoctorRepairDisposition disposition)
    {
        var ordered = targets
            .Where(target => target is not null)
            .OrderBy(target => target.RootId, StringComparer.Ordinal)
            .ThenBy(target => target.RelativePath, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length == 0)
            return;

        var details = Details(gameId, instanceId);
        details["count"] = ordered.Length.ToString();
        details["first"] = Target(ordered[0]);
        if (ordered.Length > 1)
        {
            details["paths"] = string.Join(
                ',', ordered.Take(MaxReportedPaths).Select(Target));
        }
        findings.Add(new DoctorFinding(code, severity, remediation, disposition)
        {
            Message = $"{ordered.Length} file(s) need attention; first is '{Target(ordered[0])}'.",
            Details = details,
        });
    }

    private static Dictionary<string, string> Details(string gameId, string? instanceId)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = gameId };
        if (!string.IsNullOrWhiteSpace(instanceId))
            details["instance"] = instanceId;
        return details;
    }

    private static string Target(ContentFileTarget target) =>
        target.RootId + "/" + target.RelativePath;
}
