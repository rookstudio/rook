using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

public partial class MainWindow
{
    internal void CustomizeGamePage(Button anchor) => ShowLayoutEditor(anchor);

    private void FindGamePage(object? sender, RoutedEventArgs args) => ShowGameFinder();

    private void ShowGameFinder()
    {
        if (DataContext is not ShellWindowViewModel vm) return;
        var query = new TextBox { Classes = { "search" }, PlaceholderText = "Find a game tool" };
        var matches = new StackPanel { Spacing = 2 };
        var popup = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new StackPanel { Width = 300, Spacing = 10, Children =
            {
                query, new ScrollViewer { MaxHeight = 320, Content = matches },
            } },
        };
        void Open(PageTab tab)
        {
            popup.Hide();
            tab.Command?.Execute(null);
            tab.Focus(NavigationMethod.Directional);
        }
        void Filter()
        {
            matches.Children.Clear();
            foreach (var tab in GameTabs.Children.OfType<PageTab>())
            {
                var key = tab.Tag as string;
                var link = vm.Workspace.Extensions.FirstOrDefault(item => item.Key == key);
                var label = tab.Content as string;
                var text = key switch { "tools" => "diagnostics logs preview launch", "" => "checkpoint restore groups", "content" => "profiles", _ => link?.Detail };
                if (!$"{label} {text}".Contains(query.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)) continue;
                var button = new Button { Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, Tag = tab, Content = label };
                button.Click += (_, _) => Open(tab);
                matches.Children.Add(button);
            }
            if (matches.Children.Count == 0)
                matches.Children.Add(new TextBlock { Classes = { "muted" }, Text = "No matching tools" });
        }
        query.TextChanged += (_, _) => Filter();
        query.KeyDown += (_, e) =>
        {
            if (matches.Children.FirstOrDefault() is not Button { Tag: PageTab tab } first) return;
            if (e.Key == Key.Enter) Open(tab);
            else if (e.Key == Key.Down) first.Focus(NavigationMethod.Directional);
            else return;
            e.Handled = true;
        };
        Filter();
        popup.Opened += (_, _) => query.Focus();
        popup.ShowAt(GameFind);
    }
}
