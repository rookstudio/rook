using Re.Abi;
using Re.Host;

namespace Re.Cli;

/// <summary>Answers an <see cref="OnConflict.AskUser"/> single-slot question through the active
/// prompt surface. A non-interactive run answers nothing; the broker then yields no candidate
/// instead of choosing for the person.</summary>
public sealed class PromptConflictDemand(IPrompt prompt) : IConflictDemand
{
    /// <inheritdoc />
    public async Task<PluginId?> ChooseAsync(
        ExtensionPointId point,
        IReadOnlyList<ConflictCandidate> candidates,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (!prompt.IsInteractive || candidates.Count == 0)
            return null;

        var options = candidates
            .Select(candidate => string.IsNullOrWhiteSpace(candidate.Description)
                ? candidate.Source.Value
                : $"{candidate.Source.Value} — {candidate.Description}")
            .ToArray();
        var index = await prompt.SelectAsync(
            $"Choose one for {point.Value}", options, ct).ConfigureAwait(false);
        return index is { } chosen && chosen >= 0 && chosen < candidates.Count
            ? candidates[chosen].Source
            : null;
    }
}
