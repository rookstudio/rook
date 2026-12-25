using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Re.Product;

namespace Rook.Desktop.App.Composition;

/// <summary>Host-owned rendering for data-only app-bar status surfaces. A surface qualifies only
/// when it is version 1, has no catalog, places only app-bar actions and carries exactly one
/// section with one informational row; clicking shows an anchored flyout instead of navigating.</summary>
internal static class StatusFlyout
{
    internal static bool IsStatusOnly(ModuleSurface surface, out SurfaceItem item)
    {
        item = null!;
        if (surface.Version != 1 || surface.Catalog is not null)
            return false;
        if (surface.Mounts is not { Count: > 0 } mounts
            || mounts.Any(mount => mount is null || mount.Slot != SurfaceSlots.AppBar))
        {
            return false;
        }
        if (surface.Sections is not { Count: 1 } sections)
            return false;
        var section = sections[0];
        if (section?.Items is not { Count: 1 } items)
            return false;
        var candidate = items[0];
        if (candidate is null
            || candidate.GameId is not null
            || candidate.Form is not null
            || candidate.Package is not null
            || candidate.RelatedItemId is not null)
        {
            return false;
        }
        item = candidate;
        return true;
    }

    internal static void Show(Control anchor, Control resourceHost, SurfaceItem item, string title)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var flyout = CreateFlyout(resourceHost, item, title);
        ToolTip.SetTip(anchor, title);
        flyout.ShowAt(anchor);
    }

    internal static Flyout CreateFlyout(Control resourceHost, SurfaceItem item, string title)
    {
        ArgumentNullException.ThrowIfNull(resourceHost);
        ArgumentNullException.ThrowIfNull(item);
        IDataTemplate? template = null;
        if (resourceHost.TryFindResource("ModuleStatus", out var resource))
            template = resource as IDataTemplate;
        if (template is null && Application.Current is { } application
            && application.TryFindResource("ModuleStatus", out var appResource))
        {
            template = appResource as IDataTemplate;
        }
        var content = new ContentControl
        {
            Content = item,
            ContentTemplate = template,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        if (template is null)
        {
            var body = new StackPanel { Spacing = 5, MaxWidth = 310, Margin = new Thickness(5, 4) };
            body.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrWhiteSpace(item.Subtitle))
            {
                body.Children.Add(new TextBlock
                {
                    Text = item.Subtitle,
                    Classes = { "muted" },
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            content.Content = body;
        }
        return new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            VerticalOffset = 8,
            Content = content,
        };
    }
}
