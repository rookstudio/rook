using Re.Vocab.Core;

namespace Re.Product;

/// <summary>One ecosystem's first-run readiness, contributed by a game module. The core aggregates
/// these through <c>rl status</c>; it never knows which game produced a report.</summary>
public interface IEcosystemReadiness
{
    /// <summary>Stable ecosystem identity, for example <c>eco:example</c>.</summary>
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
    string? Next = null)
{
    /// <summary>What this ecosystem contributes to a game surface; the overview carries it to the
    /// GUI so an empty list never means "no instances" and a missing account is not implied.</summary>
    public LauncherGameCapabilities Capabilities { get; init; } = new();

    /// <summary>A stable install state, or <see cref="LauncherGameInstallState.Unknown"/>.</summary>
    public string InstallState { get; init; } = LauncherGameInstallState.Unknown;

    /// <summary>Short evidence for the install state, safe to show.</summary>
    public string? InstallDetail { get; init; }

    /// <summary>Structured local evidence for the state, or null when the module has none.</summary>
    public LauncherGameInstallEvidence? InstallEvidence { get; init; }

    /// <summary>The ecosystem's own local image, when it has one.</summary>
    public ImageRef? Image { get; init; }
}

/// <summary>One first-run step. <see cref="Command"/> is null for an informational step.</summary>
public sealed record ReadinessStep(string Label, bool Done, string? Command);
