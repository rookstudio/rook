using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Surface;

/// <summary>Renders the command surface. A strategy seam: replacement implementations are free — a
/// terminal renderer, a JSON renderer, a future GUI — and a single <see cref="CliApp"/> chooses
/// which one to drive per invocation (<c>--json</c> switches to the JSON strategy). Renderers
/// must not leak domain data; redaction rules run outside the renderer, before these calls.</summary>
public interface ISurfaceRenderer
{
    /// <summary>Renders the help surface for a set of command declarations.</summary>
    Task RenderHelpAsync(IReadOnlyList<CommandDeclaration> commands, CancellationToken ct);

    /// <summary>Renders a command's output. The renderer picks a typed <see cref="IRenderer{T}"/>
    /// from its registry or falls back to a reflective property table.</summary>
    Task RenderResultAsync(object? result, Type resultType, CancellationToken ct);

    /// <summary>Renders a failure. Handles <see cref="CommandParseException"/>, dispatch errors
    /// and command exceptions uniformly.</summary>
    Task RenderErrorAsync(Exception error, CancellationToken ct);

    /// <summary>Renders a set of completion suggestions (line-by-line or as a JSON array).</summary>
    Task RenderCompletionsAsync(IReadOnlyList<string> completions, CancellationToken ct);

    /// <summary>Renders a job progress snapshot: stage label, fraction, done/total.</summary>
    Task RenderProgressAsync(JobProgress progress, CancellationToken ct);

    /// <summary>Renders a status string. Callers apply redaction rules before invoking.</summary>
    Task RenderStatusAsync(string message, CancellationToken ct);
}