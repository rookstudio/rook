using Avalonia.Controls;

namespace Rook.Desktop.App.Views;

/// <summary>Discover view over signed registry game offers; all aggregation, filtering, trigger
/// suggestions and consent handling stay in Core and the shell adapter.</summary>
public partial class DiscoverView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public DiscoverView()
    {
        InitializeComponent();
    }
}
