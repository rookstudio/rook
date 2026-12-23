using Respect.Avalonia.UI;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.Play;

/// <summary>The bundled Play presentation. One session serves the shell; each window creates
/// its own view over the same selection and in-flight target query.</summary>
public sealed class PlayModule : IDesktopPresentation
{
    private readonly PlayScreenViewModel _model;

    /// <summary>Creates the Play session over the host's shared library catalog and launch review.</summary>
    public PlayModule(LibraryPresentationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _model = new PlayScreenViewModel(context);
    }

    internal PlayScreenViewModel Model => _model;

    /// <inheritdoc />
    public string Id => "play";

    /// <inheritdoc />
    public string Title => "Play";

    /// <inheritdoc />
    public GlyphKind Icon => GlyphKind.Play;

    /// <inheritdoc />
    public void Refresh() => _model.Refresh();

    /// <inheritdoc />
    public PresentationView CreateView() => new PlayView { DataContext = _model };

    /// <inheritdoc />
    public void Dispose() => _model.Deactivate();
}
