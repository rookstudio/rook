using Avalonia;
using Avalonia.Controls;

namespace Rook.Desktop.App.Views;

/// <summary>Keep the inspector beside the list, or replace it in a narrow window.</summary>
public partial class ModulesView : UserControl
{
    private const double CompactWidthThreshold = 840;
    private bool _layoutInitialized;

    /// <summary>Creates the view from compiled XAML.</summary>
    public ModulesView()
    {
        InitializeComponent();
        InstalledGrid.SizeChanged += OnGridSizeChanged;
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
        InstalledGrid.Classes.Set("narrow", compact);
        InstalledGrid.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,Auto");
        InstalledGrid.RowDefinitions = new RowDefinitions(compact ? "Auto,*" : "*");
        Grid.SetColumn(InstalledDetailPanel, compact ? 0 : 1);
        Grid.SetRow(InstalledDetailPanel, compact ? 1 : 0);
        Grid.SetRow(InstalledList, compact ? 1 : 0);
        InstalledDetailPanel.Width = compact ? double.NaN : 390;
        InstalledDetailPanel.Margin = new Thickness(compact ? 0 : 16, 18, 0, 0);
        InstalledDetailPanel.BorderThickness = new Thickness(compact ? 0 : 1, 0, 0, 0);
        InstalledDetailPanel.Padding = new Thickness(compact ? 0 : 20, 0, 0, 0);
    }
}
