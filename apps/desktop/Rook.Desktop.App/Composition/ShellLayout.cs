using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.GameWorkspace;

namespace Rook.Desktop.App.Composition;

internal interface IShellModule
{
    void Register(ShellLayout layout);
}

// Only the desktop composition root can supply a control factory or require a placement.
// Providers cross the daemon as SurfaceMount data and use the host's SurfaceModule adapter.
internal sealed class ShellPart(string key, SurfaceMount mount, Func<Control> create,
    bool required, SurfaceSection? games, string? surfaceId = null)
{
    private Control? _control;
    internal string Key => key;
    internal SurfaceMount Mount => mount;
    internal string Title => mount.Title!;
    internal bool Required => required;
    internal string Area => mount.Slot == SurfaceSlots.Group ? SurfaceSlots.Sidebar : mount.Slot;
    internal string? SurfaceId => surfaceId;
    internal SurfaceSection? Section => games;
    internal Control Control => _control ??= create();
    internal bool IsCreated => _control is not null;
    internal void Reset() => _control = null;
    internal bool Applies(string? gameId) => games is null || (gameId is not null && games.Items.Any(i => i.GameId == gameId));
    internal SurfaceItem? Match(string? gameId) => gameId is null ? null : games?.Items.FirstOrDefault(i => i.GameId == gameId);
    internal GlyphKind IconKind
    {
        get
        {
            var glyph = mount.Glyph;
            return glyph is not null && Enum.TryParse<GlyphKind>(glyph.Name, true, out var parsed)
                && parsed != GlyphKind.None && Enum.IsDefined(parsed)
                && parsed.ToString().Equals(glyph.Name, StringComparison.OrdinalIgnoreCase)
                ? parsed : GlyphKind.Modules;
        }
    }
}

internal sealed class ShellLayout
{
    internal const string Presentation = "presentation";
    private const string OverviewTab = "";
    private readonly ShellWindowViewModel shell;
    private readonly Panel sidebar;
    private readonly Panel appBar;
    private readonly Panel game;
    private readonly Panel presentations;
    private readonly Control gameTabBar;
    private readonly Panel gameTabs;
    private readonly Panel gameTabHost;
    private readonly Control gameOverview;
    private readonly List<ShellPart> _parts = [];
    private int _builtIns;
    private IReadOnlyList<SurfaceNavItem>? _screens;
    private string? _gameId;
    private string? _targetId;
    private string? _activeGameTab;
    private string? _contentRoute;
    private bool _openContent;
    private (string Key, string GameId)? _pendingGameTab;
    private IReadOnlyList<WorkspacePage>? _lastPages;
    private bool _toolsChanged;
    private readonly List<ShellPart> _overflow = [];
    internal IReadOnlyList<ShellPart> Overflow => _overflow;
    internal ShellWindowViewModel Shell => shell;

    internal ShellLayout(ShellWindowViewModel shell, Panel sidebar, Panel appBar, Panel game,
        Panel presentations, Control gameTabBar, Panel gameTabs, Panel gameTabHost, Control gameOverview)
    {
        this.shell = shell;
        this.sidebar = sidebar;
        this.appBar = appBar;
        this.game = game;
        this.presentations = presentations;
        this.gameTabBar = gameTabBar;
        this.gameTabs = gameTabs;
        this.gameTabHost = gameTabHost;
        this.gameOverview = gameOverview;
        gameTabs.AddHandler(InputElement.KeyDownEvent, OnGameTabKeyDown, RoutingStrategies.Bubble);
    }

    internal void Install(params IShellModule[] modules)
    {
        foreach (var module in modules)
            module.Register(this);
        _builtIns = _parts.Count;
        Refresh();
    }

    internal void Register(string owner, SurfaceMount mount, Func<Control> create, bool required = false,
        SurfaceSection? games = null, string? surfaceId = null) =>
        _parts.Add(new ShellPart($"{owner}/{mount.Id}", mount, create, required, games, surfaceId));

