using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.Sdk;
using Sample.Controls;

namespace Sample.Shelf;

/// <summary>Companion for an existing module whose snapshot contains one section per queue.</summary>
public sealed class Queues : IDesktopSurface, IDesktopPlacements
{
    /// <inheritdoc />
    public string SurfaceId => "sample.queues";

    /// <inheritdoc />
    public Control? CreatePlacement(SurfaceMount mount)
    {
        if (mount.Slot != SurfaceSlots.Sidebar) return null;
        var link = new NavigationItem { Content = mount.Title, Icon = GlyphKind.Layers };
        link.Bind(Button.CommandProperty, new Binding(nameof(IDesktopDestination.Open)));
        link.Bind(NavigationItem.IsCurrentProperty, new Binding(nameof(IDesktopDestination.IsCurrent)));
        return link;
    }

    /// <inheritdoc />
    public Control CreateView(DesktopSurfaceContext context)
    {
        var sections = context.Surface.Sections;
        var body = new StackPanel { Spacing = 12 };
        var header = new DockPanel();
        var reload = new Button { Content = "Refresh" };
        reload.Click += (_, _) => context.Refresh();
        DockPanel.SetDock(reload, Dock.Right);
        header.Children.Add(reload);
        header.Children.Add(new TextBlock { Text = context.Surface.Title, Classes = { "page-title" } });
        body.Children.Add(header);
        if (sections.Count == 0) body.Children.Add(new TextBlock { Text = "No queues yet" });
        var total = sections.Sum(section => section.Items.Count);
        foreach (var section in sections)
        {
            var title = new DockPanel();
            var strip = new CountStrip(section.Items.Count, total)
            {
                Width = 112, Height = 18, VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(strip, Dock.Right);
            title.Children.Add(strip);
            title.Children.Add(new TextBlock
            {
                Text = $"{section.Title}   ·   {section.Items.Count}", FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            var toggle = new Button
            {
                Content = title, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(16, 14),
            };
            var items = new StackPanel { IsVisible = false, Spacing = 10, Margin = new Thickness(16, 2, 16, 12) };
            toggle.Click += (_, _) =>
            {
                if (items.Children.Count == 0)
                {
                    foreach (var item in section.Items)
                        items.Children.Add(new TextBlock { Text = item.Title, TextWrapping = TextWrapping.Wrap });
                    if (section.Items.Count == 0) items.Children.Add(new TextBlock { Text = "Queue is empty" });
                }
                items.IsVisible = !items.IsVisible;
            };
            body.Children.Add(toggle);
            body.Children.Add(items);
        }
        return new ScrollViewer { Content = body };
    }
}
