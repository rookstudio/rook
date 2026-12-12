namespace Re.Product;

/// <summary>One version a game can install or move to. <see cref="Installed"/> marks the version the
/// install holds now; <see cref="Notes"/> carries bounded display facts such as "requires a signed-in
/// downloader". A game that can only offer its current build returns an empty list, never a fake
/// row.</summary>
public sealed record GameVersionInfo(
    string Version,
    string? Channel = null,
    string? Label = null,
    bool Installed = false,
    long? SizeBytes = null,
    string? Source = null)
{
    /// <summary>Bounded notes a surface shows next to the row.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>One game's selectable versions. It is separate from <see cref="IGameUpdate"/> because
/// "which versions exist" and "is this install current" are different questions: a game may offer
/// every historical build (a sandbox game) and still never require one, or offer exactly one build
/// and require it.</summary>
public interface IGameVersions
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Lists the versions this game can install, newest first when the source has an order.
    /// A null instance asks for the default one. The call must not mutate durable state.</summary>
    Task<IReadOnlyList<GameVersionInfo>> ListAsync(
        string? instanceId,
        CancellationToken ct = default);
}

/// <summary>The verdict of the composed launch gate: the content policy warning and the mandatory
/// install check in one answer, so a game's play path asks the platform once and never composes the
/// rules itself.</summary>
public sealed record LaunchGateDecision(
    bool Allowed,
    string? BlockingReason = null,
    string? Next = null)
{
    /// <summary>Non-blocking notes from either gate. Empty when both were silent.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The platform seam every game's play path calls. It runs the content-update policy (never
/// blocking), recovers an interrupted file deployment, and checks the mandatory install gate
/// (blocking only on a mandatory stale client or an unrecoverable deployment journal), returning one
/// verdict. A game that adds its own launch rule does it inside this decision, not around it.</summary>
public interface IGameLaunchGate
{
    /// <summary>Composes the gates for one game/instance. An update-policy adapter failure is a
    /// warning; an unrecoverable content deployment journal blocks because the instance is half
    /// committed.</summary>
    Task<LaunchGateDecision> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default);
}

/// <summary>The durable keys of the game-install update surface.</summary>
public static class GameUpdateSettingKeys
{
    /// <summary>When true, a mandatory install update whose check failed blocks the launch instead
    /// of warning. Default false: an unreachable update source must not strand a player.</summary>
    public const string Strict = "game-updates.strict";
}

/// <summary>The narrow settings seam the game-update workflow reads. It mirrors the content
/// settings seam so the host adapter serves both.</summary>
public interface IGameUpdatePolicySettings
{
    /// <summary>Reads one effective setting value.</summary>
    Task<string> ReadAsync(string key, CancellationToken ct = default);

    /// <summary>Writes one setting value after the host's normal validation.</summary>
    Task WriteAsync(string key, string value, CancellationToken ct = default);
}
