using Re.Product;

namespace Rook.Desktop.Core.Navigation;

/// <summary>Shared display metadata for module-supplied surface forms. The host never infers
/// editability from fields alone: null Submit means read-only details with no revision/effects.</summary>
public static class SurfaceFormRouting
{
    /// <summary>Whether the form may be edited and reviewed for submission.</summary>
    public static bool IsEditable(SurfaceForm? form) =>
        form is not null && !string.IsNullOrWhiteSpace(form.Submit);

    /// <summary>The action label a surface row or game tab uses for this item form.</summary>
    public static string ActionLabel(SurfaceForm? form) =>
        IsEditable(form) ? "Edit" : "Details";
}
