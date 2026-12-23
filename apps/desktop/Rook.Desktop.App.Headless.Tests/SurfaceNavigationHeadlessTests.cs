using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class SurfaceNavigationHeadlessTests
{
    [AvaloniaFact]
    public async Task Ordinary_surface_is_dynamically_navigable_and_opens_game_with_keyboard_and_gamepad()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var screen = SurfaceTestData.Surface(
            "gallery.extensions",
            "Extensions",
            new SurfaceSection[]
            {
                SurfaceTestData.Section(
                    "tools",
                    "Tools",
                    SurfaceTestData.Item("open", "Open Test Game", "Opens the existing workspace", "eco:test"),
                    SurfaceTestData.Item("info", "Informational", "No game target")),
            });
        var unsupported = SurfaceTestData.Surface("future.screen", "Future", version: 2);
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: new[] { screen, unsupported }));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive
                && host.ViewModel.Library.HasLoaded
                && host.ViewModel.SurfaceScreens.Count == 1);

        host.ViewModel.SurfaceScreens.Select(item => item.Id).Should().Equal("gallery.extensions");
        host.ViewModel.SurfaceScreens.Select(item => item.Title).Should().Equal("Extensions");
        host.ViewModel.CatalogSurface.Should().BeNull();
        var window = host.Window!;
        var link = window.GetVisualDescendants().OfType<NavigationItem>()
            .Single(item => item.Content as string == "Extensions");
        link.IsCurrent.Should().BeFalse();

        link.Command!.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive
                && host.ViewModel.Surface.SurfaceId == "gallery.extensions"
                && host.ViewModel.Surface.Sections.Count == 1
                && host.ViewModel.Surface.SelectedItem?.Id == "open");

        link.IsCurrent.Should().BeTrue();
        host.ViewModel.ErrorBanner.Should().BeNull();
        var page = window.FindControl<SurfaceView>("SurfacePage")!;
        page.IsEffectivelyVisible.Should().BeTrue();
        var texts = page.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.IsEffectivelyVisible)
            .Select(block => block.Text ?? string.Empty)
            .ToArray();
        texts.Should().Contain("Extensions");
        texts.Should().Contain("Tools");
        texts.Should().Contain("Open Test Game");
        texts.Should().Contain("Informational");

        page.Focus();
        await host.PumpAsync();
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        await host.PumpAsync();
        host.ViewModel.Surface.SelectedItem!.Id.Should().Be("info");
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        await host.PumpAsync();
        host.ViewModel.Surface.SelectedItem!.Id.Should().Be("open");

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        host.ViewModel.ParentShelf.Should().Be("Extensions");
        host.ViewModel.BackCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive
                && host.ViewModel.Surface.SurfaceId == "gallery.extensions");
        host.ViewModel.Surface.SelectedItem!.Id.Should().Be("open");

        window.HandlePad(PadKey.Right);
        host.ViewModel.Surface.SelectedItem!.Id.Should().Be("info");
        window.HandlePad(PadKey.Left);
        host.ViewModel.Surface.SelectedItem!.Id.Should().Be("open");
        window.HandlePad(PadKey.Accept);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);

        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        host.ViewModel.Workspace.GameId.Should().Be("eco:test");
        host.ViewModel.ParentShelf.Should().Be("Extensions");

        window.HandlePad(PadKey.Back);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive
                && host.ViewModel.Surface.SurfaceId == "gallery.extensions");
        host.ViewModel.ParentShelf.Should().Be("Extensions");
        host.ViewModel.Surface.SelectedItem!.Id.Should().Be("open");

        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive && host.ViewModel.IsPlayMode);
        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive
                && host.ViewModel.IsPlayMode
                && !host.ViewModel.IsPlayActive);
        host.ViewModel.BackCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive && host.ViewModel.IsPlayMode);
        host.ViewModel.Surface.SelectedItem!.Id.Should().Be("open");
    }

    [AvaloniaFact]
    public async Task Catalog_surface_sections_render_in_library_and_presentation_mode_toggle_retains_play_selection()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var catalog = SurfaceTestData.Catalog(
            "library.catalog",
            "Catalog",
            new[] { SurfaceTestData.Game("entry:test", "eco:test", "Test Game") },
            collections: new[] { SurfaceTestData.Collection("Featured", "entry:test") },
            sections: new SurfaceSection[]
            {
                SurfaceTestData.Section(
                    "featured",
                    "Featured",
                    SurfaceTestData.Item("featured-open", "Open Test Game", gameId: "eco:test")),
            });
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: new[] { catalog }));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive
                && host.ViewModel.Library.HasLoaded
                && host.ViewModel.CatalogSections.HasSections);

        host.ViewModel.HasCatalogSurface.Should().BeTrue();
        host.ViewModel.CatalogSurface!.Id.Should().Be("library.catalog");
        host.ViewModel.SurfaceScreens.Should().BeEmpty(
            "the catalog role maps to Library/Play instead of a standalone dynamic screen");
        var window = host.Window!;
        var sectionsView = window.GetVisualDescendants().OfType<SurfaceSectionsView>()
            .Single(view => view.IsEffectivelyVisible);
        var sectionTexts = sectionsView.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.IsEffectivelyVisible)
            .Select(block => block.Text ?? string.Empty)
            .ToArray();
        sectionTexts.Should().Contain("Featured");
        sectionTexts.Should().Contain("Open Test Game");

        host.ViewModel.CatalogSections.Items.Single(item => item.Id == "featured-open")
            .ActivateCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        host.ViewModel.BackCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive);

        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        var selected = host.PlayModel().Current;
        selected.Should().NotBeNull();
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.ViewModel.IsDesktopMode.Should().BeFalse();
        host.ViewModel.PresentationMode.Should().Be(ShellPresentationModes.Play);
        host.ViewModel.IsLibraryRouteActive.Should().BeTrue();
        host.ViewModel.CanGoBack.Should().BeFalse("entering Play shelf is presentation state, not a history entry");
        window.FindControl<Border>("Rail")!.IsVisible.Should().BeTrue();
        window.FindControl<Border>("AppBar")!.IsVisible.Should().BeTrue();
        window.WindowState.Should().NotBe(WindowState.FullScreen);
        host.ViewModel.IsCatalogModeAvailable.Should().BeTrue();
        host.ViewModel.CatalogModeLabel.Should().Be("Manage library");

        host.ViewModel.ToggleCatalogModeCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        host.ViewModel.IsPlayMode.Should().BeTrue("managing the library does not force exit from Play mode");
        host.ViewModel.IsPlayActive.Should().BeFalse();
        host.PlayModel().Current.Should().BeSameAs(selected);
        host.ViewModel.CatalogModeLabel.Should().Be("Presentation");
        host.ViewModel.CanGoBack.Should().BeFalse("management preserves the same route without a history entry");

        host.ViewModel.ToggleCatalogModeCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive);
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.ViewModel.CanGoBack.Should().BeFalse();
        host.ViewModel.NavigateSettingsCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSettingsActivation,
            () => host.ViewModel.IsSettingsActive && host.ViewModel.Settings.HasLoaded);
        host.ViewModel.IsPlayMode.Should().BeTrue("other screens are accessible without exiting Play mode");
        host.ViewModel.IsPlayActive.Should().BeFalse();
        host.ViewModel.IsLibraryActive.Should().BeFalse();
        host.PlayModel().Current.Should().BeSameAs(selected);

        host.ViewModel.BackCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive);
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.PlayModel().Current!.Key.Should().Be(selected!.Key);
    }

    [AvaloniaFact]
    public async Task Removing_surface_from_refreshed_catalog_falls_back_to_overview_with_diagnostic()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var screen = SurfaceTestData.Surface(
            "gallery.extensions",
            "Extensions",
            new SurfaceSection[]
            {
                SurfaceTestData.Section(
                    "tools",
                    "Tools",
                    SurfaceTestData.Item("open", "Open Test Game", gameId: "eco:test")),
            });
        var surfaces = new List<ModuleSurface> { screen };
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: surfaces.ToArray()));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive
                && host.ViewModel.Library.HasLoaded
                && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive && host.ViewModel.Surface.Sections.Count == 1);

        surfaces.Clear();
        await host.ViewModel.RefreshCurrentRouteAsync();
        await host.AwaitProjectedAsync(
            host.Shell.LastOverviewActivation,
            () => host.ViewModel.IsOverviewActive
                && host.ViewModel.ErrorBanner?.Code == DesktopErrorCodes.RouteSurfaceMissing);

        host.Shell.CurrentRoute.Should().Be(new OverviewRoute());
        host.ViewModel.IsSurfaceActive.Should().BeFalse();
        host.ViewModel.SurfaceScreens.Should().BeEmpty();
        host.ViewModel.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteSurfaceMissing);
        host.Shell.ErrorBanner!.Details["surfaceId"].Should().Be("gallery.extensions");
        host.Window!.FindControl<SurfaceView>("SurfacePage")!.IsEffectivelyVisible.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Surface_rows_stay_opaque_on_hover_press_drag_out_release_and_keyboard_focus()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var screen = SurfaceTestData.Surface("gallery.extensions", "Extensions",
            [SurfaceTestData.Section("tools", "Tools",
                SurfaceTestData.Item("open", "Open Test Game", "Open", "eco:test"),
                SurfaceTestData.Item("info", "Informational", "No game target"))]);
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: new[] { screen }));
        var previousTheme = Application.Current!.RequestedThemeVariant;
        await using var host = await UiTestHost.CreateAsync(api);
        try
        {
            await host.PumpUntilAsync(() => host.ViewModel.SurfaceScreens.Count == 1);
            host.ViewModel.SurfaceScreens[0].Open.Execute(null);
            await host.PumpUntilAsync(() => host.ViewModel.IsSurfaceActive && host.ViewModel.Surface.SelectedItem?.Id == "open");

            await host.ViewModel.SetThemeAsync("dark");
            await host.PumpAsync();

            var window = host.Window!;
            var sectionsView = window.GetVisualDescendants().OfType<SurfaceSectionsView>()
                .Single(view => view.IsEffectivelyVisible);
            var buttons = sectionsView.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("surfaceItem"))
                .ToArray();
            var selected = buttons.Single(button => button.Classes.Contains("selected"));
            var unselected = buttons.Single(button => !button.Classes.Contains("selected"));

            ContentPresenter Presenter(Button button) =>
                button.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(presenter => presenter.Name == "PART_ContentPresenter");
            Color Background(Button button) =>
                ((ISolidColorBrush)Presenter(button).Background!).Color;
            Color Border(Button button) =>
                ((ISolidColorBrush)Presenter(button).BorderBrush!).Color;
            Color TokenColor(string key)
            {
                Application.Current!.TryFindResource(key, ThemeVariant.Dark, out var value).Should().BeTrue();
                return ((ISolidColorBrush)value!).Color;
            }

            var surface = TokenColor("RespectSurfaceBrush");
            var alt = TokenColor("RespectSurfaceAltBrush");
            var accent = TokenColor("RespectAccentBrush");
            alt.A.Should().Be((byte)0xFF);

            void Hover(Button button)
            {
                var center = button.TranslatePoint(new Rect(button.Bounds.Size).Center, window)!.Value;
                window.MouseMove(center);
            }

            Hover(selected);
            await host.PumpUntilAsync(() => selected.IsPointerOver);
            Background(selected).Should().Be(alt);
            Border(selected).Should().Be(accent);

            Hover(unselected);
            await host.PumpUntilAsync(() => unselected.IsPointerOver && !selected.IsPointerOver);
            Background(unselected).Should().Be(alt);

            var down = unselected.TranslatePoint(new Rect(unselected.Bounds.Size).Center, window)!.Value;
            var outside = new Point(5, 5);
            window.MouseDown(down, MouseButton.Left);
            await host.PumpUntilAsync(() => unselected.IsPressed);
            Background(unselected).Should().Be(alt);
            window.MouseMove(outside);
            await host.PumpAsync();
            Background(unselected).Should().BeOneOf(surface, alt);
            window.MouseUp(outside, MouseButton.Left);
            window.MouseMove(outside);
            await host.PumpUntilAsync(() => !unselected.IsPressed && !unselected.IsPointerOver && !selected.IsPointerOver);
            Background(unselected).Should().Be(surface);
            unselected.IsEnabled = false;
            Hover(unselected);
            await host.PumpAsync();
            Background(unselected).Should().Be(surface);

            selected.Focus(NavigationMethod.Tab);
            await host.PumpAsync();
            selected.IsFocused.Should().BeTrue();
            Hover(selected);
            await host.PumpUntilAsync(() => selected.IsPointerOver);
            Background(selected).Should().Be(alt);
            Border(selected).Should().Be(accent);
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = previousTheme;
        }
    }
}
