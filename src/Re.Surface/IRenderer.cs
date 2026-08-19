namespace Re.Surface;

/// <summary>A typed renderer for one command output type. Registered in an
/// <see cref="IRendererRegistry"/> by the plugin/command that owns the domain shape; the surface
/// looks one up by the result type and falls back to a reflective property table when absent.
/// Commands never know about rendering — a renderer is reusable across commands sharing a TOut.</summary>
public interface IRenderer<in TOut>
{
    /// <summary>Renders the typed output.</summary>
    Task RenderAsync(TOut output, CancellationToken ct);
}

/// <summary>Registry of typed renderers keyed by output type. The surface consults it before the
/// fallback table.</summary>
public interface IRendererRegistry
{
    /// <summary>Registers a renderer for <typeparamref name="TOut"/>.</summary>
    void Register<TOut>(IRenderer<TOut> renderer);

    /// <summary>Finds the renderer for <paramref name="resultType"/>, or null to fall back.</summary>
    IRenderer<object?>? TryGet(Type resultType);
}

/// <summary>Default in-memory renderer registry. Typed renderers are stored wrapped in an
/// untyped adapter: the interface variance (<c>in TOut</c>) forbids a direct cast of
/// <c>IRenderer&lt;TOut&gt;</c> to <c>IRenderer&lt;object?&gt;</c>, so the registry bridges the
/// two with a thin wrapper that forwards the object through the typed <c>RenderAsync</c>.</summary>
public sealed class RendererRegistry : IRendererRegistry
{
    private readonly Dictionary<Type, IRenderer<object?>> _renderers = new();

    /// <inheritdoc />
    public void Register<TOut>(IRenderer<TOut> renderer)
        => _renderers[typeof(TOut)] = new UntypedRenderer<TOut>(renderer);

    /// <inheritdoc />
    public IRenderer<object?>? TryGet(Type resultType)
        => _renderers.TryGetValue(resultType, out var renderer) ? renderer : null;

    private sealed class UntypedRenderer<TOut> : IRenderer<object?>
    {
        private readonly IRenderer<TOut> _inner;

        public UntypedRenderer(IRenderer<TOut> inner) => _inner = inner;

        public Task RenderAsync(object? output, CancellationToken ct)
            => _inner.RenderAsync((TOut)output!, ct);
    }
}