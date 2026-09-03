using Re.Abi;

namespace Re.Host;

/// <summary>One candidate in a conflict the broker could not settle itself.</summary>
/// <param name="Source">The plugin that contributed it.</param>
/// <param name="Description">What the contribution says it is, or null — the only words the
/// channel has to show a person.</param>
public sealed record ConflictCandidate(PluginId Source, string? Description);

/// <summary>The demand channel for <see cref="OnConflict.AskUser"/>: what the broker uses to ask
/// a person which candidate wins a single-slot point. The broker authors the question — the point,
/// the candidates, nothing else — and the channel answers; a surface cannot widen the question
/// into "which plugin should be trusted", and a plugin cannot answer it at all.
///
/// <para>Supplied by the composition root. Without one, AskUser degrades to
/// <see cref="OnConflict.Fail"/> exactly as before: a headless run must never block on a question
/// nobody can hear.</para></summary>
public interface IConflictDemand
{
    /// <summary>Asks which candidate should be honored.</summary>
    /// <param name="point">The single-slot point in conflict.</param>
    /// <param name="candidates">Every candidate, in the point's declared order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The chosen candidate's source, or null when the question went unanswered — which
    /// the broker treats as no answer, not as a default.</returns>
    Task<PluginId?> ChooseAsync(
        ExtensionPointId point, IReadOnlyList<ConflictCandidate> candidates, CancellationToken ct);
}
