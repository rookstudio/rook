using Re.Product;

namespace Re.Application.Launching;

/// <summary>Composes the two launch rules the platform owns into one verdict: the content-update
/// policy (warns, never blocks) and the mandatory install check (blocks only on a mandatory stale
/// client). Every game's play path calls this instead of re-deriving the rules, so a new game cannot
/// forget one of them and two games cannot disagree about what "may launch" means.</summary>
public sealed class LauncherLaunchGate(
    IContentUpdateGate? content = null,
    IGameUpdateGate? install = null,
    IGameLaunchGate? deploymentRecovery = null) : IGameLaunchGate
{
    private readonly IContentUpdateGate? _content = content;
    private readonly IGameUpdateGate? _install = install;
    private readonly IGameLaunchGate? _deploymentRecovery = deploymentRecovery;

    /// <inheritdoc />
    public async Task<LaunchGateDecision> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var warnings = new List<string>();

        if (_deploymentRecovery is not null)
        {
            var recovered = await _deploymentRecovery
                .PrepareLaunchAsync(gameId, instanceId, ct)
                .ConfigureAwait(false);
            if (!recovered.Allowed)
            {
                return recovered with
                {
                    Warnings = [.. warnings, .. recovered.Warnings],
                };
            }
            warnings.AddRange(recovered.Warnings);
        }

        if (_content is not null)
        {
            var contentGate = await _content
                .PrepareLaunchAsync(gameId, instanceId, ct)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(contentGate.Warning))
                warnings.Add(contentGate.Warning);
        }

        if (_install is not null)
        {
            var installGate = await _install
                .PrepareLaunchAsync(gameId, instanceId, ct)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(installGate.Warning))
                warnings.Add(installGate.Warning);
            if (!installGate.Satisfied)
            {
                return new LaunchGateDecision(
                    false,
                    installGate.BlockingReason
                        ?? $"{gameId} requires a different client version.",
                    installGate.Next)
                {
                    Warnings = warnings,
                };
            }
        }

        return new LaunchGateDecision(true) { Warnings = warnings };
    }
}
