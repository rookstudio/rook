using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product.Api;
using Respect.Avalonia.UI;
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

    private static GameCard Game(string id, string name, long seconds = 0, int? daysAgo = null)
    {
        var card = WorkspaceTestData.Card(id, name);
        if (daysAgo is not { } days)
            return card;
        return card with
        {
            Stats = new(
                id, seconds, 1,
                WorkspaceTestData.At.AddDays(-days - 1), WorkspaceTestData.At.AddDays(-days),
                seconds, seconds, [], false, 0),
        };
    }

    private static void UseGames(ScriptedApplicationApi api, params GameCard[] cards)
    {
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot(
            cards,
            accounts: [WorkspaceTestData.Account("acct-1", selected: true)],
            selectedAccountId: "acct-1"));
    }

    private static async Task<UiTestHost> OpenLibraryAsync(ScriptedApplicationApi api)
    {
        var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        await host.PumpAsync();
        return host;
    }

    private static async Task<ContextMenu> OpenMenuAsync(
        UiTestHost host, Button trigger, List<ContextMenu> openings)
    {
        var before = openings.Count;
        Click(host.Window!, trigger);
        await host.PumpUntilAsync(() => openings.Count == before + 1 && openings[^1].IsOpen);
        return openings[^1];
    }

    private static async Task CloseMenuAsync(UiTestHost host, ContextMenu menu)
    {
        menu.Close();
        await host.PumpAsync();
    }

    private static MenuItem ActionItem(ContextMenu menu, string title) =>
        menu.Items.OfType<MenuItem>().Single(item => item.Header as string == title);

    private static string[] ActionHeaders(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>().Select(item => item.Header as string).OfType<string>().ToArray();

    private static string[] SectionHeaders(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>().Select(item => item.Header).OfType<TextBlock>()
            .Select(text => text.Text).OfType<string>().ToArray();

    private static void AssertIcon(MenuItem item, GlyphKind kind) =>
        item.Icon.Should().BeOfType<Glyph>().Which.Kind.Should().Be(kind);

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

    [AvaloniaFact]
    public async Task View_menu_shows_current_ticks_tooltips_and_toggles_each_setting()
    {
        var api = new ScriptedApplicationApi();
        UseGames(api,
            Game("eco:one", "Alpha", 3600, 1),
            Game("eco:two", "Beta", 7200, 2),
            Game("eco:three", "Gamma"));
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        var library = host.ViewModel.Library;
        var trigger = ButtonByTip(window, "View options");
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));

        var menu = await OpenMenuAsync(host, trigger, openings);
        SectionHeaders(menu).Should().Equal("SPACING", "COVERS");
        ActionHeaders(menu).Should().Equal("Compact spacing", "Captions below covers", "Highlight recent games");
        var compact = ActionItem(menu, "Compact spacing");
        var captions = ActionItem(menu, "Captions below covers");
        var highlight = ActionItem(menu, "Highlight recent games");
        AssertIcon(compact, GlyphKind.List);
        AssertIcon(captions, GlyphKind.Portrait);
        AssertIcon(highlight, GlyphKind.Shelf);
        compact.IsEnabled.Should().BeTrue();
        captions.IsEnabled.Should().BeTrue();
        highlight.IsEnabled.Should().BeTrue();
        compact.IsChecked.Should().BeFalse();
        captions.IsChecked.Should().BeFalse();
        highlight.IsChecked.Should().BeTrue();
        ToolTip.GetTip(captions).Should().Be("Applies to grid and poster views.");
        ToolTip.GetTip(highlight).Should().Be("Groups the grid when sorted by most recent, without filters.");

        compact.Command!.Execute(null);
        captions.Command!.Execute(null);
        highlight.Command!.Execute(null);
        await host.PumpAsync();
        library.Dense.Should().BeTrue();
        library.CaptionsBelow.Should().BeTrue();
        library.HighlightRecent.Should().BeFalse();
        library.LayoutPreferences.Dense.Should().BeTrue();
        library.LayoutPreferences.CaptionsBelow.Should().BeTrue();
        library.LayoutPreferences.FlatGrid.Should().BeTrue();
        await CloseMenuAsync(host, menu);

        menu = await OpenMenuAsync(host, trigger, openings);
        ActionItem(menu, "Compact spacing").IsChecked.Should().BeTrue();
        ActionItem(menu, "Captions below covers").IsChecked.Should().BeTrue();
        ActionItem(menu, "Highlight recent games").IsChecked.Should().BeFalse();
        ActionItem(menu, "Highlight recent games").Command!.Execute(null);
        await host.PumpAsync();
        library.HighlightRecent.Should().BeTrue();
        library.LayoutPreferences.FlatGrid.Should().BeFalse();
        await CloseMenuAsync(host, menu);
    }

    [AvaloniaFact]
    public async Task View_menu_keeps_all_settings_editable_in_list_and_recently_played_views()
    {
        var api = new ScriptedApplicationApi();
        UseGames(api,
            Game("eco:one", "Alpha", 3600, 1),
            Game("eco:two", "Beta", 7200, 2),
            Game("eco:three", "Gamma"));
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        var library = host.ViewModel.Library;
        var trigger = ButtonByTip(window, "View options");
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));

        library.IsGrid.Should().BeTrue();
        library.CanHighlight.Should().BeTrue();
        library.LayoutCommand.Execute("list");
        await host.PumpAsync();
        library.IsList.Should().BeTrue();
        library.CanHighlight.Should().BeFalse();

        var menu = await OpenMenuAsync(host, trigger, openings);
        ActionHeaders(menu).Should().Equal("Compact spacing", "Captions below covers", "Highlight recent games");
        ToolTip.GetTip(ActionItem(menu, "Captions below covers")).Should().Be("Applies to grid and poster views.");
        ToolTip.GetTip(ActionItem(menu, "Highlight recent games"))
            .Should().Be("Groups the grid when sorted by most recent, without filters.");
        ActionItem(menu, "Compact spacing").IsChecked.Should().BeFalse();
        ActionItem(menu, "Captions below covers").IsChecked.Should().BeFalse();
        ActionItem(menu, "Highlight recent games").IsChecked.Should().BeTrue();
        ActionItem(menu, "Compact spacing").Command!.Execute(null);
        ActionItem(menu, "Captions below covers").Command!.Execute(null);
        ActionItem(menu, "Highlight recent games").Command!.Execute(null);
        await host.PumpAsync();
        library.Dense.Should().BeTrue();
        library.CaptionsBelow.Should().BeTrue();
        library.HighlightRecent.Should().BeFalse();
        library.LayoutPreferences.Dense.Should().BeTrue();
        library.LayoutPreferences.CaptionsBelow.Should().BeTrue();
        library.LayoutPreferences.FlatGrid.Should().BeTrue();
        await CloseMenuAsync(host, menu);

        library.LayoutCommand.Execute("grid");
        await host.PumpAsync();
        library.IsGrid.Should().BeTrue();
        library.CanHighlight.Should().BeTrue();
        library.SelectScopeCommand.Execute("recent");
        await host.PumpAsync();
        library.IsGrid.Should().BeTrue();
        library.RecentSelected.Should().BeTrue();
        library.CanHighlight.Should().BeFalse();
        menu = await OpenMenuAsync(host, trigger, openings);
        ActionHeaders(menu).Should().Equal("Compact spacing", "Captions below covers", "Highlight recent games");
        ActionItem(menu, "Compact spacing").IsChecked.Should().BeTrue();
        ActionItem(menu, "Captions below covers").IsChecked.Should().BeTrue();
        ActionItem(menu, "Highlight recent games").IsChecked.Should().BeFalse();
        ActionItem(menu, "Compact spacing").Command!.Execute(null);
        ActionItem(menu, "Highlight recent games").Command!.Execute(null);
        await host.PumpAsync();
        library.Dense.Should().BeFalse();
        library.HighlightRecent.Should().BeTrue();
        library.LayoutPreferences.Dense.Should().BeFalse();
        library.LayoutPreferences.FlatGrid.Should().BeFalse();
        await CloseMenuAsync(host, menu);
    }

    [AvaloniaFact]
    public async Task Highlight_recent_applicability_requires_grid_recent_descending_all_games_without_filters()
    {
        var api = new ScriptedApplicationApi();
        UseGames(api,
            Game("eco:one", "Alpha", 3600, 3),
            Game("eco:two", "Beta", 7200, 1),
            Game("eco:three", "Gamma"));
        await using var host = await OpenLibraryAsync(api);
        var library = host.ViewModel.Library;
        library.LayoutCommand.Execute("grid");
        await host.PumpAsync();

        library.CanHighlight.Should().BeTrue();
        library.HighlightCount.Should().Be(2);

        library.SetFilter("ready");
        await host.PumpAsync();
        library.Filtered.Should().BeTrue();
        library.CanHighlight.Should().BeFalse();
        library.HighlightCount.Should().Be(0);
        library.ClearRefinements();
        library.CanHighlight.Should().BeTrue();

        library.SetSource("test");
        await host.PumpAsync();
        library.Filtered.Should().BeTrue();
        library.CanHighlight.Should().BeFalse();
        library.SetSource(null);
        library.CanHighlight.Should().BeTrue();

        library.SetSort("recent", false);
        await host.PumpAsync();
        library.Ascending.Should().BeTrue();
        library.CanHighlight.Should().BeFalse();
        library.HighlightCount.Should().Be(0);
        library.SetSort("recent", true);
        library.CanHighlight.Should().BeTrue();

        library.SetSort("time", true);
        await host.PumpAsync();
        library.CanHighlight.Should().BeFalse();
        library.SetSort("recent", true);
        library.CanHighlight.Should().BeTrue();

        library.SetAvailability("local");
        await host.PumpAsync();
        library.AllStates.Should().BeFalse();
        library.CanHighlight.Should().BeFalse();
        library.SetAvailability("all");
        library.CanHighlight.Should().BeTrue();

        library.LayoutCommand.Execute("portrait");
        await host.PumpAsync();
        library.IsPortrait.Should().BeTrue();
        library.CanHighlight.Should().BeFalse();
        library.LayoutCommand.Execute("list");
        await host.PumpAsync();
        library.CanHighlight.Should().BeFalse();
        library.LayoutCommand.Execute("grid");
        await host.PumpAsync();
        library.CanHighlight.Should().BeTrue();
        library.HighlightCount.Should().Be(2);
    }

    [AvaloniaFact]
    public async Task Sort_menu_offers_only_key_and_explicit_direction_choices_across_layouts()
    {
        var api = new ScriptedApplicationApi();
        UseGames(api,
            Game("eco:one", "Alpha", 3600, 3),
            Game("eco:two", "Beta", 7200, 1),
            Game("eco:three", "Gamma"));
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        var library = host.ViewModel.Library;
        string[] Names() => library.InstalledGames.Select(row => row.DisplayName).ToArray();
        library.Sort.Should().Be("recent");
        library.Descending.Should().BeTrue();
        Names().Should().Equal("Beta", "Alpha", "Gamma");
        var trigger = ButtonByTip(window, "Sort games");
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));

        var menu = await OpenMenuAsync(host, trigger, openings);
        SectionHeaders(menu).Should().Equal("SORT BY");
        ActionHeaders(menu).Should().Equal("Recent", "Name", "Play time", "Ascending", "Descending");
        ActionHeaders(menu).Should().NotContain("Compact spacing");
        ActionHeaders(menu).Should().NotContain("Captions below covers");
        ActionHeaders(menu).Should().NotContain("Highlight recent games");
        AssertIcon(ActionItem(menu, "Recent"), GlyphKind.Clock);
        AssertIcon(ActionItem(menu, "Name"), GlyphKind.Library);
        AssertIcon(ActionItem(menu, "Play time"), GlyphKind.Timer);
        AssertIcon(ActionItem(menu, "Ascending"), GlyphKind.Sort);
        AssertIcon(ActionItem(menu, "Descending"), GlyphKind.Sort);
        ActionItem(menu, "Recent").IsChecked.Should().BeTrue();
        ActionItem(menu, "Name").IsChecked.Should().BeFalse();
        ActionItem(menu, "Play time").IsChecked.Should().BeFalse();
        ActionItem(menu, "Ascending").IsChecked.Should().BeFalse();
        ActionItem(menu, "Descending").IsChecked.Should().BeTrue();

        ActionItem(menu, "Ascending").Command!.Execute(null);
        await host.PumpAsync();
        library.Ascending.Should().BeTrue();
        library.Descending.Should().BeFalse();
        library.LayoutPreferences.Descending.Should().BeFalse();
        Names().Should().Equal("Gamma", "Alpha", "Beta");
        await CloseMenuAsync(host, menu);

        menu = await OpenMenuAsync(host, trigger, openings);
        ActionItem(menu, "Ascending").IsChecked.Should().BeTrue();
        ActionItem(menu, "Descending").IsChecked.Should().BeFalse();
        ActionItem(menu, "Name").Command!.Execute(null);
        await host.PumpAsync();
        library.Sort.Should().Be("name");
        library.Ascending.Should().BeTrue();
        Names().Should().Equal("Alpha", "Beta", "Gamma");
        await CloseMenuAsync(host, menu);

        menu = await OpenMenuAsync(host, trigger, openings);
        ActionItem(menu, "Name").IsChecked.Should().BeTrue();
        ActionItem(menu, "Play time").Command!.Execute(null);
        await host.PumpAsync();
        library.Sort.Should().Be("time");
        library.Descending.Should().BeTrue();
        Names().Should().Equal("Beta", "Alpha", "Gamma");
        await CloseMenuAsync(host, menu);

        library.LayoutCommand.Execute("table");
        await host.PumpAsync();
        library.IsTable.Should().BeTrue();
        trigger = ButtonByTip(window, "Sort games");
        menu = await OpenMenuAsync(host, trigger, openings);
        ActionItem(menu, "Play time").IsChecked.Should().BeTrue();
        ActionItem(menu, "Descending").IsChecked.Should().BeTrue();
        ActionItem(menu, "Ascending").Command!.Execute(null);
        await host.PumpAsync();
        library.Sort.Should().Be("time");
        library.Ascending.Should().BeTrue();
        Names().Should().Equal("Gamma", "Alpha", "Beta");
        await CloseMenuAsync(host, menu);
    }
}
