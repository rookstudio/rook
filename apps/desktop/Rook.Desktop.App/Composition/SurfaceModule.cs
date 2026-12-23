using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Composition;

internal sealed class SurfaceModule(SurfaceNavItem screen) : IShellModule
{
    private static readonly SurfaceMount[] Default = [new("open", SurfaceSlots.Sidebar)];

    public void Register(ShellLayout layout)
    {
        var owner = $"surface:{screen.Id}";
        foreach (var mount in screen.Screen.Mounts ?? Default)
        {
            var section = mount.SectionId is null ? null : screen.Screen.Sections.FirstOrDefault(s => s.Id == mount.SectionId);
            if (mount.Slot is SurfaceSlots.Group or SurfaceSlots.Game && section is null) continue;
            var title = mount.Title ?? (mount.Slot == SurfaceSlots.Group ? section!.Title : screen.Title);
            var placement = mount with { Title = title };
            layout.Register(owner, placement, () => Render(layout.Shell, placement, section, $"{owner}/{mount.Id}"),
                games: mount.Slot == SurfaceSlots.Game ? section : null);
        }
    }

    private Control Render(ShellWindowViewModel shell, SurfaceMount mount, SurfaceSection? section, string key)
    {
        if (mount.Slot is SurfaceSlots.Sidebar or SurfaceSlots.Group
            && screen.Companion is IDesktopPlacements provider)
        {
            try
            {
                if (screen.Companion.CanRender(screen.Screen) && provider.CreatePlacement(mount) is { } custom)
                {
                    custom.DataContext ??= screen;
                    return custom;
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                shell.ReportPlacementFailure(error);
            }
        }
        var glyph = mount.Glyph;
        var kind = glyph is not null && Enum.TryParse<GlyphKind>(glyph.Name, true, out var parsed)
            && parsed != GlyphKind.None && Enum.IsDefined(parsed) && parsed.ToString().Equals(glyph.Name, StringComparison.OrdinalIgnoreCase)
            ? parsed : GlyphKind.Modules;
        var art = glyph?.Outline is { } outline
            ? GlyphArtwork.TryCreate(outline, glyph.Detail, glyph.Rotation, glyph.Lift, glyph.DetailRotation) : null;
        var command = section is null ? screen.Open : new RelayCommand(() =>
        {
            var target = mount.Slot == SurfaceSlots.Game
                ? section.Items.FirstOrDefault(item => item.GameId == shell.Workspace.GameId)?.Id : null;
            shell.OpenSection(screen.Id, section.Id, target);
        });
        var title = mount.Title!;
        if (mount.Slot is SurfaceSlots.AppBar or SurfaceSlots.Game)
        {
            var icon = new Glyph { Kind = kind, Artwork = art, Width = 20, Height = 20 };
            var action = new Button { Command = command, Classes = { "contribution" } };
            if (mount.Slot == SurfaceSlots.AppBar)
            {
                action.Classes.Add("icon");
                action.Content = icon;
            }
            else
            {
                action.Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { icon, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center } },
                };
                action.Margin = new Thickness(0, 0, 0, 10);
            }
            ToolTip.SetTip(action, title);
            AutomationProperties.SetName(action, title);
            return action;
        }

        var link = new NavigationItem { Content = title, Icon = kind, Artwork = art, Command = command, DataContext = screen };
        link.AttachedToVisualTree += (_, _) =>
        {
            link.IsCurrent = screen.IsCurrent;
            screen.PropertyChanged += CurrentChanged;
        };
        link.DetachedFromVisualTree += (_, _) => screen.PropertyChanged -= CurrentChanged;
        void CurrentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => link.IsCurrent = screen.IsCurrent;
        if (mount.Slot != SurfaceSlots.Group) return link;

        link.Classes.Add("collapsed");
        var group = new StackPanel { Classes = { "navGroup" } };
        var header = new Button { Content = title, Classes = { "quiet", "section" } };
        var open = new Button { Content = new Glyph { Kind = kind, Artwork = art }, Command = command, Classes = { "icon" } };
        ToolTip.SetTip(open, $"Open {screen.Title}");
        DockPanel.SetDock(open, Dock.Right);
        var rows = new StackPanel { Classes = { "navGroup" } };
        void UpdateGroup()
        {
            rows.IsVisible = !shell.Library.LayoutPreferences.FoldedGroups.Contains(key);
            header.Classes.Set("open", rows.IsVisible);
            if (!rows.IsVisible || rows.Children.Count != 0) return;
            foreach (var item in section!.Items)
            {
                var row = new NavigationItem
                {
                    Content = item.Title, Icon = item.GameId is null ? GlyphKind.Notebook : GlyphKind.Gamepad,
                    Command = new RelayCommand(() =>
                    {
                        if (item.GameId is { } id) shell.OpenGame(id);
                        else shell.OpenSection(screen.Id, section.Id, item.Id);
                    }),
                };
                ToolTip.SetTip(row, item.Subtitle ?? item.Title);
                rows.Children.Add(row);
            }
        }
        header.Click += (_, _) => { shell.Library.FoldGroup(key); UpdateGroup(); };
        UpdateGroup();
        group.Children.Add(link);
        group.Children.Add(new DockPanel { Classes = { "expanded", "railHeader" }, Children = { open, header } });
        group.Children.Add(new StackPanel { Classes = { "expanded" }, Children = { rows } });
        return group;
    }
}
