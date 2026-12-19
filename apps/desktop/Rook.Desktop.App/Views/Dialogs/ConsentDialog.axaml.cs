using Avalonia.Controls;

namespace Rook.Desktop.App.Views.Dialogs;

/// <summary>Consent dialog view; plan review and grant validation remain in Core.</summary>
public partial class ConsentDialog : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public ConsentDialog()
    {
        InitializeComponent();
    }
}
