using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Kernel;

namespace Re.Sandbox.Guest;

/// <summary>Guest proxy for the host launch workflow. Process start, consent, journaling and
/// supervision always stay in the host process; the guest only supplies typed launch requests.
/// Provider-owned secret materials are not serializable and remain unavailable until a host-owned
/// material handle protocol exists.</summary>
internal sealed class GuestLaunchWorkflow(GuestHostCaller caller) : ILaunchWorkflow
{
    private readonly GuestHostCaller _caller =
        caller ?? throw new ArgumentNullException(nameof(caller));

    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        CancellationToken ct = default) =>
        LaunchAsync(input, [], ct);

    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        LaunchSecretMaterial secret,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Task.FromException<ApplicationLaunchResult>(
            SecretMaterialsUnavailable());
    }

    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        IReadOnlyList<LaunchSecretMaterial> materials,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(materials);
        if (materials.Count > 0)
            return Task.FromException<ApplicationLaunchResult>(SecretMaterialsUnavailable());
        ValidateRequest(input);
        return _caller.CallStrictValueAsync<ApplicationLaunchResult>(
                "launch.workflow.launch",
                null,
                new { request = input },
                ct)
            .AsTask();
    }

    internal static void ValidateRequest(ApplicationLaunchRequest input)
    {
        if (input.Target is null)
            throw new ArgumentException("Launch target is required.", nameof(input));
        var subject = input.Target.Subject;
        if (string.IsNullOrWhiteSpace(subject)
            || subject.Length > 512
            || GuestJson.HasControl(subject))
        {
            throw new ArgumentException("Launch target subject is invalid.", nameof(input));
        }
        if (input.Target.Kind is { } kind
            && (string.IsNullOrWhiteSpace(kind)
                || kind.Length > 256
                || GuestJson.HasControl(kind)))
        {
            throw new ArgumentException("Launch target kind is invalid.", nameof(input));
        }
        if (input.Executable is { } executable
            && (executable.Length > 4096 || GuestJson.HasControl(executable)))
        {
            throw new ArgumentException("Launch executable is invalid.", nameof(input));
        }
        if (input.ServerAddress is { } server
            && (server.Length > 512 || GuestJson.HasControl(server)))
        {
            throw new ArgumentException("Launch server address is invalid.", nameof(input));
        }
        if (input.Arguments is { } arguments)
        {
            if (arguments.Count > 256)
                throw new ArgumentException("Too many launch arguments.", nameof(input));
            foreach (var argument in arguments)
            {
                if (argument is null
                    || argument.Length > 4096
                    || GuestJson.HasControl(argument))
                {
                    throw new ArgumentException("A launch argument is invalid.", nameof(input));
                }
            }
        }
    }

    private static NotSupportedException SecretMaterialsUnavailable() =>
        new("Launch secret materials require a host-owned material handle and cannot be sent by a guest module.");
}

/// <summary>Guest proxy for the host account-bound launch workflow. The guest supplies only the
/// bounded account id, capability, parameters and material-name to placeholder map; the host
/// authorizes the account and capability, acquires the material host-side, launches, disposes the
/// lease and returns only explicitly non-secret visible facts.</summary>
internal sealed class GuestAccountLaunchWorkflow(GuestHostCaller caller) : IAccountLaunchWorkflow
{
    private readonly GuestHostCaller _caller =
        caller ?? throw new ArgumentNullException(nameof(caller));

    public Task<AccountLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        AccountLaunchMaterialRequest materials,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(materials);
        GuestLaunchWorkflow.ValidateRequest(input);
        AccountLaunchMaterials.ValidateRequest(materials);
        return _caller.CallStrictValueAsync<AccountLaunchResult>(
                "launch.workflow.account-launch",
                null,
                new { request = input, materials },
                ct)
            .AsTask();
    }
}

