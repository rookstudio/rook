using Re.Abi;

namespace Re.Host;

/// <summary>One candidate in a conflict the broker could not settle itself.</summary>
/// <param name="Source">The plugin that contributed it.</param>
/// <param name="Description">The contribution's self-description, or null.</param>
public sealed record ConflictCandidate(PluginId Source, string? Description);

/// <summary>The demand channel for <see cref="OnConflict.AskUser"/>: the broker asks which candidate
/// wins a single-slot point. Only the broker authors the question; surfaces cannot widen it and plugins
/// cannot answer it. Supplied by the composition root — absent, AskUser degrades to
/// <see cref="OnConflict.Fail"/> so a headless run never blocks.</summary>
public interface IConflictDemand
{
    /// <summary>Asks which candidate should be honored.</summary>
    /// <param name="point">The single-slot point in conflict.</param>
    /// <param name="candidates">Every candidate, in the point's declared order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The chosen candidate's source, or null when unanswered — treated as no answer, not a default.</returns>
    Task<PluginId?> ChooseAsync(
        ExtensionPointId point, IReadOnlyList<ConflictCandidate> candidates, CancellationToken ct);
}
