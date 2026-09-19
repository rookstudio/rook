using Spectre.Console;

namespace Re.Cli.UiKit;

/// <summary>The shared renderer registry: a plugin registers an <c>IRenderable</c>-producing
/// renderer for its <c>TOut</c> here; a surface consults it at render time and falls back to the
/// property table. Lives in the packable UiKit so plugins can reference it directly;
/// <see cref="Default"/> is the process-wide instance — plugins and the composition root must both
/// use it (or the same injected instance).</summary>
public sealed class RendererRegistry
{
    private static readonly Lazy<RendererRegistry> DefaultInstance = new(() => new RendererRegistry());

    /// <summary>The process-wide registry the CLI resolves against.</summary>
    public static RendererRegistry Default => DefaultInstance.Value;

    private readonly Dictionary<Type, Func<object?, CancellationToken, Task>> _renderers = new();

    /// <summary>Registers a typed renderer for <typeparamref name="TOut"/>. Invoked for exactly
    /// that output type before the reflective property-table fallback.</summary>
    public void Register<TOut>(Action<TOut, CancellationToken> renderer)
        => _renderers[typeof(TOut)] = (result, ct) =>
        {
            renderer((TOut)result!, ct);
            return Task.CompletedTask;
        };

    /// <summary>Finds the renderer for <paramref name="resultType"/>, or null to fall back to the
    /// property table.</summary>
    public Func<object?, CancellationToken, Task>? TryGet(Type resultType)
        => _renderers.TryGetValue(resultType, out var renderer) ? renderer : null;
}