/// <summary>Guest proxy for the host reconciliation workflow. Kernel journaling and filesystem
/// effects stay in the host process; the guest supplies typed targets and requests.</summary>
internal sealed class GuestReconciliationWorkflow(GuestHostCaller caller) : IReconciliationWorkflow
{
    private readonly GuestHostCaller _caller =
        caller ?? throw new ArgumentNullException(nameof(caller));

    public Task<ReconciliationPlan> PlanAsync(
        ReconciliationTarget target,
        CancellationToken ct = default)
    {
        ValidateTarget(target, nameof(target));
        return _caller.CallValueAsync<ReconciliationPlan>(
                "reconciliation.plan",
                null,
                new { target },
                ct)
            .AsTask();
    }

    public Task<ReconciliationApplyResult> InstallAsync(
        ReconciliationApplyRequest request,
        CancellationToken ct = default,
        IProgress<ReconcileProgress>? progress = null)
    {
        ValidateApplyRequest(request);
        return _caller.CallValueAsync<ReconciliationApplyResult>(
                "reconciliation.install",
                null,
                new { request },
                ct)
            .AsTask();
    }

    public Task<ReconciliationApplyResult> RepairAsync(
        ReconciliationApplyRequest request,
        CancellationToken ct = default,
        IProgress<ReconcileProgress>? progress = null)
    {
        ValidateApplyRequest(request);
        return _caller.CallValueAsync<ReconciliationApplyResult>(
                "reconciliation.repair",
                null,
                new { request },
                ct)
            .AsTask();
    }

    public Task<ReconciliationApplyResult> StageOverridesAsync(
        ReconciliationTarget target,
        string archivePath,
        IReadOnlyList<Re.Vocab.Core.PlannedStep> steps,
        CancellationToken ct = default)
    {
        ValidateTarget(target, nameof(target));
        if (string.IsNullOrWhiteSpace(archivePath)
            || archivePath.Length > 4096
            || GuestJson.HasControl(archivePath))
        {
            throw new ArgumentException("Archive path is invalid.", nameof(archivePath));
        }
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count > 64)
            throw new ArgumentException("Too many reconciliation steps.", nameof(steps));
        return _caller.CallValueAsync<ReconciliationApplyResult>(
                "reconciliation.stage-overrides",
                null,
                new { target, archivePath, steps },
                ct)
            .AsTask();
    }

    public Task<ReconciliationInspection> InspectAsync(
        ReconciliationTarget target,
        CancellationToken ct = default)
    {
        ValidateTarget(target, nameof(target));
        return _caller.CallValueAsync<ReconciliationInspection>(
                "reconciliation.inspect",
                null,
                new { target },
                ct)
            .AsTask();
    }

    private static void ValidateApplyRequest(ReconciliationApplyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateTarget(request.Target, nameof(request));
        ArgumentNullException.ThrowIfNull(request.Sources);
        ArgumentNullException.ThrowIfNull(request.ApprovedIrreversibleStages);
        if (request.Sources.Prefixes is null)
            throw new ArgumentException("Reconciliation source consent is incomplete.", nameof(request));
        if (request.Sources.Prefixes.Count > 64)
            throw new ArgumentException("Too many reconciliation source prefixes.", nameof(request));
        if (request.ApprovedIrreversibleStages.Count > 64)
            throw new ArgumentException("Too many approved reconciliation stages.", nameof(request));
    }

    private static void ValidateTarget(ReconciliationTarget target, string parameter)
    {
        ArgumentNullException.ThrowIfNull(target, parameter);
        if (string.IsNullOrWhiteSpace(target.Subject)
            || target.Subject.Length > 512
            || GuestJson.HasControl(target.Subject))
        {
            throw new ArgumentException("Reconciliation target subject is invalid.", parameter);
        }
        if (target.Kind is { } kind
            && (string.IsNullOrWhiteSpace(kind)
                || kind.Length > 256
                || GuestJson.HasControl(kind)))
        {
            throw new ArgumentException("Reconciliation target kind is invalid.", parameter);
        }
    }
}
