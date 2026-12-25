using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Re.Vocab.Core;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Library;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class GameWorkspaceTabsHeadlessTests
{
    [AvaloniaFact]
    public async Task Built_in_modes_live_only_in_the_picker_and_own_their_content_page()
    {
        const string id = "eco:test";
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, id) with
        {
            Capabilities = new GameCapabilities
            {
                CanLaunch = true, HasMods = true,
                Workspace = new GameWorkspaceLayout("Profiles", GameTargetKind.Profile),
            },
        };
        api.GetGame = (_, _) => Task.FromResult(card);
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([card]));
        var stamp = new Rook.Desktop.Core.State.StateStamp("gen-1", 0, "epoch-1");
        var standard = WorkspaceTestData.Target(id, "standard", active: true, kind: GameTargetKind.Global) with
        {
            Rules = new GameTargetRules(CanSelect: false, CanCreate: true),
            Capabilities = [GameTargetCapabilities.Launch],
            Facts = new Dictionary<string, string>
            {
                ["launch.mode"] = "builtin", ["launch.kind"] = "test:launch", ["content.url"] = "https://example.org/",
            },
        };
        var clean = standard with { Id = "clean", Name = "Clean", Active = false,
            Facts = new Dictionary<string, string> { ["launch.mode"] = "builtin", ["launch.kind"] = "test:launch" } };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([clean, standard], null, stamp));
        api.QueryContentProfiles = (_, _) => Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, stamp));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.Library.HasLoaded);
        host.ViewModel.OpenGame(id);
        var workspace = host.ViewModel.Workspace;
        await host.AwaitProjectedAsync(host.Shell.LastGameActivation, () => workspace.HasLoadedWorkspace);
        await host.PumpAsync();
        var controls = host.Window!.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible);
        controls.OfType<InstanceShelf>().Single().FindControl<Button>("FirstInstance")!.IsEffectivelyVisible.Should().BeTrue();
        controls.Should().Contain(c => c.Name == "PlayGame").And.Contain(c => c.Name == "BuildPicker");
        workspace.SelectedTargetId.Should().Be("standard");
        workspace.HasExternalContent.Should().BeTrue();
        workspace.ShowContentList.Should().BeFalse();
        workspace.SelectTarget("clean");
        await host.PumpUntilAsync(() => workspace.SelectedTargetId == "clean");
        workspace.HasContent.Should().BeFalse();
        workspace.PlayEnabled.Should().BeTrue();
        var add = controls.OfType<InstanceShelf>().Single().FindControl<Button>("FirstInstance")!;
        add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await host.PumpUntilAsync(() => host.ViewModel.HasReview);
        await host.PumpAsync();
        var dialog = host.ViewModel.ReviewContent.Should().BeOfType<WorkspaceDialog>().Subject;
        var name = dialog.GetVisualDescendants().OfType<TextBox>().Single();
        name.IsFocused.Should().BeTrue();
        name.Text = "   ";
        await host.PumpAsync();
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary")).IsEnabled.Should().BeFalse();
        host.Window!.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await host.PumpUntilAsync(() => !host.ViewModel.HasReview);
        add.IsEffectivelyVisible.Should().BeTrue();
        workspace.SelectedTargetId.Should().Be("clean");
    }

    [AvaloniaFact]
    public async Task First_instance_is_created_on_the_shelf_without_a_launch_or_empty_search()
    {
        const string id = "eco:test";
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, id) with
        {
            Capabilities = new GameCapabilities
            {
                CanLaunch = true,
                Workspace = new GameWorkspaceLayout("Instances", GameTargetKind.Instance)
                {
                    Import = new GameArchiveImport("Archive", [".zip"]),
                    CreateFields = [new GameCreationField("version", "Version", Required: true)],
                },
            },
        };
        api.GetGame = (_, _) => Task.FromResult(card);
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([card]));
        var stamp = new Rook.Desktop.Core.State.StateStamp("gen-1", 0, "epoch-1");
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([
            WorkspaceTestData.Target(id, "install", active: true, kind: GameTargetKind.Global) with { Installed = false },
        ], null, stamp));
        api.QueryContentProfiles = (_, _) => Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, stamp));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.Library.HasLoaded);
        host.ViewModel.OpenGame(id);
        await host.AwaitProjectedAsync(host.Shell.LastGameActivation, () => host.ViewModel.Workspace.HasLoadedWorkspace);
        await host.PumpAsync();
        var controls = host.Window!.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible);
        controls.OfType<InstanceShelf>().Single().FindControl<Button>("FirstInstance")!.IsEffectivelyVisible.Should().BeTrue();
        controls.Single(c => c.Name == "PlayGame").IsEffectivelyEnabled.Should().BeFalse();
        controls.Should().NotContain(c => c.Name == "BuildPicker");
        controls.OfType<InstanceShelf>().Single().FindControl<TextBox>("Find")!.IsEffectivelyVisible.Should().BeFalse();
        var first = controls.OfType<InstanceShelf>().Single().FindControl<Button>("FirstInstance")!;
        first.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await host.PumpAsync();
        var add = controls.OfType<AddTargetView>().Single();
        var submit = add.FindControl<Button>("Submit")!;
        var name = add.FindControl<TextBox>("TargetName")!;
        name.Text = "Survival";
        await host.PumpAsync();
        submit.IsEnabled.Should().BeFalse("a new instance requires a version");
        add.FindControl<ComboBox>("CompactSources")!.SelectedIndex = 1;
        var archive = add.FindControl<TextBox>("Archive")!;
        archive.Text = "relative.zip";
        await host.PumpAsync();
        submit.IsEnabled.Should().BeFalse();
        archive.Text = Path.GetFullPath("friends.zip");
        await host.PumpAsync();
        name.Text.Should().Be("friends");
        submit.IsEnabled.Should().BeTrue("an archive provides its own version");
        add.FindControl<ComboBox>("CompactSources")!.SelectedIndex = 0;
        name.Text.Should().Be("Survival");
        submit.IsEnabled.Should().BeFalse();
        host.ViewModel.HasConsentDialog.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Filtered_multi_selection_excludes_locked_and_hidden_rows_and_clears_when_filtered_away()
    {
        var api = new ScriptedApplicationApi();
        const string id = "eco:test";
        UiTestHost.ConfigureWorkspace(api, id);
        var profile = WorkspaceTestData.Profile(id, "default", entries: [
            new("a", "Photo tools", ContentKinds.Mod) { Order = 0, Dependencies = ["b"] },
            new("b", "Photo library", ContentKinds.Mod)
            {
                Order = 1, Facts = new Dictionary<string, string> { ["editable"] = "false" },
                Badge = new("Managed", "Used by a root"),
            },
            new("c", "Map", ContentKinds.Mod) { Order = 2 },
        ]) with { Edit = new ContentEditView(Enabled: true, Order: true) };
        var stamp = new Rook.Desktop.Core.State.StateStamp("gen-1", 0, "epoch-1");
        api.QueryContentProfiles = (_, _) => Task.FromResult(WorkspaceTestData.Page([profile], null, stamp));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.Library.HasLoaded);
        host.ViewModel.OpenGame(id);
        var vm = host.ViewModel.Workspace;
        await host.AwaitProjectedAsync(host.Shell.LastGameActivation, () => vm.HasLoadedWorkspace);
        host.Window!.LayoutEditor.SelectPage("content");
        vm.ContentSearch = "photo";
        await host.PumpAsync();
        var view = host.Window.GetVisualDescendants().OfType<GameContentView>().Single(v => v.IsEffectivelyVisible);
        var entries = view.FindControl<ListBox>("Entries")!;
        entries.SelectAll();
        await host.PumpAsync();
        entries.SelectedItems!.Count.Should().Be(2);
        view.FindControl<Button>("DisableBatch")!.IsEnabled.Should().BeTrue();
        view.FindControl<Button>("EnableBatch")!.IsEffectivelyVisible.Should().BeFalse();
        vm.ContentSearch = "Map";
        await host.PumpAsync();
        entries.SelectedItems.Count.Should().Be(0);
        view.FindControl<Border>("Inspector")!.IsEffectivelyVisible.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Profile_workspace_opens_content_once_and_keeps_the_chosen_shelf_over_an_install_alias()
    {
        var api = new ScriptedApplicationApi();
        const string id = "eco:test";
        var card = UiTestHost.ConfigureWorkspace(api, id, "p", "p") with
        {
            Capabilities = new GameCapabilities
            {
                CanLaunch = true,
                Workspace = new GameWorkspaceLayout("Presets", GameTargetKind.Profile)
                {
                    Pages = [GameWorkspacePage.Content, GameWorkspacePage.Content, (GameWorkspacePage)200, GameWorkspacePage.Targets],
                    Shelf = GameShelfStyle.Compact,
                    SubtitleKeys = ["edition", "$version"],
                    Groupings = [new("team", "Team")],
                },
            },
        };
        api.GetGame = (_, _) => Task.FromResult(card);
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([card]));
        var stamp = new Rook.Desktop.Core.State.StateStamp("gen-1", 0, "epoch-1");
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([
            WorkspaceTestData.Target(id, "install", active: true),
            WorkspaceTestData.Target(id, "p", active: true, kind: GameTargetKind.Profile) with
            {
                Facts = new Dictionary<string, string> { ["edition"] = "Special", ["team"] = "Cobalt" },
            }], null, stamp));
        api.QueryContentProfiles = (_, _) => Task.FromResult(WorkspaceTestData.Page<ContentProfile>([
            WorkspaceTestData.Profile(id, "p") with { Categories = [new(ContentKinds.Mod, "Mods", [])] }], null, stamp));

        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.Library.HasLoaded);
        host.ViewModel.OpenGame(id);
        var vm = host.ViewModel.Workspace;
        await host.AwaitProjectedAsync(host.Shell.LastGameActivation, () => vm.HasLoadedWorkspace);
        await host.PumpAsync();
        var tabs = host.Window!.FindControl<StackPanel>("GameTabs")!;
        var pages = tabs.Children.OfType<PageTab>().ToArray();
        pages.Select(tab => tab.Content as string).Should().Equal("Mods", "Presets", "Advanced");
        pages[0].IsActive.Should().BeTrue();
        vm.Targets.Should().ContainSingle().Which.Id.Should().Be("p");
        vm.BuildVersion.Should().Be("Special  ·  1.0");
        vm.PlayEnabled.Should().BeFalse("the profile has no runner");
        pages[1].Command!.Execute(null);
        await host.PumpAsync();
        tabs.Children.OfType<PageTab>().Single(tab => tab.IsActive).Content.Should().Be("Presets");
        host.Window!.GetVisualDescendants().OfType<TextBlock>()
            .Should().Contain(t => t.IsEffectivelyVisible && t.Text == "Cobalt");
    }

    private static SurfaceForm EditableForm() => new(
        [new SettingField("rounds", "int", "Rounds", "3", null, false)],
        "Save",
        "rev-1",
        [SurfaceFormEffects.Write]);

    private static SurfaceForm ReadOnlyForm() => new(
        [new SettingField("mode", "string", "Mode", "ranked", null, true)]);

    private static SurfacePackage Offer(bool installed = false, bool canRemove = false) => new(
        "1.0.0",
        "proton-ge",
        "stable",
        "x86_64",
        1024,
        new string('a', 128),
        true,
        installed)
    {
        Target = "Steam",
        CanRemove = canRemove,
    };

    [AvaloniaFact]
    public async Task Game_tab_embeds_matching_rows_with_form_and_package_actions()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var surface = new ModuleSurface("gallery.game", "Game pages",
        [
            new SurfaceSection("game", "Game tools",
            [
                new SurfaceItem("second", "Another instance", GameId: "eco:test") { TargetId = "second", Form = EditableForm() },
                new SurfaceItem("settings", "Match settings", "Tune the match", "eco:test") { Form = EditableForm() },
                new SurfaceItem("details", "Match details", "Read-only facts", "eco:test") { Form = ReadOnlyForm() },
                new SurfaceItem("offer", "Match package", "Steam build", "eco:test") { Package = Offer() },
                new SurfaceItem("plain", "Plain note", "No form", "eco:test"),
                new SurfaceItem("other", "Other game item", "Not this game", "eco:other"),
            ]),
        ])
        {
            Mounts =
            [
                new("game.tab", SurfaceSlots.GameTab) { Title = "Match", SectionId = "game" },
                new("game.action", SurfaceSlots.GameMenu) { Title = "Configure", SectionId = "game" },
            ],
        };
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: [surface]));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded
            && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.OpenGame("eco:test");
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        await host.PumpAsync();

        var window = host.Window!;
        window.FindControl<PageToolbar>("GameTabBar")!.IsVisible.Should().BeTrue();
        var tabs = window.FindControl<StackPanel>("GameTabs")!;
        tabs.Children.OfType<PageTab>().Select(tab => tab.Content as string)
            .Should().ContainInOrder(host.ViewModel.Workspace.HomeLabel, "Match");
        window.LayoutEditor.InstanceActions("second").Single().Detail.Should().Be("Another instance");
        window.LayoutEditor.InstanceActions("third").Single().Detail.Should().Be("Match settings");
        tabs.Children.OfType<PageTab>().First().IsActive.Should().BeTrue();
        window.FindControl<GameWorkspaceView>("GameWorkspacePage")!.IsVisible.Should().BeTrue();
        window.FindControl<Panel>("GameTabHost")!.IsVisible.Should().BeFalse();

        var match = tabs.Children.OfType<PageTab>().Single(tab => tab.Content as string == "Match");
        match.Command!.Execute(null);
        await host.PumpAsync();

        match.IsActive.Should().BeTrue();
        window.FindControl<GameWorkspaceView>("GameWorkspacePage")!.IsVisible.Should().BeFalse();
        window.FindControl<Panel>("GameTabHost")!.IsVisible.Should().BeTrue();
        var view = window.GetVisualDescendants().OfType<GameTabView>()
            .Single(element => element.IsEffectivelyVisible);
        var items = ((GameTabViewModel)view.DataContext!).Items;
        items.Select(item => item.Title).Should()
            .Equal("Match settings", "Match details", "Match package", "Plain note");
        items.Select(item => item.ActionLabel).Should().Equal("Edit", "Details", "Install", "");
        items.Select(item => item.HasAction).Should().Equal(true, true, true, false);

        items[0].OpenCommand!.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.HasSurfaceForm);
        host.ViewModel.HasSurfaceForm.Should().BeTrue();
        window.FindControl<UserControl>("SurfaceFormPage")!.IsEffectivelyVisible.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Game_tabs_are_keyboard_accessible_adaptive_and_fall_back_when_removed()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var sections = new SurfaceSection[]
        {
            new("one", "One", [new SurfaceItem("a", "First item", "A", "eco:test")]),
            new("two", "Two", [new SurfaceItem("b", "Second item", "B", "eco:test")]),
            new("other", "Other", [new SurfaceItem("c", "Other item", "C", "eco:other")]),
        };
        var surfaces = new List<ModuleSurface>
        {
            new("gallery.tabs", "Tabs", sections)
            {
                Mounts =
                [
                    new("one.tab", SurfaceSlots.GameTab) { Title = "One", SectionId = "one", Order = 100 },
                    new("two.tab", SurfaceSlots.GameTab) { Title = "Two", SectionId = "two", Order = 200 },
                    new("other.tab", SurfaceSlots.GameTab) { Title = "Other", SectionId = "other", Order = 300 },
                ],
            },
        };
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: surfaces.ToArray()));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded
            && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.OpenGame("eco:test");
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        await host.PumpAsync();

        var window = host.Window!;
        var tabs = window.FindControl<StackPanel>("GameTabs")!;
        tabs.Children.OfType<PageTab>().Select(tab => tab.Content as string)
            .Should().ContainInOrder(host.ViewModel.Workspace.HomeLabel, "One", "Two").And.NotContain("Other");

        var pages = tabs.Children.OfType<PageTab>().ToArray();
        pages[Array.FindIndex(pages, page => page.Content as string == "One") - 1].Focus(NavigationMethod.Tab);
        await host.PumpAsync();
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        await host.PumpAsync();
        pages.Single(tab => tab.IsActive).Content.Should().Be("One");
        VisibleItemTitle(window).Should().Be("First item");

        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        await host.PumpAsync();
        pages.Single(tab => tab.IsActive).Content.Should().Be("Two");
        VisibleItemTitle(window).Should().Be("Second item");

        window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Home, RawInputModifiers.None);
        await host.PumpAsync();
        pages.Single(tab => tab.IsActive).Content.Should().Be(host.ViewModel.Workspace.HomeLabel);
        window.FindControl<GameWorkspaceView>("GameWorkspacePage")!.IsVisible.Should().BeTrue();

        surfaces.Clear();
        await host.Shell.Library.RefreshAsync();
        await host.PumpUntilAsync(() => host.ViewModel.SurfaceScreens.Count == 0);
        await host.PumpAsync();
        tabs.Children.OfType<PageTab>().Select(tab => tab.Content as string).Should().NotIntersectWith(["One", "Two"]);
        window.FindControl<Panel>("GameTabHost")!.IsVisible.Should().BeFalse();
        window.FindControl<GameWorkspaceView>("GameWorkspacePage")!.IsVisible.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Library_game_menu_respects_order_and_visibility_and_opens_tab_or_section()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var surface = new ModuleSurface("gallery.menu", "Menu pages",
        [
            new SurfaceSection("game", "Game tools",
            [
                new SurfaceItem("entry", "Match settings", "Configure", "eco:test") { Form = EditableForm() },
            ]),
            new SurfaceSection("unrelated", "Other",
            [
                new SurfaceItem("other", "Other item", null, "eco:other"),
            ]),
        ])
        {
            Mounts =
            [
                new("menu.hidden", SurfaceSlots.GameMenu) { Title = "Hidden", SectionId = "game", Order = 50, HiddenByDefault = true },
                new("menu.later", SurfaceSlots.GameMenu) { Title = "Later", SectionId = "game", Order = 200 },
                new("menu.earlier", SurfaceSlots.GameMenu) { Title = "Earlier", SectionId = "game", Order = 100 },
                new("menu.unrelated", SurfaceSlots.GameMenu) { Title = "Unrelated", SectionId = "unrelated", Order = 10 },
                new("tab.game", SurfaceSlots.GameTab) { Title = "MenuTab", SectionId = "game", Order = 300 },
            ],
        };
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: [surface]));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded
            && host.ViewModel.SurfaceScreens.Count == 1);
        await host.PumpAsync();

        var window = host.Window!;
        var library = window.GetVisualDescendants().OfType<LibraryView>().Single();
        var gameButton = library.GetVisualDescendants().OfType<Button>()
            .First(button => button.IsEffectivelyVisible && button.Classes.Contains("game")
                && button.DataContext is LibraryRowViewModel);
        ContextMenu? opened = null;
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu);

        async Task<string[]> OpenHeadersAsync()
        {
            opened = null;
            library.ShowGameMenu(gameButton, false);
            await host.PumpUntilAsync(() => opened?.IsOpen == true);
            return opened!.Items.OfType<MenuItem>()
                .Select(item => item.Header as string).Where(text => text is not null)
                .Select(text => text!).ToArray();
        }

        async Task CloseAsync()
        {
            opened?.Close();
            await host.PumpAsync();
        }

        var headers = await OpenHeadersAsync();
        headers.Should().ContainInOrder("Earlier", "Later");
        headers.Should().NotContain("Hidden").And.NotContain("Unrelated");
        await CloseAsync();

        var editor = window.LayoutEditor;
        editor.Move(editor.For(SurfaceSlots.GameMenu).Single(part => part.Title == "Later"), -1);
        await host.PumpAsync();
        headers = await OpenHeadersAsync();
        headers.Should().ContainInOrder("Later", "Earlier");
        await CloseAsync();

        editor.Toggle(editor.For(SurfaceSlots.GameMenu).Single(part => part.Title == "Later"));
        await host.PumpAsync();
        headers = await OpenHeadersAsync();
        headers.Should().Contain("Earlier").And.NotContain("Later");
        await CloseAsync();

        editor.Reset();
        await host.PumpAsync();
        headers = await OpenHeadersAsync();
        headers.Should().ContainInOrder("Earlier", "Later");
        var earlier = opened!.Items.OfType<MenuItem>().Single(item => item.Header as string == "Earlier");
        earlier.Command!.Execute(null);
        await CloseAsync();
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        await host.PumpUntilAsync(() => window.FindControl<Panel>("GameTabHost")!.IsVisible);
        var tab = window.FindControl<StackPanel>("GameTabs")!.Children.OfType<PageTab>()
            .Single(item => item.Content as string == "MenuTab");
        tab.IsActive.Should().BeTrue();
        VisibleItemTitle(window).Should().Be("Match settings");

        host.ViewModel.NavigateLibraryCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        await host.PumpAsync();
        editor.Toggle(editor.For(SurfaceSlots.GameTab).Single(part => part.Title == "MenuTab"));
        await host.PumpAsync();
        headers = await OpenHeadersAsync();
        headers.Should().Contain("Earlier");
        earlier = opened!.Items.OfType<MenuItem>().Single(item => item.Header as string == "Earlier");
        earlier.Command!.Execute(null);
        await CloseAsync();
        await host.PumpUntilAsync(() => host.ViewModel.HasSurfaceForm);
        window.FindControl<UserControl>("SurfaceFormPage")!.IsEffectivelyVisible.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Play_actions_menu_includes_matching_game_entries_and_opens_workspace_tab()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var surface = new ModuleSurface("gallery.menu", "Menu pages",
        [
            new SurfaceSection("game", "Game tools",
            [
                new SurfaceItem("entry", "Match settings", "Configure", "eco:test") { Form = EditableForm() },
            ]),
        ])
        {
            Mounts =
            [
                new("menu.one", SurfaceSlots.GameMenu) { Title = "Game menu", SectionId = "game", Order = 100 },
                new("tab.game", SurfaceSlots.GameTab) { Title = "MenuTab", SectionId = "game", Order = 300 },
            ],
        };
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: [surface]));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded
            && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        await host.PumpAsync();

        var window = host.Window!;
        var more = window.PresentationPage.FindControl<Button>("More")!;
        ContextMenu? opened = null;
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu);
        var center = more.TranslatePoint(new Point(more.Bounds.Width / 2, more.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        await host.PumpUntilAsync(() => opened?.IsOpen == true);

        var entries = opened!.Items.OfType<MenuItem>()
            .Where(item => item.Header is string).Select(item => (string)item.Header!).ToArray();
        entries.Should().Contain("Game menu");
        var menuItem = opened.Items.OfType<MenuItem>().Single(item => item.Header as string == "Game menu");
        menuItem.Command!.Execute(null);
        opened.Close();
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        await host.PumpUntilAsync(() => window.FindControl<Panel>("GameTabHost")!.IsVisible);
        window.FindControl<StackPanel>("GameTabs")!.Children.OfType<PageTab>()
            .Single(item => item.Content as string == "MenuTab").IsActive.Should().BeTrue();
        VisibleItemTitle(window).Should().Be("Match settings");
    }

    private static string VisibleItemTitle(MainWindow window) =>
        ((GameTabViewModel)window.GetVisualDescendants().OfType<GameTabView>()
            .Single(view => view.IsEffectivelyVisible).DataContext!).Items.Single().Title;
}
