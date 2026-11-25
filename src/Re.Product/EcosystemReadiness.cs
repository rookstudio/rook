namespace Re.Product;

/// <summary>One ecosystem's first-run readiness, contributed by a game module. The core aggregates
/// these through <c>rl status</c>; it never knows which game produced a report.</summary>
public interface IEcosystemReadiness
{
    /// <summary>Stable ecosystem identity, for example <c>eco:minecraft</c>.</summary>
    string Id { get; }

    /// <summary>Human name shown in the platform status.</summary>
    string DisplayName { get; }

    /// <summary>Reads local durable state and returns what is done and what to run next.</summary>
    Task<EcosystemReadinessReport> InspectAsync(CancellationToken ct = default);
}

/// <summary>A platform-neutral readiness report: one line per setup step, with the command that
/// completes an undone step.</summary>
public sealed record EcosystemReadinessReport(
    string EcosystemId,
    string DisplayName,
    bool Ready,
    string Summary,
    IReadOnlyList<ReadinessStep> Steps,
    string? Next = null);

/// <summary>One first-run step. <see cref="Command"/> is null for an informational step.</summary>
public sealed record ReadinessStep(string Label, bool Done, string? Command);
