using Avalonia.Controls;

namespace Rook.Desktop.App.Views;

/// <summary>Renders module-supplied surface sections and items without knowing module ids.</summary>
public partial class SurfaceSectionsView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public SurfaceSectionsView()
    {
        InitializeComponent();
    }
}
