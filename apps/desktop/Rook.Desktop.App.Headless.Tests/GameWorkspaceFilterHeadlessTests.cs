using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.GameWorkspace;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class GameWorkspaceFilterHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static ContentProfile Profile(
        string gameId,
        string instanceId,
        IReadOnlyList<ContentEntry> entries,
        ContentEditView? edit = null,
        IReadOnlyList<ContentConflict>? conflicts = null,
        IReadOnlyList<string>? warnings = null,
        bool active = true) =>
        WorkspaceTestData.Profile(gameId, instanceId, active, entries) with
        {
            Edit = edit ?? new ContentEditView(),
            Conflicts = conflicts ?? [],
            Warnings = warnings ?? [],
        };

    private static ContentProfile SampleProfile() =>
        Profile(
            "eco:test",
            "default",
            [
                new ContentEntry("sodium", "Sodium", ContentKinds.Mod, "0.5.1", "modrinth", Enabled: true)
                {
                    Order = 1,
                },
                new ContentEntry("iris", "Iris", ContentKinds.Mod, "1.7.0", "modrinth", Enabled: true)
                {
                    Order = 0,
                },
                new ContentEntry("lithium", "Lithium", ContentKinds.Mod, Enabled: false) { Pinned = true },
                new ContentEntry("sodium-extra", "Sodium Extra", ContentKinds.ResourcePack, "0.4", "curseforge")
                {
                    Order = 2,
                },
            ],
            new ContentEditView(Enabled: true, Order: true, Sort: true),
            [
                new ContentConflict("sodium", "incompatible", "Sodium conflicts with Iris"),
                new ContentConflict("missing-dep", "missing", "Missing dependency example"),
            ],
            ["Iris 1.7.0 is outdated"]);

    private static ScriptedApplicationApi Api(
        IReadOnlyDictionary<string, IReadOnlyList<ContentProfile>> profilesByGame)
    {
        var api = new ScriptedApplicationApi
        {
            GetGame = (id, _) => Task.FromResult(WorkspaceTestData.Card(id)),
            QueryTargets = (query, _) => Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Target(query.GameId ?? string.Empty, "main", active: true)],
                null,
                Stamp)),
            QueryCheckpoints = (query, _) => Task.FromResult(
                WorkspaceTestData.Page<GameTargetCheckpoint>([], null, Stamp)),
            QueryContentProfiles = (query, _) =>
            {
                profilesByGame.TryGetValue(query.GameId ?? string.Empty, out var profiles);
                IReadOnlyList<ContentProfile> page = profiles ?? [];
                return Task.FromResult(WorkspaceTestData.Page(page, null, Stamp));
            },
            QueryContentUpdates = (query, _) => Task.FromResult(
                WorkspaceTestData.Page<ContentUpdateStatus>([], null, Stamp)),
            GetDeploymentState = (query, _) => Task.FromResult(
                WorkspaceTestData.Deployment(query.InstanceId ?? string.Empty)),
            PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan()),
        };
        return api;
    }

    private static GameWorkspaceScreenViewModel Screen(GameWorkspaceViewModel core)
    {
        GameWorkspaceScreenViewModel? screen = null;
        screen = new GameWorkspaceScreenViewModel(
            core,
            () => Task.CompletedTask,
            () => screen!.Refresh(),
            _ => Task.CompletedTask,
            _ => null);
        return screen;
    }

    private static readonly string[] ContentPropertyNames =
    [
        nameof(GameWorkspaceScreenViewModel.ContentSearch),
        nameof(GameWorkspaceScreenViewModel.EnabledOnly),
        nameof(GameWorkspaceScreenViewModel.IssuesOnly),
        nameof(GameWorkspaceScreenViewModel.VisibleEntries),
        nameof(GameWorkspaceScreenViewModel.ContentCountLabel),
        nameof(GameWorkspaceScreenViewModel.HasIssues),
        nameof(GameWorkspaceScreenViewModel.ContentIssues),
        nameof(GameWorkspaceScreenViewModel.CanSort),
    ];

    [Fact]
    public async Task Switching_kind_exits_catalog_and_never_shows_a_different_kinds_entries()
    {
        var profile = SampleProfile() with
        {
            Categories =
            [
                new(ContentKinds.Mod, "Mods", [new("locked", "Restricted", "Requires a key"), new("open", "Community")]),
                new(ContentKinds.ResourcePack, "Resources", []),
                new(ContentKinds.ShaderPack, "Shaders", []),
            ],
        };
        using var core = new GameWorkspaceViewModel(Api(new Dictionary<string, IReadOnlyList<ContentProfile>>
        {
            [profile.GameId] = [profile],
        }));
        var screen = Screen(core);
        await core.SelectGameAsync(profile.GameId);
        screen.Refresh();
        screen.Page = "content";
        screen.VisibleEntries.Select(e => e.Id).Should().Equal("iris", "sodium", "lithium");
        screen.Browse(true);
        screen.Source!.Id.Should().Be("open");
        screen.ChooseSource(screen.Sources[0]);
        screen.Source.Id.Should().Be("open");
        screen.Page = "content:" + ContentKinds.ResourcePack;
        screen.BrowsingCatalog.Should().BeFalse();
        screen.CanBrowse.Should().BeFalse();
        screen.VisibleEntries.Single().Id.Should().Be("sodium-extra");
        screen.Page = "content:" + ContentKinds.ShaderPack;
        screen.VisibleEntries.Should().BeEmpty();
        screen.ContentEmptyLabel.Should().Contain("shaders");
    }

    [Fact]
    public async Task Classification_and_state_filters_leave_the_full_dependency_context_intact()
    {
        var profile = Profile("eco:test", "default", [
            new("root", "Photo mode", ContentKinds.Mod)
            {
                Dependencies = ["lib", "outside"],
                Badge = new("Local", "Installed manually"),
            },
            new("lib", "Camera", ContentKinds.Mod, Pinned: true)
            {
                Badge = new("Managed", "Required by another package"),
                Facts = new Dictionary<string, string> { ["editable"] = "false" },
            },
            new("unused", "Other", ContentKinds.Mod, Enabled: false),
        ], new(Enabled: true));
        using var core = new GameWorkspaceViewModel(Api(new Dictionary<string, IReadOnlyList<ContentProfile>>
        {
            [profile.GameId] = [profile],
        }));
        var screen = Screen(core);
        await core.SelectGameAsync(profile.GameId);
        screen.Refresh();
        screen.BadgeFilter = "Local";
        screen.VisibleEntries.Single().Requires.Should().Be("Camera, outside");
        screen.BadgeFilter = null;
        screen.PinnedOnly = true;
        screen.VisibleEntries.Single().RequiredBy.Should().Be("Photo mode");
        screen.VisibleEntries.Single().CanToggle.Should().BeFalse();
        screen.EnabledOnly = true;
        screen.DisabledOnly = true;
        screen.VisibleEntries.Should().BeEmpty();
        screen.PinnedOnly = false;
        screen.VisibleEntries.Single().Id.Should().Be("unused");
        screen.ClearFilters();
        screen.VisibleEntries.Should().HaveCount(3);
    }

    [Fact]
    public async Task Dependency_trace_resolves_cycles_in_both_directions_without_matching_names_or_unrelated_entries()
    {
        var profile = Profile("eco:test", "default", [
            new("a", "First", ContentKinds.Mod) { Dependencies = ["b"] },
            new("b", "Library", ContentKinds.Mod) { Dependencies = ["c"] },
            new("c", "Library", ContentKinds.Mod) { Dependencies = ["b", "external"] },
            new("d", "Library", ContentKinds.Mod),
        ]);
        using var core = new GameWorkspaceViewModel(Api(new Dictionary<string, IReadOnlyList<ContentProfile>>
        {
            [profile.GameId] = [profile],
        }));
        var screen = Screen(core);
        await core.SelectGameAsync(profile.GameId);
        screen.Refresh();
        screen.ContentSearch = "First";
        screen.Trace(screen.VisibleEntries.Single(), dependents: false);
        screen.VisibleEntries.Select(e => e.Id).Should().Equal("a", "b", "c");
        screen.Trace(screen.VisibleEntries[2], dependents: false);
        screen.VisibleEntries.Select(e => e.Id).Should().Equal("b", "c");
        screen.Trace(screen.VisibleEntries[1], dependents: true);
        screen.VisibleEntries.Select(e => e.Id).Should().Equal("a", "b", "c");
        screen.ClearTrace();
        screen.VisibleEntries.Should().HaveCount(4);
    }

    [Fact]
    public async Task Projected_entries_order_by_active_load_order_and_map_metadata_and_moves()
    {
        var api = Api(new Dictionary<string, IReadOnlyList<ContentProfile>>
        {
            ["eco:test"] = [SampleProfile()],
        });
        using var core = new GameWorkspaceViewModel(api);
        var screen = Screen(core);

        screen.SelectedProfile.Should().BeNull();
        screen.VisibleEntries.Should().BeEmpty();
        screen.ContentCountLabel.Should().BeEmpty();
        screen.ContentIssues.Should().BeEmpty();
        screen.HasIssues.Should().BeFalse();
        screen.CanSort.Should().BeFalse();

        await core.SelectGameAsync("eco:test");
        screen.Refresh();

        screen.SelectedProfile.Should().NotBeNull();
        var selected = screen.SelectedProfile!;
        selected.InstanceId.Should().Be("default");
        selected.Profile.InstanceId.Should().Be("default");
        selected.Entries.Select(entry => entry.Id)
            .Should().Equal("iris", "sodium", "sodium-extra", "lithium");
        screen.VisibleEntries.Select(entry => entry.Id)
            .Should().Equal("iris", "sodium", "sodium-extra", "lithium");

        var iris = screen.VisibleEntries[0];
        iris.Name.Should().Be("Iris");
        iris.Kind.Should().Be(ContentKinds.Mod);
        iris.Version.Should().Be("1.7.0");
        iris.Enabled.Should().BeTrue();
        iris.Source.Should().Be("modrinth");
        iris.OrderText.Should().Be("1");
        iris.Issue.Should().BeEmpty();
        iris.HasIssue.Should().BeFalse();
        iris.CanToggle.Should().BeTrue();
        iris.CanMoveUp.Should().BeFalse();
        iris.CanMoveDown.Should().BeTrue();
        iris.Pinned.Should().BeFalse();
        iris.Detail.Should().Be("1.7.0 · mod · modrinth");
        iris.ToggleLabel.Should().Be("Disable");

        var sodium = screen.VisibleEntries[1];
        sodium.OrderText.Should().Be("2");
        sodium.Issue.Should().Be("incompatible: Sodium conflicts with Iris");
        sodium.HasIssue.Should().BeTrue();
        sodium.CanMoveUp.Should().BeTrue();
        sodium.CanMoveDown.Should().BeTrue();
        sodium.Detail.Should().Be("0.5.1 · mod · modrinth");

        var sodiumExtra = screen.VisibleEntries[2];
        sodiumExtra.Kind.Should().Be(ContentKinds.ResourcePack);
        sodiumExtra.Source.Should().Be("curseforge");
        sodiumExtra.OrderText.Should().Be("3");
        sodiumExtra.HasIssue.Should().BeFalse();
        sodiumExtra.CanMoveUp.Should().BeTrue();
        sodiumExtra.CanMoveDown.Should().BeFalse();
        sodiumExtra.Detail.Should().Be("0.4 · resourcepack · curseforge");

        var lithium = screen.VisibleEntries[3];
        lithium.Enabled.Should().BeFalse();
        lithium.Version.Should().BeEmpty();
        lithium.Source.Should().BeEmpty();
        lithium.OrderText.Should().BeEmpty();
        lithium.Pinned.Should().BeTrue();
        lithium.CanToggle.Should().BeTrue();
        lithium.CanMoveUp.Should().BeFalse();
        lithium.CanMoveDown.Should().BeFalse();
        lithium.Detail.Should().Be("mod");
        lithium.ToggleLabel.Should().Be("Enable");

        screen.HasIssues.Should().BeTrue();
        screen.ContentIssues.Should().Equal(
            "incompatible: Sodium conflicts with Iris",
            "missing: Missing dependency example",
            "Iris 1.7.0 is outdated");
        screen.ContentCountLabel.Should().Be("3 of 4 enabled");
        screen.CanSort.Should().BeTrue();
    }

    [Fact]
    public async Task Search_enabled_and_issue_filters_combine_and_count_label_accounts_for_filters()
    {
        var api = Api(new Dictionary<string, IReadOnlyList<ContentProfile>>
        {
            ["eco:test"] = [SampleProfile()],
        });
        using var core = new GameWorkspaceViewModel(api);
        var screen = Screen(core);
        await core.SelectGameAsync("eco:test");
        screen.Refresh();

        screen.ContentSearch = "SODIUM";
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("sodium", "sodium-extra");
        screen.ContentCountLabel.Should().Be("2 of 2 enabled · 2 of 4 shown");

        screen.EnabledOnly = true;
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("sodium", "sodium-extra");
        screen.ContentCountLabel.Should().Be("2 of 2 enabled · 2 of 4 shown");

        screen.IssuesOnly = true;
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("sodium");
        screen.ContentCountLabel.Should().Be("1 of 1 enabled · 1 of 4 shown");
        screen.HasIssues.Should().BeTrue();
        screen.ContentIssues.Should().HaveCount(3);

        screen.ContentSearch = "lithium";
        screen.VisibleEntries.Should().BeEmpty();
        screen.ContentCountLabel.Should().Be("0 of 0 enabled · 0 of 4 shown");
        screen.HasIssues.Should().BeTrue();
        screen.ContentIssues.Should().HaveCount(3);

        screen.ContentSearch = "resourcepack";
        screen.IssuesOnly = false;
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("sodium-extra");
        screen.ContentCountLabel.Should().Be("1 of 1 enabled · 1 of 4 shown");

        screen.EnabledOnly = false;
        screen.ContentSearch = "1.7.0";
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("iris");
        screen.ContentCountLabel.Should().Be("1 of 1 enabled · 1 of 4 shown");

        screen.ContentSearch = "modrinth";
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("iris", "sodium");
        screen.ContentCountLabel.Should().Be("2 of 2 enabled · 2 of 4 shown");

        screen.ContentSearch = "   ";
        screen.VisibleEntries.Should().HaveCount(4);
        screen.ContentCountLabel.Should().Be("3 of 4 enabled");
    }

    [Fact]
    public async Task Unsupported_order_keeps_profile_order_and_disables_moves_and_sort()
    {
        var profile = Profile(
            "eco:test",
            "default",
            [
                new ContentEntry("beta", "Beta", ContentKinds.Mod, "2", "local", Enabled: true),
                new ContentEntry("alpha", "Alpha", ContentKinds.Mod, "1", "local", Enabled: true),
                new ContentEntry("gamma", "Gamma", ContentKinds.Other, Enabled: false),
            ],
            new ContentEditView(Enabled: true));
        var api = Api(new Dictionary<string, IReadOnlyList<ContentProfile>>
        {
            ["eco:test"] = [profile],
        });
        using var core = new GameWorkspaceViewModel(api);
        var screen = Screen(core);
        await core.SelectGameAsync("eco:test");
        screen.Refresh();

        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("beta", "alpha", "gamma");
        screen.VisibleEntries.Select(entry => entry.OrderText)
            .Should().OnlyContain(text => text.Length == 0);
        screen.VisibleEntries.Should().OnlyContain(entry => entry.CanToggle);
        screen.VisibleEntries.Should()
            .OnlyContain(entry => !entry.CanMoveUp && !entry.CanMoveDown);
        screen.CanSort.Should().BeFalse();
        screen.ContentCountLabel.Should().Be("2 of 3 enabled");

        screen.VisibleEntries[0].Detail.Should().Be("2 · mod · local");
        var gamma = screen.VisibleEntries[2];
        gamma.Detail.Should().Be("other");
        gamma.Version.Should().BeEmpty();
        gamma.Source.Should().BeEmpty();
        gamma.ToggleLabel.Should().Be("Enable");
    }

    [Fact]
    public async Task Profile_or_game_change_resets_filters_while_equivalent_refresh_keeps_them()
    {
        var alt = Profile(
            "eco:test",
            "alt",
            [new ContentEntry("complementary", "Complementary", ContentKinds.ShaderPack, "r5", "local")],
            active: false);
        var other = Profile(
            "eco:other",
            "default",
            [new ContentEntry("other-mod", "Other Mod", ContentKinds.Mod, "1.0", "local")]);
        var api = Api(new Dictionary<string, IReadOnlyList<ContentProfile>>
        {
            ["eco:test"] = [SampleProfile(), alt],
            ["eco:other"] = [other],
        });
        using var core = new GameWorkspaceViewModel(api);
        var screen = Screen(core);
        await core.SelectGameAsync("eco:test");
        screen.Refresh();
        screen.SelectedProfile!.InstanceId.Should().Be("default");

        screen.ContentSearch = "sodium";
        screen.EnabledOnly = true;
        screen.IssuesOnly = true;
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("sodium");

        var visibleBefore = screen.VisibleEntries;
        var issuesBefore = screen.ContentIssues;
        var notifications = new List<string?>();
        screen.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        screen.Refresh();

        screen.ContentSearch.Should().Be("sodium");
        screen.EnabledOnly.Should().BeTrue();
        screen.IssuesOnly.Should().BeTrue();
        screen.VisibleEntries.Should().BeSameAs(visibleBefore);
        screen.ContentIssues.Should().BeSameAs(issuesBefore);
        notifications.Where(name => !string.IsNullOrEmpty(name))
            .Should().NotContain(name => ContentPropertyNames.Contains(name!));

        await screen.SelectInstanceAsync("alt");
        screen.SelectedProfile.Should().NotBeNull();
        screen.SelectedProfile!.Profile.InstanceId.Should().Be("alt");
        screen.ContentSearch.Should().BeEmpty();
        screen.EnabledOnly.Should().BeFalse();
        screen.IssuesOnly.Should().BeFalse();
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("complementary");
        screen.ContentCountLabel.Should().Be("1 of 1 enabled");
        screen.HasIssues.Should().BeFalse();
        screen.ContentIssues.Should().BeEmpty();
        screen.CanSort.Should().BeFalse();
        screen.VisibleEntries[0].CanToggle.Should().BeFalse();
        screen.VisibleEntries[0].ToggleLabel.Should().Be("Disable");
        screen.VisibleEntries[0].Detail.Should().Be("r5 · shaderpack · local");

        await screen.SelectInstanceAsync("default");
        screen.ContentSearch = "sodium";
        screen.IssuesOnly = true;
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("sodium");

        await core.SelectGameAsync("eco:other");
        screen.Refresh();
        screen.SelectedProfile.Should().NotBeNull();
        screen.SelectedProfile!.Profile.GameId.Should().Be("eco:other");
        screen.SelectedProfile.Profile.InstanceId.Should().Be("default");
        screen.ContentSearch.Should().BeEmpty();
        screen.EnabledOnly.Should().BeFalse();
        screen.IssuesOnly.Should().BeFalse();
        screen.VisibleEntries.Select(entry => entry.Id).Should().Equal("other-mod");
        screen.ContentCountLabel.Should().Be("1 of 1 enabled");
        screen.HasIssues.Should().BeFalse();
        screen.CanSort.Should().BeFalse();

        screen.ContentSearch = "other";
        screen.IssuesOnly = true;
        core.ClearSelection();
        screen.Refresh();
        screen.SelectedProfile.Should().BeNull();
        screen.ContentSearch.Should().BeEmpty();
        screen.EnabledOnly.Should().BeFalse();
        screen.IssuesOnly.Should().BeFalse();
        screen.VisibleEntries.Should().BeEmpty();
        screen.ContentCountLabel.Should().BeEmpty();
        screen.ContentIssues.Should().BeEmpty();
        screen.HasIssues.Should().BeFalse();
        screen.CanSort.Should().BeFalse();
    }
}
