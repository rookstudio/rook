using Avalonia;
using Avalonia.Controls;

namespace Rook.Desktop.App.Views;

/// <summary>Read-only Module Manager view. Code-behind only adapts the installed and registry
/// list/detail grids between a side-by-side wide layout and a stacked compact layout.</summary>
public partial class ModulesView : UserControl
{
    private const double CompactWidthThreshold = 760;
    private bool _layoutInitialized;

    /// <summary>Creates the view from compiled XAML.</summary>
    public ModulesView()
    {
        InitializeComponent();
        // Measure the usable list/detail area, after the shell, scrollbar and card insets.
        InstalledGrid.SizeChanged += OnGridSizeChanged;
        RegistryGrid.SizeChanged += OnGridSizeChanged;
    }

    /// <summary>Whether the screen is currently using the stacked compact layout.</summary>
    internal bool IsCompactLayout { get; private set; }

    private void OnGridSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        var width = args.NewSize.Width;
        if (width <= 0)
            return;
        var compact = width < CompactWidthThreshold;
        if (_layoutInitialized && compact == IsCompactLayout)
            return;
        _layoutInitialized = true;
        IsCompactLayout = compact;
        ApplyLayout(InstalledGrid, InstalledDetailPanel, compact);
        ApplyLayout(RegistryGrid, RegistryInfoPanel, compact);
    }

    private static void ApplyLayout(Grid grid, Control sidePanel, bool compact)
    {
        grid.ColumnDefinitions = compact
            ? new ColumnDefinitions("*")
            : new ColumnDefinitions("3*,2*");
        grid.RowDefinitions = compact
            ? new RowDefinitions("Auto,Auto")
            : new RowDefinitions("Auto");
        if (compact)
        {
            Grid.SetColumn(sidePanel, 0);
            Grid.SetRow(sidePanel, 1);
            sidePanel.Margin = new Thickness(0, 12, 0, 0);
        }
        else
        {
            Grid.SetColumn(sidePanel, 1);
            Grid.SetRow(sidePanel, 0);
            sidePanel.Margin = new Thickness(12, 0, 0, 0);
        }
    }
}
