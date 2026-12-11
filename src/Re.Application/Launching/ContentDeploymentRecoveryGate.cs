using Re.Product;

namespace Re.Application.Launching;

/// <summary>Recovers an interrupted file deployment before a game starts. It is not a launch
/// policy: it never applies desired content, never purges and never reads a plan. A recovered run
/// is reported as a warning; a journal the engine cannot recover blocks the launch because the
/// instance is half committed.</summary>
public sealed class ContentDeploymentRecoveryGate(IGameStatusRegistry games) : IGameLaunchGate
{
    /// <inheritdoc />
    public async Task<LaunchGateDecision> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        if (string.IsNullOrWhiteSpace(instanceId))
            return new LaunchGateDecision(true);

        var statuses = await games.ListAsync(ct).ConfigureAwait(false);
        var status = statuses.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, gameId, StringComparison.OrdinalIgnoreCase));
        if (status is not IContentDeployment deployment)
            return new LaunchGateDecision(true);

        try
        {
            var recovery = await deployment.RecoverAsync(instanceId, ct).ConfigureAwait(false);
            if (!recovery.Recovered)
                return new LaunchGateDecision(true);
            var action = recovery.Outcome == ContentDeploymentRecoveryOutcomes.Committed
                ? "completed"
                : "rolled back";
            return new LaunchGateDecision(true)
            {
                Warnings =
                [
                    $"The interrupted content deployment '{recovery.OperationId}' was {action} "
                    + "before launch.",
                ],
            };
        }
        catch (ContentCapabilityException exception)
        {
            return new LaunchGateDecision(
                false,
                $"The interrupted content deployment could not be recovered: {exception.Message}",
                "rl content status --instance " + instanceId);
        }
    }
}