    internal void Template(string owner, SurfaceMount mount, bool required = false)
    {
        var resources = mount.Slot == SurfaceSlots.AppBar ? appBar.Resources : sidebar.Resources;
        Register(owner, mount, () => ((IDataTemplate)resources[mount.Id]!).Build(shell)!, required);
    }

    internal void Refresh()
    {
        var currentGame = shell.IsGameActive ? shell.Workspace.GameId : null;
        var screensChanged = !ReferenceEquals(_screens, shell.SurfaceScreens);
        if (screensChanged)
        {
            var previous = _screens;
            var mounted = _parts.Skip(_builtIns).ToLookup(part => part.SurfaceId);
            _screens = shell.SurfaceScreens;
            _parts.RemoveRange(_builtIns, _parts.Count - _builtIns);
            foreach (var screen in _screens)
            {
                if (previous?.Contains(screen) == true)
                    _parts.AddRange(mounted[screen.Id]);
                else
                    new SurfaceModule(screen).Register(this);
            }
        }
        var gameChanged = !string.Equals(_gameId, currentGame, StringComparison.Ordinal);
        var contentRoute = shell.ContentRouteInstance;
        if (gameChanged || contentRoute != _contentRoute)
        {
            _contentRoute = contentRoute;
            _openContent = contentRoute is not null;
        }
        if (gameChanged)
        {
            _gameId = currentGame;
            _activeGameTab = null;
            if (currentGame is not null)
            {
                if (_pendingGameTab is { } pending)
                {
                    if (string.Equals(pending.GameId, currentGame, StringComparison.Ordinal))
                    {
                        var target = For(SurfaceSlots.GameTab)
                            .FirstOrDefault(p => string.Equals(p.Key, pending.Key, StringComparison.Ordinal)
                                && Enabled(p) && p.Applies(currentGame));
                        _activeGameTab = target?.Key;
                        _openContent = false;
                    }
                    _pendingGameTab = null;
                }
            }
        }
        var targetId = currentGame is null ? null : shell.Workspace.SelectedTargetId;
        if (gameChanged || screensChanged || _targetId != targetId)
            shell.ResetTabReads();
        if (gameChanged || _targetId != targetId)
        {
            _targetId = targetId;
            foreach (var part in _parts.Where(p => p.Mount.Slot == SurfaceSlots.GameTab))
                part.Reset();
            _toolsChanged = true;
        }
        if (screensChanged)
        {
            _toolsChanged = true;
            Render();
        }
        else if (gameChanged)
        {
            Populate(SurfaceSlots.Game, game);
            RenderGameTabs();
        }
        else
            RenderGameTabs();
    }

    internal IEnumerable<ShellPart> For(string area)
    {
        var order = shell.LayoutPreferences.PlacementOrder;
        return _parts.Where(p => p.Area == area).OrderBy(p =>
        {
            var index = Array.IndexOf(order, p.Key);
            return index < 0 ? int.MaxValue : index;
        }).ThenBy(p => p.Mount.Order);
    }

    internal bool Enabled(ShellPart part) => part.Required ||
        shell.LayoutPreferences.VisibilityOverrides.Contains(part.Key) == part.Mount.HiddenByDefault;

    internal void Toggle(ShellPart part)
    {
        if (part.Required) return;
        var prefs = shell.LayoutPreferences;
        var overrides = prefs.VisibilityOverrides;
        shell.CustomizeLayout(overrides.Contains(part.Key)
            ? overrides.Where(key => key != part.Key).ToArray() : [.. overrides, part.Key], prefs.PlacementOrder);
        Render();
    }

    internal void Move(ShellPart part, int delta)
    {
        var keys = For(part.Area).Select(p => p.Key).ToArray();
        var index = Array.IndexOf(keys, part.Key);
        if (index < 0 || index + delta < 0 || index + delta >= keys.Length) return;
        (keys[index], keys[index + delta]) = (keys[index + delta], keys[index]);
        var prefs = shell.LayoutPreferences;
        // Keep positions belonging to unavailable providers and other areas.
        var order = prefs.PlacementOrder.ToList();
        var next = 0;
        for (var i = 0; i < order.Count; i++)
            if (keys.Contains(order[i])) order[i] = keys[next++];
        while (next < keys.Length) order.Add(keys[next++]);
        shell.CustomizeLayout(prefs.VisibilityOverrides, order.ToArray());
        Render();
    }

