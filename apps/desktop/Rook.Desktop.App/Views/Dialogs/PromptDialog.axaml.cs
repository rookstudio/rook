using Avalonia.Controls;

namespace Rook.Desktop.App.Views.Dialogs;

/// <summary>Prompt dialog view; input state lives entirely in the adapter view model.</summary>
public partial class PromptDialog : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public PromptDialog()
    {
        InitializeComponent();
    }
}
