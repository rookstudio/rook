using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Re.Product;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Composition;

internal interface IShellModule
{
    void Register(ShellLayout layout);
}

// Only the desktop composition root can supply a control factory or require a placement.
// Providers cross the daemon as SurfaceMount data and use the host's SurfaceModule adapter.
internal sealed class ShellPart(string key, SurfaceMount mount, Func<Control> create,
    bool required, SurfaceSection? games)
{
    private Control? _control;
    internal string Key => key;
    internal SurfaceMount Mount => mount;
    internal string Title => mount.Title!;
    internal bool Required => required;
    internal string Area => mount.Slot == SurfaceSlots.Group ? SurfaceSlots.Sidebar : mount.Slot;
    internal Control Control => _control ??= create();
    internal bool Applies(string? gameId) => games is null || (gameId is not null && games.Items.Any(i => i.GameId == gameId));
}

internal sealed class ShellLayout(ShellWindowViewModel shell, Panel sidebar, Panel appBar, Panel game, Panel presentations)
{
    internal const string Presentation = "presentation";
    private readonly List<ShellPart> _parts = [];
    private int _builtIns;
    private IReadOnlyList<SurfaceNavItem>? _screens;
    private string? _gameId;
    private readonly List<ShellPart> _overflow = [];
    internal IReadOnlyList<ShellPart> Overflow => _overflow;
    internal ShellWindowViewModel Shell => shell;

    internal void Install(params IShellModule[] modules)
    {
        foreach (var module in modules)
            module.Register(this);
        _builtIns = _parts.Count;
        Refresh();
    }

    internal void Register(string owner, SurfaceMount mount, Func<Control> create, bool required = false,
        SurfaceSection? games = null) => _parts.Add(new ShellPart($"{owner}/{mount.Id}", mount, create, required, games));

    internal void Template(string owner, SurfaceMount mount, bool required = false)
    {
        var resources = mount.Slot == SurfaceSlots.AppBar ? appBar.Resources : sidebar.Resources;
        Register(owner, mount, () => ((IDataTemplate)resources[mount.Id]!).Build(shell)!, required);
    }

    internal void Refresh()
    {
        var currentGame = shell.IsGameActive ? shell.Workspace.GameId : null;
        if (!ReferenceEquals(_screens, shell.SurfaceScreens))
        {
            _screens = shell.SurfaceScreens;
            _parts.RemoveRange(_builtIns, _parts.Count - _builtIns);
            foreach (var screen in _screens)
                new SurfaceModule(screen).Register(this);
            _gameId = currentGame;
            Render();
        }
        else if (_gameId != currentGame)
        {
            _gameId = currentGame;
            Populate(SurfaceSlots.Game, game);
        }
    }

    internal IEnumerable<ShellPart> For(string area)
    {
        var order = shell.Library.LayoutPreferences.PlacementOrder;
        return _parts.Where(p => p.Area == area).OrderBy(p =>
        {
            var index = Array.IndexOf(order, p.Key);
            return index < 0 ? int.MaxValue : index;
        }).ThenBy(p => p.Mount.Order);
    }

    internal bool Enabled(ShellPart part) => part.Required ||
        shell.Library.LayoutPreferences.VisibilityOverrides.Contains(part.Key) == part.Mount.HiddenByDefault;

    internal void Toggle(ShellPart part)
    {
        if (part.Required) return;
        var prefs = shell.Library.LayoutPreferences;
        var overrides = prefs.VisibilityOverrides;
        shell.Library.CustomizeLayout(overrides.Contains(part.Key)
            ? overrides.Where(key => key != part.Key).ToArray() : [.. overrides, part.Key], prefs.PlacementOrder);
        Render();
    }

    internal void Move(ShellPart part, int delta)
    {
        var keys = For(part.Area).Select(p => p.Key).ToArray();
        var index = Array.IndexOf(keys, part.Key);
        if (index < 0 || index + delta < 0 || index + delta >= keys.Length) return;
        (keys[index], keys[index + delta]) = (keys[index + delta], keys[index]);
        var prefs = shell.Library.LayoutPreferences;
        // Keep positions belonging to unavailable providers and other areas.
        var order = prefs.PlacementOrder.ToList();
        var next = 0;
        for (var i = 0; i < order.Count; i++)
            if (keys.Contains(order[i])) order[i] = keys[next++];
        while (next < keys.Length) order.Add(keys[next++]);
        shell.Library.CustomizeLayout(prefs.VisibilityOverrides, order.ToArray());
        Render();
    }

    internal void Reset()
    {
        shell.Library.ResetLayout();
        // Recreate provider groups to apply their expanded state as well as their order.
        _screens = null;
        Refresh();
    }

    private void Render()
    {
        Populate(Presentation, presentations);
        Populate(SurfaceSlots.Sidebar, sidebar);
        Populate(SurfaceSlots.AppBar, appBar);
        Populate(SurfaceSlots.Game, game);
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
