namespace Re.Application.Launching;

/// <summary>The launch boundary consumed by modules and surfaces. Host composition owns the
/// implementation; a sandboxed module receives a host-call proxy implementing this contract so
/// process start, consent and supervision always stay in the host process.</summary>
public interface ILaunchWorkflow
{
    /// <summary>Describes and optionally starts one subject.</summary>
    Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        CancellationToken ct = default);

    /// <summary>Starts one subject with provider-owned material projected to a launch-only
    /// secret.</summary>
    Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        LaunchSecretMaterial secret,
        CancellationToken ct = default);

    /// <summary>Starts one subject with several provider-owned materials.</summary>
    Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        IReadOnlyList<LaunchSecretMaterial> materials,
        CancellationToken ct = default);
}
