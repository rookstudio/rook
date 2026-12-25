using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;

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
            if (mount.Slot is SurfaceSlots.Group or SurfaceSlots.Game or SurfaceSlots.GameTab or SurfaceSlots.GameMenu
                && section is null) continue;
            var title = mount.Title ?? (mount.Slot == SurfaceSlots.Group ? section!.Title : screen.Title);
            var placement = mount with { Title = title };
            var gameSection = mount.Slot is SurfaceSlots.Game or SurfaceSlots.GameTab or SurfaceSlots.GameMenu
                ? section : null;
            layout.Register(owner, placement, () => Render(layout.Shell, placement, section, $"{owner}/{mount.Id}"),
                games: gameSection, surfaceId: screen.Id);
        }
    }

    private Control Render(ShellWindowViewModel shell, SurfaceMount mount, SurfaceSection? section, string key)
    {
        if (mount.Slot == SurfaceSlots.GameMenu)
            return new Panel();
        if (mount.Slot == SurfaceSlots.GameTab)
        {
            var gameId = shell.Workspace.GameId;
            if (gameId is not null && shell.Workspace.SelectedTargetId is { } target
                && screen.Companion is IDesktopGameTab companion
                && section!.Items.Any(item => item.GameId == gameId && item.TargetId == target))
            {
                try
                {
                    if (companion.CanRender(screen.Screen)
                        && companion.CreateGameTab(shell.CreateGameTabContext(screen.Screen, companion, gameId, target),
                            mount, gameId, target) is { } view)
                        return view;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    shell.ReportPlacementFailure(error);
                }
            }
            var items = section!.Items
                .Where(item => item is not null && gameId is not null
                    && string.Equals(item.GameId, gameId, StringComparison.Ordinal)
                    && (item.TargetId is null || item.TargetId == shell.Workspace.SelectedTargetId))
                .Select(item => new GameTabItemViewModel(
                    screen.Id,
                    item,
                    shell.OpenSurfaceForm,
                    shell.RequestSurfaceInstall,
                    shell.RequestSurfaceRemove))
                .ToArray();
            return new GameTabView
            {
                DataContext = new GameTabViewModel(mount.Title!, items)
                {
                    OpenModule = screen.Companion is null ? null :
                        new RelayCommand(() => shell.OpenSection(screen.Id, section.Id, items.FirstOrDefault()?.Id)),
                },
            };
        }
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
        SurfaceItem? status = null;
        if (mount.Slot == SurfaceSlots.AppBar
            && StatusFlyout.IsStatusOnly(screen.Screen, out var statusItem))
        {
            status = statusItem;
        }
        if (mount.Slot is SurfaceSlots.AppBar or SurfaceSlots.Game)
        {
            var icon = new Glyph { Kind = kind, Artwork = art, Width = 20, Height = 20 };
            var action = new Button { Classes = { "contribution" } };
            if (status is not null)
            {
                action.Classes.Add("icon");
                action.Command = new RelayCommand(() => StatusFlyout.Show(action, action, status, title));
                action.Tag = status;
                action.Content = icon;
            }
            else
            {
                action.Command = command;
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
            }
            ToolTip.SetTip(action, title);
            AutomationProperties.SetName(action, title);
            return action;
        }

        var link = new NavigationItem { Content = title, Icon = kind, Artwork = art, Command = command, DataContext = screen };
        var navigationStatus = new NavigationLinkStatus(link, shell, screen);
        link.AttachedToVisualTree += (_, _) => navigationStatus.Attach();
        link.DetachedFromVisualTree += (_, _) => navigationStatus.Detach();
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
            rows.IsVisible = !shell.LayoutPreferences.FoldedGroups.Contains(key);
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
        header.Click += (_, _) => { shell.FoldGroup(key); UpdateGroup(); };
        UpdateGroup();
        group.Children.Add(link);
        group.Children.Add(new DockPanel { Classes = { "expanded", "railHeader" }, Children = { open, header } });
        group.Children.Add(new StackPanel { Classes = { "expanded" }, Children = { rows } });
        return group;
    }

    /// <summary>Mirrors an active native surface's optional badge and activity onto its
    /// navigation link. Subscriptions exist only while the link is in the visual tree and the
    /// owning route is current with a live native view; losing focus, detaching or replacing the
    /// view clears the link and releases the previous source.</summary>
    private sealed class NavigationLinkStatus(NavigationItem link, ShellWindowViewModel shell, SurfaceNavItem screen)
    {
        private readonly NavigationItem _link = link;
        private readonly ShellWindowViewModel _shell = shell;
        private readonly SurfaceNavItem _screen = screen;
        private IDesktopNavigationStatus? _source;
        private Control? _view;
        private bool _attached;

        internal void Attach()
        {
            if (_attached)
                return;
            _attached = true;
            _screen.PropertyChanged += OnScreenChanged;
            _shell.PropertyChanged += OnShellChanged;
            _shell.Surface.PropertyChanged += OnSurfaceChanged;
            _link.IsCurrent = _screen.IsCurrent;
            Update();
        }

        internal void Detach()
        {
            if (!_attached)
                return;
            _attached = false;
            _screen.PropertyChanged -= OnScreenChanged;
            _shell.PropertyChanged -= OnShellChanged;
            _shell.Surface.PropertyChanged -= OnSurfaceChanged;
            UnwatchView();
            ClearStatus();
        }

        private void OnScreenChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName)
                && e.PropertyName != nameof(SurfaceNavItem.IsCurrent))
            {
                return;
            }
            _link.IsCurrent = _screen.IsCurrent;
            Update();
        }

        private void OnSurfaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName)
                && e.PropertyName is not (nameof(SurfaceScreenViewModel.IsActive)
                    or nameof(SurfaceScreenViewModel.SurfaceId)))
            {
                return;
            }
            Update();
        }

        private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName)
                && e.PropertyName is not (nameof(ShellWindowViewModel.NativeSurfaceView)
                    or nameof(ShellWindowViewModel.IsSurfaceActive)))
            {
                return;
            }
            Update();
        }

        private void Update()
        {
            if (!_attached)
                return;
            var active = _screen.IsCurrent
                && _shell.IsSurfaceActive
                && _shell.Surface.IsActive
                && string.Equals(_shell.Surface.SurfaceId, _screen.Id, StringComparison.Ordinal);
            if (!active)
            {
                UnwatchView();
                ClearStatus();
                return;
            }
            var view = _shell.NativeSurfaceView;
            if (!ReferenceEquals(view, _view))
                Watch(view);
            if (_view is null)
            {
                ClearStatus();
                return;
            }
            Apply();
        }

        private void Watch(Control? view)
        {
            UnwatchView();
            _view = view;
            if (view is null)
                return;
            view.DataContextChanged += OnViewDataContextChanged;
            SetSource(Resolve(view));
        }

        private void OnViewDataContextChanged(object? sender, EventArgs e)
        {
            if (!_attached || !ReferenceEquals(sender, _view) || _view is null)
                return;
            SetSource(Resolve(_view));
            Apply();
        }

        private static IDesktopNavigationStatus? Resolve(Control view) =>
            view is IDesktopNavigationStatus direct
                ? direct
                : view.DataContext as IDesktopNavigationStatus;

        private void SetSource(IDesktopNavigationStatus? source)
        {
            if (ReferenceEquals(_source, source))
                return;
            if (_source is not null)
                _source.Changed -= OnSourceChanged;
            _source = source;
            if (_source is not null)
                _source.Changed += OnSourceChanged;
        }

        private void OnSourceChanged(object? sender, EventArgs e)
        {
            if (!_attached || !ReferenceEquals(sender, _source))
                return;
            Apply();
        }

        private void Apply()
        {
            var source = _source;
            _link.IsBusy = source?.IsBusy ?? false;
            _link.Badge = source?.Badge;
        }

        private void ClearStatus()
        {
            _link.IsBusy = false;
            _link.Badge = null;
        }

        private void UnwatchView()
        {
            if (_view is not null)
                _view.DataContextChanged -= OnViewDataContextChanged;
            _view = null;
            SetSource(null);
        }
    }
}
