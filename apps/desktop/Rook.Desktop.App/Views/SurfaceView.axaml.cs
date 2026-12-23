using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Ordinary module-supplied surface screen.</summary>
public partial class SurfaceView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public SurfaceView()
    {
        InitializeComponent();
        SurfaceScreenViewModel? model = null;
        DataContextChanged += (_, _) =>
        {
            if (model is not null) model.PropertyChanged -= SelectionChanged;
            model = DataContext as SurfaceScreenViewModel;
            if (model is not null) model.PropertyChanged += SelectionChanged;
        };

        void SelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(SurfaceScreenViewModel.SelectedItem)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsEffectivelyVisible || model?.SelectedItem is not { } selected) return;
                this.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(row => row.DataContext == selected)?.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
    }
}
