using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

public partial class GameMasthead : UserControl
{
    private MainWindow? Window => TopLevel.GetTopLevel(this) as MainWindow;
    private GameWorkspaceScreenViewModel? Model => DataContext as GameWorkspaceScreenViewModel;

    public GameMasthead()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            Badge.IsVisible = Bounds.Width >= 620;
            BuildPicker.MaxWidth = Math.Clamp(Bounds.Width * 0.28, 120, 238);
            PlayGame.MinWidth = Bounds.Width < 620 ? 86 : 116;
            IntegrationText.IsVisible = Bounds.Width >= (AccountPicker.IsVisible ? 1120 : 900);
            AccountText.IsVisible = Bounds.Width >= 860;
        };
    }

    private void ShowIntegrations(object? sender, RoutedEventArgs args)
    {
        if (Model is not { } vm || Window is not { DataContext: ShellWindowViewModel shell } window) return;
        var rows = new StackPanel { Width = Math.Min(420, window.Bounds.Width - 80), Spacing = 16, Margin = new Thickness(6) };
        var popup = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new ScrollViewer { Content = rows, MaxHeight = Math.Min(510, window.Bounds.Height - 180) } };
        rows.Children.Add(new TextBlock { Text = $"Integrations for {vm.GameTitle}", FontSize = 18,
            FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        foreach (var group in vm.Integrations.GroupBy(o => o.Kind == "game" ? "Game support" : "Optional add-ons"))
        {
            rows.Children.Add(new TextBlock { Text = group.Key, Classes = { "muted" }, FontSize = 13 });
            foreach (var offer in group)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
                var copy = new StackPanel { Spacing = 4 };
                copy.Children.Add(new TextBlock { Text = offer.DisplayName, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                copy.Children.Add(new TextBlock { Text = offer.Summary, Classes = { "muted" }, FontSize = 13, TextWrapping = TextWrapping.Wrap });
                var requires = shell.MissingRequirements(offer);
                if (requires.Length > 0)
                    copy.Children.Add(new TextBlock { Text = "Requires " + requires, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(copy);
                var action = new Button { Content = offer.UpdateAvailable ? "Update" : offer.Installed ? "Installed" : "Install",
                    IsEnabled = !offer.Installed || offer.UpdateAvailable, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
                action.Click += (_, _) => { popup.Hide(); shell.InstallIntegration(offer); };
                Grid.SetColumn(action, 1);
                row.Children.Add(action);
                rows.Children.Add(row);
            }
        }
        popup.ShowAt(Integrations);
    }

    private async void ChooseAccount(object? sender, RoutedEventArgs args)
    {
        if (Model is not { } vm || Window?.DataContext is not ShellWindowViewModel shell) return;
        var gameId = vm.GameId;
        if (await shell.GameAccountsAsync() is not { } state || vm.GameId != gameId || !AccountPicker.IsEffectivelyVisible) return;
        var menu = new ContextMenu();
        foreach (var account in state.Accounts)
            menu.Items.Add(DesktopMenu.Item($"{account.Username} · {account.Provider}", () => shell.BindGameAccount(account),
                selected: account.Id == vm.Card?.SelectedAccountId));
        if (state.Accounts.Count > 0 && state.Providers.Count > 0) menu.Items.Add(new Separator());
        foreach (var provider in state.Providers)
        {
            var playOnly = vm.Card?.Facts.GetValueOrDefault("account.provider." + provider.Id) == "play";
            menu.Items.Add(DesktopMenu.Item($"Sign in with {provider.DisplayName}" + (playOnly ? " · Installed only" : ""),
                () => shell.LoginGameAccount(provider), GlyphKind.Plus));
        }
        if (state.Providers.Count == 0 || vm.Integrations.Any(o => o.Group == "accounts" && !o.Installed))
        {
            foreach (var offer in vm.Integrations.Where(o => o.Group == "accounts" && !o.Installed))
                menu.Items.Add(DesktopMenu.Item($"Install {offer.DisplayName}", () => shell.InstallIntegration(offer), GlyphKind.Download));
            if (menu.Items.Count == 0) menu.Items.Add(DesktopMenu.Label("No sign-in providers installed"));
            menu.Items.Add(DesktopMenu.Item("Manage modules", shell.NavigateModulesCommand, GlyphKind.Modules));
        }
        DesktopMenu.Show(menu, AccountPicker);
    }

    private void ToggleFavorite(object? sender, RoutedEventArgs args)
    {
        if (Model?.LibraryGame is { } game && Window?.DataContext is ShellWindowViewModel shell)
            shell.Library.ToggleFavorite(game.Key);
    }

    private void ChooseBuild(object? sender, RoutedEventArgs args)
    {
        if (Model is not { } vm || Window is not { } window) return;
        if (vm.Targets.Count > 0 && vm.Targets.All(t => t.IsLaunchMode))
        {
            var menu = new ContextMenu();
            menu.Items.Add(DesktopMenu.Label("Launch mode"));
            foreach (var mode in vm.Targets)
                menu.Items.Add(DesktopMenu.Item(mode.Name, () => mode.SelectCommand.Execute(null), GlyphKind.Play, mode == vm.SelectedTarget));
            DesktopMenu.Show(menu, BuildPicker);
            return;
        }
        var popup = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var shelf = new InstanceShelf
        {
            DataContext = vm, Width = Math.Min(420, window.Bounds.Width - 90),
            MaxHeight = Math.Min(500, window.Bounds.Height - 210), Picked = popup.Hide, OwnerWindow = window,
        };
        popup.Content = shelf;
        popup.Opened += (_, _) => shelf.FocusSearch();
        popup.ShowAt(BuildPicker);
    }

    private void More(object? sender, RoutedEventArgs args)
    {
        if (Model is not { } vm || sender is not Button anchor || Window is not { DataContext: ShellWindowViewModel shell } window) return;
        var menu = new ContextMenu();
        foreach (var action in vm.InstanceTools)
            menu.Items.Add(DesktopMenu.Item(action.Title, action.OpenCommand, action.Icon));
        if (vm.SelectedTarget is { CanActivate: true } target)
            menu.Items.Add(DesktopMenu.Item($"Activate {target.Name}", () => vm.Actions.Activate(target), GlyphKind.Check));
        if (vm.SelectedTarget is { } selected) InstanceShelf.AddManagement(menu, window, vm, selected);
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        if (vm.LibraryGame is { } game)
            menu.Items.Add(DesktopMenu.Item(game.IsPinned ? "Unpin from sidebar" : "Pin to sidebar",
                () => shell.Library.TogglePin(game.Key), game.IsPinned ? GlyphKind.Unpin : GlyphKind.Pin));
        menu.Items.Add(DesktopMenu.Item("Refresh", vm.RefreshCommand, GlyphKind.Refresh));
        menu.Items.Add(DesktopMenu.Item("Customize layout…", () => window.CustomizeGamePage(anchor), GlyphKind.Filter));
        if (vm.CanLaunch && shell.DetailedReview)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(DesktopMenu.Item("Review launch plan…", shell.ReviewLaunch, GlyphKind.Notebook));
        }
        DesktopMenu.Show(menu, anchor);
    }
}
