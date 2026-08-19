using Spectre.Console;

namespace Re.Cli.UiKit;

/// <summary>The shared renderer registry. A plugin registers an <c>IRenderable</c>-producing
/// renderer for its <c>TOut</c> type here; a surface (the CLI, or any future one) consults it at
/// render time and falls back to the property table when nothing is registered. Because this
/// registry lives in the clean packable UiKit (no Re.Host), plugins can reference it directly —
/// the reachability gap that dead-ended the old host-side registry is gone. <see cref="Default"/>
/// is the process-wide instance the CLI resolves against; plugins and the composition root must
/// both use it (or both use the same injected instance).</summary>
public sealed class RendererRegistry
{
    private static readonly Lazy<RendererRegistry> DefaultInstance = new(() => new RendererRegistry());

    /// <summary>The process-wide shared registry used by the CLI. Register here from a plugin and
    /// the CLI picks your renderer up for the matching <c>TOut</c>.</summary>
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