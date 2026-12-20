using Avalonia.Controls;

namespace Rook.Desktop.App.Views;

/// <summary>Library/search view; all business logic and consent handling stay in Core and the
/// shell adapter.</summary>
public partial class LibraryView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public LibraryView()
    {
        InitializeComponent();
    }
}
