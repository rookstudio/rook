using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Composition;

/// <summary>Adapts the shell's presentation session into its required stage and navigation
/// placements plus optional toolbar affordances. The host knows only the SDK contract, never a
/// concrete presentation implementation.</summary>
internal sealed class PresentationModule : IShellModule
{
    private readonly ShellWindowViewModel _shell;

    internal PresentationModule(ShellWindowViewModel shell)
    {
        _shell = shell;
        var presentation = shell.Presentation;
        Page = presentation.CreateView();
        Page.Name = "PresentationPage";
        Page.IsVisible = false;
        Link = new NavigationItem { Content = presentation.Title, Icon = presentation.Icon };
    }

    internal PresentationView Page { get; }
    internal NavigationItem Link { get; }

    public void Register(ShellLayout layout)
    {
        var presentation = _shell.Presentation;
        Link.Command = layout.Shell.NavigatePlayCommand;
        layout.Register(presentation.Id, new("stage", ShellLayout.Presentation) { Title = presentation.Title }, () => Page, required: true);
        layout.Register(presentation.Id, new("open", SurfaceSlots.Sidebar) { Title = presentation.Title, Order = 100 }, () => Link, required: true);
        layout.Template(presentation.Id, new("PresentationSwitch", SurfaceSlots.AppBar) { Title = "Switch presentation", Order = 100 });
        layout.Template(presentation.Id, new("CouchSwitch", SurfaceSlots.AppBar) { Title = "Couch mode", Order = 200 });
    }

    internal void Activate(bool active) => Page.IsVisible = Link.IsCurrent = active;
}

internal sealed class PlacementModule(string owner, IReadOnlyList<SurfaceMount> mounts, IDesktopPlacements provider, string requiredId) : IShellModule
{
    public void Register(ShellLayout layout)
    {
        foreach (var mount in mounts)
            layout.Register(owner, mount, () => provider.CreatePlacement(mount)
                ?? throw new InvalidOperationException($"Placement '{owner}/{mount.Id}' is unavailable."),
                required: mount.Id == requiredId);
    }
}

internal sealed class ToolsModule : IShellModule
{
    public void Register(ShellLayout layout)
    {
        layout.Template("tools", new("ModuleManager", SurfaceSlots.Sidebar) { Title = "Manage modules", Order = 900, HiddenByDefault = true });
        layout.Template("tools", new("Appearance", SurfaceSlots.AppBar) { Title = "Appearance", Order = 800 });
        layout.Template("tools", new("Operations", SurfaceSlots.AppBar) { Title = "Operations", Order = 900 });
    }
}
