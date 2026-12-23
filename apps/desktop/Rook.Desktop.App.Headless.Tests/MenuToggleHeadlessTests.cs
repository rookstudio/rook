using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class MenuToggleHeadlessTests
{
    private static void Click(TopLevel topLevel, Control control, MouseButton button = MouseButton.Left) =>
        ClickAt(topLevel, control, new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), button);

    private static void ClickAt(TopLevel topLevel, Control control, Point local, MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(local, topLevel)
            ?? throw new InvalidOperationException("The control is not connected to the test window.");
        topLevel.MouseMove(point);
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static Button ButtonByTip(Window window, string tip) =>
        window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && ToolTip.GetTip(button) as string == tip);

    [AvaloniaFact]
    public async Task Shell_menu_button_toggles_closed_and_next_click_reopens()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        await host.PumpAsync();
        var window = host.Window!;
        var button = ButtonByTip(window, "More options");
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));

        Click(window, button);
        await host.PumpUntilAsync(() => openings.Count == 1 && openings[0].IsOpen);
        Click(window, button);
        await host.PumpUntilAsync(() => openings.Count == 1 && !openings[0].IsOpen);
        openings.Should().ContainSingle();
        Click(window, button);
        await host.PumpUntilAsync(() => openings.Count == 2 && openings[1].IsOpen);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await host.PumpUntilAsync(() => !openings[1].IsOpen);
        Click(window, button);
        await host.PumpUntilAsync(() => openings.Count == 3 && openings[2].IsOpen);
    }

    [AvaloniaFact]
    public async Task Library_menu_buttons_toggle_and_opening_another_button_replaces_the_menu()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        await host.PumpAsync();
        var window = host.Window!;
        var sort = ButtonByTip(window, "Sort games");
        var filters = ButtonByTip(window, "Source and status");
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));

        Click(window, sort);
        await host.PumpUntilAsync(() => openings.Count == 1 && openings[0].IsOpen);
        Click(window, sort);
        await host.PumpUntilAsync(() => openings.Count == 1 && !openings[0].IsOpen);
        openings.Should().ContainSingle();
        Click(window, sort);
        await host.PumpUntilAsync(() => openings.Count == 2 && openings[1].IsOpen);

        var sortMenu = openings[1];
        Click(window, filters);
        await host.PumpUntilAsync(() => openings.Count == 3 && openings[2].IsOpen && !sortMenu.IsOpen);
        Click(window, filters);
        await host.PumpUntilAsync(() => openings.Count == 3 && !openings[2].IsOpen);
        openings.Should().HaveCount(3);
    }

    [AvaloniaFact]
    public async Task Play_action_button_toggles_closed_without_leaving_hints_active()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        await host.PumpAsync();
        var window = host.Window!;
        var more = window.PresentationPage.FindControl<Button>("More")!;
        var selectHint = window.PresentationPage.FindControl<StackPanel>("SelectHint")!;
        var acceptHint = window.PresentationPage.FindControl<StackPanel>("AcceptHint")!;
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));

        Click(window, more);
        await host.PumpUntilAsync(() => openings.Count == 1 && openings[0].IsOpen);
        selectHint.IsVisible.Should().BeTrue();
        Click(window, more);
        await host.PumpUntilAsync(() => openings.Count == 1 && !openings[0].IsOpen);
        openings.Should().ContainSingle();
        selectHint.IsVisible.Should().BeFalse();
        acceptHint.IsVisible.Should().BeTrue();
        Click(window, more);
        await host.PumpUntilAsync(() => openings.Count == 2 && openings[1].IsOpen);
        selectHint.IsVisible.Should().BeTrue();
    }

    [AvaloniaFact]
    public void External_surface_menu_with_separate_highlight_toggles_and_preserves_right_click()
    {
        var target = new Button { Content = "Filter", Width = 120, Height = 36 };
        var other = new Button { Content = "Other", Width = 120, Height = 36 };
        var highlight = new Border { Child = target };
        var panel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 200,
            Children = { highlight, other },
        };
        var window = new Window { Width = 560, Height = 260, Content = panel };
        static ContextMenu Build(string label)
        {
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = label });
            return menu;
        }
        target.Click += (_, _) => DesktopMenu.Show(Build("filter"), target, highlight: highlight);
        target.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            DesktopMenu.Show(Build("context"), target, pointer: true, highlight: highlight);
        };
        other.Click += (_, _) => DesktopMenu.Show(Build("other"), other);
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));

        window.Show();
        try
        {
            Pump(window);
            Click(window, target);
            openings.Should().ContainSingle();
            openings[0].IsOpen.Should().BeTrue();
            highlight.Classes.Contains("menuOpen").Should().BeTrue();

            Click(window, target);
            openings.Should().ContainSingle();
            openings[0].IsOpen.Should().BeFalse();
            highlight.Classes.Contains("menuOpen").Should().BeFalse();

            Click(window, target);
            openings.Should().HaveCount(2);
            openings[1].IsOpen.Should().BeTrue();

            Click(window, target, MouseButton.Right);
            openings.Should().HaveCount(3);
            openings[1].IsOpen.Should().BeFalse();
            openings[2].IsOpen.Should().BeTrue();

            ClickAt(window, target, new Point(10, 10), MouseButton.Right);
            openings.Should().HaveCount(4);
            openings[3].IsOpen.Should().BeTrue();

            Click(window, other);
            openings.Should().HaveCount(5);
            var otherMenu = openings[4];
            openings[3].IsOpen.Should().BeFalse();
            otherMenu.IsOpen.Should().BeTrue();

            Click(window, other);
            openings.Should().HaveCount(5);
            otherMenu.IsOpen.Should().BeFalse();

            Click(window, other);
            openings.Should().HaveCount(6);
            openings[5].IsOpen.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }
}
