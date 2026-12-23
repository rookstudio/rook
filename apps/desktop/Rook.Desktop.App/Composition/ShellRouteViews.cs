using Avalonia.Controls;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;

namespace Rook.Desktop.App.Composition;

/// <summary>Mount once per window. Route switches preserve scroll, selection and focus targets.</summary>
internal sealed class ShellRouteViews
{
    private readonly List<Page> _pages = [];

    internal ShellRouteViews(Panel routes)
    {
        Add(new OverviewView(), shell => shell.Overview, shell => shell.IsOverviewActive);
        Add(new DiscoverView(), shell => shell.Discover, shell => shell.IsDiscoverActive);
        Add(new OperationsView(), shell => shell.Operations, shell => shell.IsOperationsActive);
        Add(new ModulesView(), shell => shell.Modules, shell => shell.IsModulesActive);
        Add(new SettingsView(), shell => shell.Settings, shell => shell.IsSettingsActive);
        Add(new DoctorPageView(), shell => shell, shell => shell.IsDiagnosticsActive);

        void Add(Control view, Func<ShellWindowViewModel, object> context, Func<ShellWindowViewModel, bool> active)
        {
            // The route transition targets direct Panel children; keep the screen context off the wrapper.
            view.DataContext = null;
            var host = new Panel { IsVisible = false, Children = { view } };
            routes.Children.Add(host);
            _pages.Add(new Page(host, view, context, active));
        }
    }

    internal void Attach(ShellWindowViewModel? shell)
    {
        foreach (var page in _pages)
            page.View.DataContext = shell is null ? null : page.Context(shell);
        Refresh(shell);
    }

    internal void Refresh(ShellWindowViewModel? shell)
    {
        foreach (var page in _pages)
        {
            var visible = shell is not null && page.Active(shell);
            if (page.Host.IsVisible != visible) page.Host.IsVisible = visible;
        }
    }

    private sealed record Page(Panel Host, Control View, Func<ShellWindowViewModel, object> Context,
        Func<ShellWindowViewModel, bool> Active);
}