    internal void Reset()
    {
        shell.ResetLayout();
        // Recreate provider groups to apply their expanded state as well as their order.
        _screens = null;
        Refresh();
    }

    internal IEnumerable<GameDestination> InstanceActions(string? targetId)
    {
        if (_gameId is null || shell.IsDaemonUnavailable) yield break;
        foreach (var part in For(SurfaceSlots.GameMenu))
        {
            if (!Enabled(part) || part.Section is null || part.SurfaceId is not { } surfaceId) continue;
            var item = ActionFor(part.Section, _gameId, targetId);
            if (item is null) continue;
            var tab = shell.SurfaceScreens.Any(s => s.Id == surfaceId && s.Companion is IDesktopGameTab)
                ? For(SurfaceSlots.GameTab).FirstOrDefault(p => Enabled(p) && p.SurfaceId == surfaceId
                    && p.Section == part.Section && item.TargetId is not null)
                : null;
            yield return new GameDestination(part.Key, part.Title, item.Title, part.IconKind,
                new RelayCommand(() =>
                {
                    if (tab is not null && shell.Workspace.SelectedTargetId == item.TargetId)
                        SelectPage(tab.Key);
                    else
                        shell.OpenSurfaceForm(surfaceId, item.Id);
                }));
        }
    }

    private static SurfaceItem? ActionFor(SurfaceSection section, string gameId, string? targetId)
    {
        SurfaceItem? general = null;
        foreach (var item in section.Items)
        {
            if (item.GameId != gameId || item.Form?.Submit is null
                || item.Form.Effects?.Contains(SurfaceFormEffects.Delete) == true) continue;
            if (item.TargetId == targetId) return item;
            if (item.TargetId is null) general ??= item;
        }
        return general;
    }

    /// <summary>Builds Library/Play contextual entries for this game from enabled GameMenu
    /// placements in user order. Only placements whose referenced section matches the game id
    /// contribute. Target-specific commands require an instance choice, never the first row.</summary>
    internal IReadOnlyList<GameMenuEntry> GameMenuEntries(string gameId)
    {
        var entries = new List<GameMenuEntry>();
        if (string.IsNullOrWhiteSpace(gameId) || shell.IsDaemonUnavailable)
            return entries;
        foreach (var part in For(SurfaceSlots.GameMenu))
        {
            if (!Enabled(part) || part.Section is null || part.SurfaceId is not { } surfaceId)
                continue;
            var item = part.Match(gameId);
            if (item is null || string.IsNullOrWhiteSpace(item.Id))
                continue;
            var sectionId = part.Mount.SectionId ?? part.Section.Id;
            var title = part.Title;
            var icon = part.IconKind;
            entries.Add(new GameMenuEntry(title, () => OpenGameMenu(surfaceId, sectionId, gameId, item.Id), icon));
        }
        return entries;
    }

    private void OpenGameMenu(string surfaceId, string sectionId, string gameId, string itemId)
    {
        if (shell.IsDaemonUnavailable)
            return;
        var tab = For(SurfaceSlots.GameTab).FirstOrDefault(p => Enabled(p)
            && string.Equals(p.SurfaceId, surfaceId, StringComparison.Ordinal)
            && string.Equals(p.Mount.SectionId ?? p.Section?.Id, sectionId, StringComparison.Ordinal));
        if (tab is not null && tab.Applies(gameId))
        {
            if (shell.IsGameActive && string.Equals(shell.Workspace.GameId, gameId, StringComparison.Ordinal))
            {
                SelectPage(tab.Key);
                return;
            }
            _pendingGameTab = (tab.Key, gameId);
            shell.OpenGame(gameId);
            return;
        }
        if (!shell.SurfaceScreens.Any(entry => string.Equals(entry.Id, surfaceId, StringComparison.Ordinal)))
            return;
        var section = For(SurfaceSlots.GameMenu).FirstOrDefault(p => p.SurfaceId == surfaceId
            && p.Section?.Id == sectionId && Enabled(p))?.Section;
        if (section is null) return;
        if (ActionFor(section, gameId, null) is { } action)
        {
            shell.OpenSurfaceForm(surfaceId, action.Id);
            return;
        }
        if (section.Items.Any(i => i.GameId == gameId && i.TargetId is not null))
        {
            shell.OpenGame(gameId);
            return;
        }
        shell.OpenSection(surfaceId, sectionId, itemId);
    }

