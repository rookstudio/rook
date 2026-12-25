using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Game workspace screen view.</summary>
public partial class GameWorkspaceView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public GameWorkspaceView()
    {
        InitializeComponent();
        Shelf.AddRequested = OpenAdd;
        HomePage.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !HomePage.IsVisible) CloseAdd();
        };
        DataContextChanged += (_, _) => CloseAdd();
        OverviewGrid.SizeChanged += (_, _) => ArrangeOverview();
        Shelf.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) ArrangeOverview();
        };
    }

    private void ArrangeOverview()
    {
        var split = OverviewGrid.Bounds.Width >= 805 && Shelf.IsVisible;
        PageScroll.VerticalScrollBarVisibility = split ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        Grid.SetColumnSpan(Shelf, split ? 1 : 2);
        Grid.SetColumn(Inspector, split ? 1 : 0);
        Grid.SetColumnSpan(Inspector, split ? 1 : 2);
        Grid.SetRow(Inspector, !split && Shelf.IsVisible ? 1 : 0);
    }

    private void GoToPage(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string key } && TopLevel.GetTopLevel(this) is MainWindow window)
            window.LayoutEditor.SelectPage(key);
    }

    private void Activate(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: WorkspaceTargetViewModel row } && DataContext is GameWorkspaceScreenViewModel vm)
            vm.Actions.Activate(row);
    }

    private void Restore(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: WorkspaceCheckpointViewModel row } && DataContext is GameWorkspaceScreenViewModel vm)
            vm.Actions.Restore(row);
    }

    internal void OpenAdd(bool import, string? path)
    {
        if (DataContext is not GameWorkspaceScreenViewModel { GameId: { } game } vm ||
            TopLevel.GetTopLevel(this)?.DataContext is not ShellWindowViewModel shell) return;
        DesktopTargetCatalog? catalog = null;
        try { catalog = shell.OpenTargetCatalog(game); }
        catch (Exception error) when (error is not OutOfMemoryException) { shell.ReportPlacementFailure(error); }
        if (!import && !vm.CanImport && catalog is null
            && vm.Layout?.CreateFields is not { Count: > 0 })
        {
            var dialog = new WorkspaceDialog($"New {vm.TargetNoun}") { MaxWidth = 448 };
            var context = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
            context.Children.Add(new InstanceEmblem { Emblem = vm.Emblem, Width = 34, Height = 34 });
            context.Children.Add(new TextBlock { Text = vm.GameTitle, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                FontWeight = Avalonia.Media.FontWeight.Medium, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                MaxWidth = 330 });
            dialog.Add(context);
            dialog.AskName(vm.HasInstances ? "Instance name" : "Profile name", $"Create {vm.TargetNoun}", name =>
            {
                if (vm.GameId == game && shell.IsGameActive && vm.CanCreateBuild && !vm.Basket.InstallBusy)
                    vm.Actions.Create(name);
            }, name => vm.Targets.Any(t => !t.IsLaunchMode && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ? $"This {vm.TargetNoun} already exists." : null);
            _ = dialog.ShowAsync(this);
            return;
        }
        var page = new AddTargetView();
        AddPage.Content = page;
        AddPage.IsVisible = true;
        PageScroll.IsVisible = false;
        page.Open(vm, shell, game, import, path, catalog, CloseAdd);
    }

    private void CloseAdd()
    {
        AddPage.Content = null;
        AddPage.IsVisible = false;
        PageScroll.IsVisible = true;
    }

    private void NameBuild(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not GameWorkspaceScreenViewModel { CanSaveCheckpoint: true } vm) return;
        var game = vm.GameId;
        var target = vm.SelectedTargetId;
        var dialog = new WorkspaceDialog($"Save checkpoint · {vm.BuildName}");
        dialog.AskName("Checkpoint name", "Save checkpoint", name =>
        {
            if (vm.GameId == game && vm.SelectedTargetId == target && vm.CanSaveCheckpoint)
                vm.Actions.Checkpoint(name);
        });
        _ = dialog.ShowAsync(this);
    }
}