    private void Render()
    {
        Populate(Presentation, presentations);
        Populate(SurfaceSlots.Sidebar, sidebar);
        Populate(SurfaceSlots.AppBar, appBar);
        Populate(SurfaceSlots.Game, game);
        RenderGameTabs();
    }

    private void RenderGameTabs()
    {
        ShellPart[] tabs = _gameId is null ? [] : For(SurfaceSlots.GameTab)
            .Where(p => Enabled(p) && p.Section?.Items.Any(i => i.GameId == _gameId
                && (i.TargetId is null || i.TargetId == _targetId)) == true).ToArray();
        var visible = _gameId is not null;
        gameTabBar.IsVisible = visible;
        if (!visible)
        {
            _lastPages = null;
            gameTabs.Children.Clear();
            gameTabHost.Children.Clear();
            gameTabHost.IsVisible = false;
            gameOverview.IsVisible = true;
            return;
        }
        var workspace = shell.Workspace;
        var refreshing = workspace.IsLoadingWorkspace || !workspace.HasLoadedWorkspace;
        var contentAvailable = workspace.HasContent || (refreshing && workspace.IsContent);
        var pages = GameWorkspaceComposer.Pages(workspace.Layout, workspace.HomeLabel,
            contentAvailable, workspace.Categories, tabs.Select(part => new WorkspacePage(part.Key, part.Title)));
        if (shell.PendingInstanceGame == _gameId && workspace.GameId == _gameId && workspace.HasLoadedWorkspace)
        {
            shell.PendingInstanceGame = null;
            if (workspace.NeedsFirstBuild && gameOverview is GameWorkspaceView view)
            {
                _activeGameTab = OverviewTab;
                workspace.Page = OverviewTab;
                view.OpenAdd(false, null);
            }
        }
        if (_openContent && contentAvailable)
        {
            _activeGameTab = "content";
            _openContent = false;
        }
        // Null means the user hasn't picked a page. An explicit choice of the target
        // shelf (empty key) must survive a late content feed and subsequent reloads.
        if (_activeGameTab is not null && !refreshing && !pages.Any(page => page.Key == _activeGameTab))
            _activeGameTab = null;
        var selected = _activeGameTab ?? pages[0].Key;
        if (!refreshing) _activeGameTab = selected;
        workspace.Page = selected;
        if (_lastPages is null || !_lastPages.SequenceEqual(pages))
        {
            _lastPages = pages;
            // A late capability can insert a page. Keep focus and hover on the others.
            for (var i = 0; i < pages.Count; i++)
            {
                var page = pages[i];
                var j = i;
                while (j < gameTabs.Children.Count && !Equals(gameTabs.Children[j].Tag, page.Key)) j++;
                if (j == gameTabs.Children.Count)
                    gameTabs.Children.Insert(i, CreateGameTab(page.Key, page.Title));
                else
                {
                    if (j != i) gameTabs.Children.Move(j, i);
                    ((PageTab)gameTabs.Children[i]).Content = page.Title;
                }
            }
            while (gameTabs.Children.Count > pages.Count)
                gameTabs.Children.RemoveAt(gameTabs.Children.Count - 1);
            _toolsChanged = true;
        }
        if (_toolsChanged)
        {
            _toolsChanged = false;
            if (_targetId is not null && !shell.IsDaemonUnavailable)
            {
                foreach (var tab in tabs)
                    if (tab.Key != selected && !tab.IsCreated && tab.SurfaceId is { } id && tab.Section!.Items.FirstOrDefault(i =>
                        i.GameId == _gameId && i.TargetId == _targetId) is { } item)
                        _ = shell.PrepareTabReadAsync(id, item.Id);
            }
            workspace.InstanceTools = InstanceActions(_targetId).ToArray();
            workspace.Extensions = tabs.Where(part => ActionFor(part.Section!, _gameId!, _targetId) is null)
                .Select(part => new GameDestination(part.Key, part.Title,
                part.Section!.Items.First(i => i.GameId == _gameId && (i.TargetId is null || i.TargetId == _targetId)).Title,
                part.IconKind, new RelayCommand(() => SelectPage(part.Key)))).ToArray();
        }
        foreach (var tab in gameTabs.Children.OfType<PageTab>())
        {
            var key = tab.Tag as string ?? OverviewTab;
            var active = string.Equals(key, selected, StringComparison.Ordinal);
            if (tab.IsActive != active)
                tab.IsActive = active;
            tab.IsTabStop = active;
        }
        var activePart = tabs.FirstOrDefault(t => string.Equals(t.Key, selected, StringComparison.Ordinal));
        if (activePart is null)
        {
            if (gameTabHost.Children.Count > 0)
                gameTabHost.Children.Clear();
            gameTabHost.IsVisible = false;
            gameOverview.IsVisible = true;
            return;
        }
        var content = activePart.Control;
        gameOverview.IsVisible = false;
        gameTabHost.IsVisible = true;
        if (gameTabHost.Children.Count != 1 || !ReferenceEquals(gameTabHost.Children[0], content))
        {
            gameTabHost.Children.Clear();
            gameTabHost.Children.Add(content);
        }
    }

    private PageTab CreateGameTab(string key, string title)
    {
        var tab = new PageTab { Content = title, Tag = key };
        tab.Command = new RelayCommand(() => SelectGameTab(tab));
        return tab;
    }

    private void SelectGameTab(PageTab tab) => SelectPage(tab.Tag as string ?? OverviewTab);

    internal void SelectPage(string key)
    {
        _openContent = false;
        _activeGameTab = key;
        RenderGameTabs();
        gameTabs.Children.OfType<PageTab>().FirstOrDefault(t => t.IsActive)?.BringIntoView();
    }

    private void OnGameTabKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not PageTab)
            return;
        var tabs = gameTabs.Children.OfType<PageTab>().ToArray();
        if (tabs.Length == 0)
            return;
        var current = Array.IndexOf(tabs, e.Source);
        if (current < 0)
            return;
        var next = e.Key switch
        {
            Key.Left => current == 0 ? tabs.Length - 1 : current - 1,
            Key.Right => (current + 1) % tabs.Length,
            Key.Home => 0,
            Key.End => tabs.Length - 1,
            _ => -1,
        };
        if (next < 0)
            return;
        tabs[next].Focus(NavigationMethod.Directional);
        SelectGameTab(tabs[next]);
        e.Handled = true;
    }

    private void Populate(string area, Panel panel)
    {
        var index = 0;
        var actions = 0;
        if (area == SurfaceSlots.AppBar) _overflow.Clear();
        foreach (var part in For(area))
        {
            if (!Enabled(part) || !part.Applies(_gameId)) continue;
            // Never crowd the title bar or displace the recovery menu/window controls.
            if (area == SurfaceSlots.AppBar && part.Control is Button { Command: not null } action
                && action.Classes.Contains("contribution") && ++actions > 2)
            {
                _overflow.Add(part);
                continue;
            }
            var element = part.Control;
            if (index >= panel.Children.Count || panel.Children[index] != element)
            {
                panel.Children.Remove(element);
                panel.Children.Insert(index, element);
            }
            index++;
        }
        while (panel.Children.Count > index) panel.Children.RemoveAt(panel.Children.Count - 1);
    }
}
