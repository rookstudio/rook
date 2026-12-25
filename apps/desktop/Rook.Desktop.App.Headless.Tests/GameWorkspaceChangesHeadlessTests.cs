using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Re.Application;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class GameWorkspaceChangesHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static OperationHandle<T> Handle<T>(string operationId, OperationFeed feed, T? value = default) =>
        new(
            operationId,
            alreadyRunning: false,
            wait: _ => Task.FromResult(new OperationOutcome<T>(
                operationId,
                OperationStatus.Succeeded,
                value,
                null,
                [])),
            watch: (after, ct) => feed.Watch(operationId, after, ct));

    private static EffectPlanView TargetSwitchPlan() =>
        new(
            "select-plan-1",
            "select-hash-1",
            true,
            [new Effect(EffectKind.Write, "game:eco:test/target:alt")],
            [EffectKind.Write],
            []);

    private static EffectPlanView UpdatePlan(string planId, string hash) =>
        new(
            planId,
            hash,
            true,
            [
                new Effect(EffectKind.Write, "game:eco:test/updates"),
                new Effect(EffectKind.Network, "game:eco:test/updates"),
            ],
            [EffectKind.Write, EffectKind.Network],
            []);

    private static async Task<UiTestHost> OpenWorkspaceAsync(
        ScriptedApplicationApi api,
        string gameId = "eco:test",
        bool requireProfile = true,
        bool detailed = true)
    {
        var host = await UiTestHost.CreateAsync(api);
        if (detailed) await host.ViewModel.SetDetailedReviewAsync(true);
        await host.PumpUntilAsync(() => host.ViewModel.Library.HasLoaded);
        host.ViewModel.OpenGame(gameId);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive
                && host.ViewModel.Workspace.GameId == gameId
                && host.ViewModel.Workspace.HasLoadedWorkspace
                && host.ViewModel.Workspace.SelectedTarget is not null
                && (!requireProfile || host.ViewModel.Workspace.SelectedProfile is not null));
        return host;
    }

    private static async Task<ConsentDialogViewModel> WaitDialogAsync(
        UiTestHost host,
        bool planned = false)
    {
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        if (planned)
        {
            await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
            await host.PumpUntilAsync(() => dialog.NeedsConsent && !dialog.IsBusy);
        }
        else
        {
            await host.PumpUntilAsync(() => dialog.NeedsConsent && !dialog.IsBusy);
        }
        return dialog;
    }

    private static async Task ConfirmAndApplyAsync(
        UiTestHost host,
        ConsentDialogViewModel dialog)
    {
        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        dialog.CanApply.Should().BeTrue();
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
    }

    private static int ReadCount(ConcurrentDictionary<string, int> reads, string gameId) =>
        reads.TryGetValue(gameId, out var count) ? count : 0;

    [AvaloniaFact]
    public async Task Unsupported_or_stale_workspace_mutations_never_open_consent()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var target = WorkspaceTestData.Target("eco:test", "main", active: false) with
        {
            Capabilities = [GameTargetCapabilities.Launch],
            Rules = new GameTargetRules(CanSelect: false, CanCreate: false, CanDelete: false),
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([target], null, Stamp));
        var planCalls = 0;
        api.PlanTargetSwitch = (_, _, _) =>
        {
            Interlocked.Increment(ref planCalls);
            return Task.FromResult(TargetSwitchPlan());
        };
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;
        var actions = workspace.Actions;
        workspace.Targets.Should().ContainSingle();
        workspace.Checkpoints.Should().ContainSingle();

        actions.Activate(workspace.Targets[0]);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a target that cannot select must not open consent");
        planCalls.Should().Be(0);

        actions.Create("   ");
        actions.Create("New target");
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("no advertised creatable kind blocks target creation");

        actions.Checkpoint("   ");
        actions.Checkpoint("before change");
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a selected target without backup support blocks checkpoints");

        actions.Restore(new WorkspaceCheckpointViewModel(
            WorkspaceTestData.Checkpoint("eco:test", "main", "stale-checkpoint")));
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a checkpoint outside the current game list is stale");

        var entry = workspace.SelectedProfile!.Entries[0];
        actions.Toggle(entry);
        actions.SetEnabled([entry], true);
        actions.Move(entry, 1);
        actions.MoveTo(entry, 0);
        actions.Sort();
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a profile without edit flags blocks content edits");
    }

    [AvaloniaFact]
    public async Task Activate_is_persistent_plan_consent_while_row_selection_stays_local()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var main = WorkspaceTestData.Target("eco:test", "main", active: true, kind: GameTargetKind.Profile);
        var alt = WorkspaceTestData.Target("eco:test", "alt", active: false, kind: GameTargetKind.Profile);
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([main, alt], null, Stamp));
        var planCalls = 0;
        TargetSelectCommand? selected = null;
        api.PlanTargetSwitch = (gameId, targetId, _) =>
        {
            Interlocked.Increment(ref planCalls);
            gameId.Should().Be("eco:test");
            targetId.Should().Be("alt");
            return Task.FromResult(TargetSwitchPlan());
        };
        api.SelectTarget = (command, _, _) =>
        {
            selected = command;
            return Task.FromResult(Handle<GameTarget>("op-target-select", feed));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;

        workspace.SelectTarget("alt");
        await host.PumpUntilAsync(() => workspace.SelectedTargetId == "alt");
        planCalls.Should().Be(0, "local workspace selection must not persist activation");
        selected.Should().BeNull();
        host.ViewModel.ConsentDialog.Should().BeNull();

        var target = workspace.Targets.Single(row => row.Id == "alt");
        workspace.Actions.Activate(target);
        var dialog = await WaitDialogAsync(host, planned: true);
        planCalls.Should().Be(1);
        dialog.Grants.Should().ContainSingle(grant => grant.Kind == EffectKind.Write);
        await ConfirmAndApplyAsync(host, dialog);

        selected.Should().NotBeNull();
        selected!.GameId.Should().Be("eco:test");
        selected.TargetId.Should().Be("alt");
        selected.Consent.Granted.Should().Equal(EffectKind.Write);
    }

    [AvaloniaFact]
    public async Task Play_waits_for_the_selected_profile_before_previewing_its_launch()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        const string game = "eco:test";
        UiTestHost.ConfigureWorkspace(api, game);
        var alt = WorkspaceTestData.Target(game, "alt", active: false, kind: GameTargetKind.Profile) with
        {
            Facts = new Dictionary<string, string> { ["launch.kind"] = "test:launch", ["launch.select"] = "true" },
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([alt], null, Stamp));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<GameTarget>(id, OperationStatus.Succeeded, alt with { Active = true }, null, []));
        api.PlanTargetSwitch = (_, _, _) => Task.FromResult(TargetSwitchPlan());
        TargetSelectCommand? selected = null;
        api.SelectTarget = (command, _, _) =>
        {
            selected = command;
            return Task.FromResult(Handle("select", feed, alt with { Active = true }));
        };
        LaunchCommand? launch = null;
        api.PreviewLaunch = (command, _) =>
        {
            launch = command;
            return Task.FromResult(WorkspaceTestData.LaunchPlan());
        };
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.Library.HasLoaded);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.PlayModel().Target?.Id == "alt");
        host.Window!.HandlePad(Rook.Desktop.Sdk.PadKey.Accept);
        await host.PumpUntilAsync(() => selected is not null && host.ViewModel.ConsentDialog is null);
        selected!.TargetId.Should().Be("alt");
        launch.Should().BeNull();
        feed.Emit(new OperationFinishedEvent("select", 1, WorkspaceTestData.At, OperationStatus.Succeeded,
            "done", null, null, []));
        await host.PumpUntilAsync(() => launch is not null);
        launch!.TargetId.Should().Be("alt");
    }

    [AvaloniaFact]
    public async Task Create_uses_the_advertised_creatable_kind_and_requires_explicit_write_consent()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var primary = WorkspaceTestData.Target("eco:test", "main", active: true, kind: GameTargetKind.Profile) with
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: false, CanDelete: false),
        };
        var creatable = WorkspaceTestData.Target("eco:test", "slot", active: false, kind: GameTargetKind.Instance) with
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([primary, creatable], null, Stamp));
        GameTargetCreateCommand? captured = null;
        var createCalls = 0;
        api.CreateTarget = (command, _, _) =>
        {
            Interlocked.Increment(ref createCalls);
            captured = command;
            return Task.FromResult(Handle<GameTarget>("op-target-create", feed));
        };
        await using var host = await OpenWorkspaceAsync(api);

        host.ViewModel.Workspace.Actions.Create("Coop");
        var dialog = await WaitDialogAsync(host);
        dialog.Grants.Should().ContainSingle(grant => grant.Kind == EffectKind.Write);
        dialog.CanApply.Should().BeFalse();
        createCalls.Should().Be(0, "creation waits for explicit write consent");

        await ConfirmAndApplyAsync(host, dialog);
        createCalls.Should().Be(1);
        captured.Should().NotBeNull();
        captured!.GameId.Should().Be("eco:test");
        captured.Name.Should().Be("Coop");
        captured.Kind.Should().Be(GameTargetKind.Instance);
        captured.Consent!.Granted.Should().Equal(EffectKind.Write);
    }

    [AvaloniaFact]
    public async Task Import_works_from_a_global_shelf_and_binds_the_selected_file_to_one_gesture()
    {
        const string game = "eco:test";
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var card = UiTestHost.ConfigureWorkspace(api, game) with
        {
            Capabilities = new GameCapabilities
            {
                ContributesInstances = true,
                Workspace = new GameWorkspaceLayout("Instances", GameTargetKind.Instance)
                {
                    Import = new GameArchiveImport("Example pack", [".zip"], Downloads: true),
                    CreateFields = [new GameCreationField("version", "Version", Required: true)],
                },
            },
        };
        api.GetGame = (_, _) => Task.FromResult(card);
        var main = WorkspaceTestData.Target(game, "main", active: true, kind: GameTargetKind.Global);
        var friends = WorkspaceTestData.Target(game, "friends", active: false, kind: GameTargetKind.Instance);
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([main], null, Stamp));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        var requests = new List<GameTargetCreateCommand>();
        api.CreateTarget = (request, _, _) =>
        {
            requests.Add(request);
            return Task.FromResult(Handle("import", feed, friends));
        };
        await using var host = await OpenWorkspaceAsync(api, requireProfile: false, detailed: false);
        var workspace = host.ViewModel.Workspace;
        workspace.CanImport.Should().BeTrue();
        var path = Path.GetFullPath("My pack.ZIP");
        workspace.Actions.Import("eco:other", "Other", path);
        workspace.Actions.Import(game, "Invalid", path + ".exe");
        workspace.Actions.Import(game, "Wrong", "relative.zip");
        workspace.Actions.Import(game, " Friends ", path);
        await host.PumpUntilAsync(() => requests.Count != 0 && host.ViewModel.ConsentDialog is null);
        var created = requests.Should().ContainSingle().Which;
        created.ImportPath.Should().Be(path);
        created.Name.Should().Be("Friends");
        created.Kind.Should().Be(GameTargetKind.Instance);
        created.Options.Should().BeNull();
        created.Consent!.Granted.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([main, friends], null, Stamp));
        feed.Emit(new OperationFinishedEvent("import", 1, WorkspaceTestData.At, OperationStatus.Succeeded,
            "done", null, null, []));
        await host.PumpUntilAsync(() => workspace.SelectedTargetId == friends.Id);
    }

    [AvaloniaFact]
    public async Task Create_uses_layout_kind_and_declared_fields_with_trimming_and_choice_labels()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "main");
        var layout = new GameWorkspaceLayout("Home", GameTargetKind.Instance)
        {
            CreateFields =
            [
                new GameCreationField("group", "Group"),
                new GameCreationField("version", "Version", Required: true),
                new GameCreationField("loaderUid", "Loader", Choices: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["provider.loader"] = "Example",
                    ["provider.alt"] = "Alternative",
                }),
                new GameCreationField("loaderVersion", "Loader version", WhenSet: "loaderUid"),
            ],
        };
        var card = WorkspaceTestData.Card(
            "eco:test",
            displayName: "Test Game",
            capabilities: new GameCapabilities
            {
                ContributesInstances = false,
                Workspace = layout,
            });
        api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
        var global = WorkspaceTestData.Target("eco:test", "main", active: true, kind: GameTargetKind.Global) with
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: false),
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([global], null, Stamp));
        GameTargetCreateCommand? captured = null;
        api.CreateTarget = (command, _, _) =>
        {
            captured = command;
            return Task.FromResult(Handle<GameTarget>("op-target-create", feed));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var actions = host.ViewModel.Workspace.Actions;

        actions.CreateBuild("Coop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["group"] = " Team ",
            ["version"] = " 1.20.1 ",
            ["loaderUid"] = " provider.loader ",
            ["loaderVersion"] = " 1.2 ",
        });
        var dialog = await WaitDialogAsync(host);
        dialog.Title.Should().Be("Create Coop");
        dialog.Description.Should().Contain("Add an instance to Test Game")
            .And.Contain("Group: Team")
            .And.Contain("Version: 1.20.1")
            .And.Contain("Loader: Example")
            .And.Contain("Loader version: 1.2")
            .And.NotContain("provider.loader");
        await ConfirmAndApplyAsync(host, dialog);

        captured.Should().NotBeNull();
        captured!.Kind.Should().Be(GameTargetKind.Instance, "layout target kind wins over global inference");
        captured.Options.Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["group"] = "Team",
            ["version"] = "1.20.1",
            ["loaderUid"] = "provider.loader",
            ["loaderVersion"] = "1.2",
        });
    }

    [AvaloniaFact]
    public async Task Create_without_layout_infers_profile_for_global_and_sends_no_options()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var card = WorkspaceTestData.Card(
            "eco:test",
            displayName: "Test Game",
            capabilities: new GameCapabilities { ContributesInstances = false });
        api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
        var global = WorkspaceTestData.Target("eco:test", "main", active: true, kind: GameTargetKind.Global) with
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: false),
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([global], null, Stamp));
        GameTargetCreateCommand? captured = null;
        api.CreateTarget = (command, _, _) =>
        {
            captured = command;
            return Task.FromResult(Handle<GameTarget>("op-target-create", feed));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var actions = host.ViewModel.Workspace.Actions;

        actions.Create("Profile");
        var dialog = await WaitDialogAsync(host);
        await ConfirmAndApplyAsync(host, dialog);

        captured.Should().NotBeNull();
        captured!.Kind.Should().Be(GameTargetKind.Profile);
        captured.Options.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Create_without_layout_infers_instance_for_contributing_global()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var card = WorkspaceTestData.Card(
            "eco:test",
            displayName: "Test Game",
            capabilities: new GameCapabilities { ContributesInstances = true });
        api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
        var global = WorkspaceTestData.Target("eco:test", "main", active: true, kind: GameTargetKind.Global) with
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: false),
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([global], null, Stamp));
        GameTargetCreateCommand? captured = null;
        api.CreateTarget = (command, _, _) =>
        {
            captured = command;
            return Task.FromResult(Handle<GameTarget>("op-target-create", feed));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var actions = host.ViewModel.Workspace.Actions;

        actions.Create("Coop");
        var dialog = await WaitDialogAsync(host);
        dialog.Description.Should().Contain("Add an instance to Test Game");
        await ConfirmAndApplyAsync(host, dialog);

        captured.Should().NotBeNull();
        captured!.Kind.Should().Be(GameTargetKind.Instance);
        captured.Options.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Create_layout_does_not_bypass_the_target_create_rule()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "main");
        var layout = new GameWorkspaceLayout("Home", GameTargetKind.Instance)
        {
            CreateFields = [new GameCreationField("version", "Version")],
        };
        var card = WorkspaceTestData.Card(
            "eco:test",
            displayName: "Test Game",
            capabilities: new GameCapabilities { Workspace = layout });
        api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
        var global = WorkspaceTestData.Target("eco:test", "main", active: true, kind: GameTargetKind.Global) with
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: false, CanDelete: false),
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([global], null, Stamp));
        var createCalls = 0;
        api.CreateTarget = (_, _, _) =>
        {
            Interlocked.Increment(ref createCalls);
            return Task.FromResult(Handle<GameTarget>("op-target-create", new OperationFeed()));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var actions = host.ViewModel.Workspace.Actions;

        actions.CreateBuild("Coop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "1.20.1",
        });
        await host.PumpAsync();

        host.ViewModel.ConsentDialog.Should().BeNull("declared layout fields do not grant creation");
        createCalls.Should().Be(0);
    }

    [AvaloniaFact]
    public async Task CreateBuild_rechecks_declared_fields_before_opening_consent()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "main");
        var layout = new GameWorkspaceLayout("Home", GameTargetKind.Instance)
        {
            CreateFields =
            [
                new GameCreationField("version", "Version", Required: true),
                new GameCreationField("loader", "Loader", Choices: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fabric"] = "Fabric",
                }),
                new GameCreationField("loaderVersion", "Loader version", WhenSet: "loader"),
            ],
        };
        var card = WorkspaceTestData.Card(
            "eco:test",
            displayName: "Test Game",
            capabilities: new GameCapabilities { Workspace = layout });
        api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
        var global = WorkspaceTestData.Target("eco:test", "main", active: true, kind: GameTargetKind.Global) with
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: false),
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([global], null, Stamp));
        GameTargetCreateCommand? captured = null;
        var createCalls = 0;
        api.CreateTarget = (command, _, _) =>
        {
            Interlocked.Increment(ref createCalls);
            captured = command;
            return Task.FromResult(Handle<GameTarget>("op-target-create", feed));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var actions = host.ViewModel.Workspace.Actions;

        actions.Create("Missing required option");
        actions.CreateBuild("Coop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "1.20.1",
            ["surprise"] = "x",
        });
        actions.CreateBuild("Coop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "   ",
        });
        actions.CreateBuild("Coop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "1.20.1",
            ["loader"] = "unknown",
        });
        actions.CreateBuild("Coop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "1.20.1",
            ["loaderVersion"] = "1.2",
        });
        await host.PumpAsync();

        host.ViewModel.ConsentDialog.Should().BeNull("no refused option set may reach consent");
        createCalls.Should().Be(0);

        actions.CreateBuild("Coop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "1.20.1",
            ["loader"] = "fabric",
            ["loaderVersion"] = "   ",
        });
        var dialog = await WaitDialogAsync(host);
        dialog.Description.Should().Contain("Version: 1.20.1")
            .And.Contain("Loader: Fabric")
            .And.NotContain("Loader version");
        await ConfirmAndApplyAsync(host, dialog);

        createCalls.Should().Be(1);
        captured.Should().NotBeNull();
        captured!.Options.Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "1.20.1",
            ["loader"] = "fabric",
        });
    }

    [Fact]
    public void Creation_options_resolution_rejects_malformed_schema_and_hidden_or_invalid_values()
    {
        var fields = new[]
        {
            new GameCreationField("loader", "Loader", Choices: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fabric"] = "Fabric",
            }),
            new GameCreationField("loaderVersion", "Loader version", Required: true, WhenSet: "loader"),
            new GameCreationField("group", "Group"),
        };

        GameCreationOptions.TryResolve(fields, null, out var empty).Should().BeTrue();
        empty.Should().BeNull();
        GameCreationOptions.TryResolve(
            fields,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["group"] = "   " },
            out var blank).Should().BeTrue();
        blank.Should().BeNull("blank optional values are omitted and hidden required fields stay hidden");

        GameCreationOptions.TryResolve(
            fields,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["loader"] = " fabric ",
                ["loaderVersion"] = " 1.2 ",
                ["group"] = " Team ",
            },
            out var resolved).Should().BeTrue();
        resolved.Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["loader"] = "fabric",
            ["loaderVersion"] = "1.2",
            ["group"] = "Team",
        });

        GameCreationOptions.TryResolve(
            fields,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["loaderVersion"] = "1.2" },
            out _).Should().BeFalse("a hidden field cannot be submitted");
        GameCreationOptions.TryResolve(
            fields,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["loader"] = "fabric",
                ["loaderVersion"] = "   ",
            },
            out _).Should().BeFalse("a visible required field cannot be blank");
        GameCreationOptions.TryResolve(
            fields,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["loader"] = "forge" },
            out _).Should().BeFalse("choice ids must be declared");
        GameCreationOptions.TryResolve(
            fields,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["name"] = "x" },
            out _).Should().BeFalse("unexpected keys are refused");
        GameCreationOptions.TryResolve(
            [new GameCreationField("mode", "Mode", Choices: new Dictionary<string, string>())],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["mode"] = "x" },
            out _).Should().BeFalse("an empty choice list accepts no value");

        GameCreationOptions.TryResolve(
            [
                new GameCreationField("detail", "Detail", WhenSet: "mode"),
                new GameCreationField("mode", "Mode"),
            ],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "x",
                ["detail"] = "y",
            },
            out _).Should().BeFalse("a dependency must be declared earlier");
        GameCreationOptions.TryResolve(
            [new GameCreationField("detail", "Detail", WhenSet: "missing")],
            null,
            out _).Should().BeFalse("an unknown dependency is malformed");
        GameCreationOptions.TryResolve(
            [
                new GameCreationField("first", "First"),
                new GameCreationField("first", "First again"),
            ],
            null,
            out _).Should().BeFalse("duplicate keys are malformed");
        GameCreationOptions.TryResolve(
            [new GameCreationField(" ", "Blank key")],
            null,
            out _).Should().BeFalse("blank keys are malformed");
    }

    [AvaloniaFact]
    public async Task Checkpoint_uses_selected_backup_target_restores_current_checkpoint_and_refreshes_same_game()
    {
        var api = new ScriptedApplicationApi();
        var createFeed = new OperationFeed();
        var restoreFeed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        api.WatchOperation = (id, after, ct) =>
            (id == "op-checkpoint-create" ? createFeed : restoreFeed).Watch(id, after, ct);
        var main = WorkspaceTestData.Target("eco:test", "main", active: true) with
        {
            Capabilities = [GameTargetCapabilities.Launch, GameTargetCapabilities.Backup],
        };
        var alt = WorkspaceTestData.Target("eco:test", "alt", active: false) with
        {
            Capabilities = [GameTargetCapabilities.Launch, GameTargetCapabilities.Backup],
        };
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page([main, alt], null, Stamp));
        api.QueryCheckpoints = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.Checkpoint(query.GameId ?? "eco:test", "main", "ckpt-1")],
            null,
            Stamp));
        CheckpointCreateCommand? createCommand = null;
        CheckpointRestoreCommand? restoreCommand = null;
        var restoreCalls = 0;
        api.CreateCheckpoint = (command, _, _) =>
        {
            createCommand = command;
            return Task.FromResult(Handle<GameTargetCheckpoint>("op-checkpoint-create", createFeed));
        };
        api.RestoreCheckpoint = (command, _, _) =>
        {
            Interlocked.Increment(ref restoreCalls);
            restoreCommand = command;
            return Task.FromResult(Handle<GameTargetCheckpointRestore>("op-checkpoint-restore", restoreFeed));
        };
        var gameReads = new ConcurrentDictionary<string, int>();
        api.GetGame = (gameId, _) =>
        {
            gameReads.AddOrUpdate(gameId, 1, (_, count) => count + 1);
            return Task.FromResult(WorkspaceTestData.Card(gameId, displayName: "Test Game"));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;

        var saved = workspace.Checkpoints.Should().ContainSingle().Which;
        workspace.SelectTarget("alt");
        await host.PumpUntilAsync(() => workspace.SelectedTargetId == "alt");
        workspace.Checkpoints.Should().BeEmpty("checkpoints belong to an instance, not the entire game");
        workspace.Actions.Restore(saved);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a stale click cannot restore another instance");
        workspace.SelectTarget("main");
        await host.PumpUntilAsync(() => workspace.SelectedTargetId == "main");
        workspace.Checkpoints.Should().ContainSingle(checkpoint => checkpoint.Id == saved.Id);

        workspace.Actions.Restore(new WorkspaceCheckpointViewModel(
            WorkspaceTestData.Checkpoint("eco:test", "main", "missing")));
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a missing checkpoint is stale");
        restoreCalls.Should().Be(0);

        workspace.Actions.Checkpoint("before change");
        var createDialog = await WaitDialogAsync(host);
        await ConfirmAndApplyAsync(host, createDialog);

        createCommand.Should().NotBeNull();
        createCommand!.GameId.Should().Be("eco:test");
        createCommand.TargetId.Should().Be("main", "the selected backup-capable target is used");
        createCommand.Reason.Should().Be("before change");
        createCommand.Consent.Granted.Should().Equal(EffectKind.Write);

        var readsBefore = ReadCount(gameReads, "eco:test");
        createFeed.Emit(new OperationFinishedEvent(
            "op-checkpoint-create",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await host.PumpUntilAsync(() =>
            ReadCount(gameReads, "eco:test") > readsBefore
            && !workspace.IsLoadingWorkspace);
        await host.PumpUntilAsync(() => workspace.Checkpoints.Count > 0);

        workspace.Actions.Restore(workspace.Checkpoints[0]);
        var restoreDialog = await WaitDialogAsync(host);
        await ConfirmAndApplyAsync(host, restoreDialog);
        restoreCalls.Should().Be(1);
        restoreCommand.Should().NotBeNull();
        restoreCommand!.CheckpointId.Should().Be("ckpt-1");
        restoreCommand.Consent.Granted.Should().Equal(EffectKind.Write);
    }

    [AvaloniaFact]
    public async Task Content_toggle_move_and_sort_use_active_order_edit_flags_and_refresh_after_success()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var entries = new[]
        {
            new ContentEntry("mod-a", "Mod A", ContentKinds.Mod, "1.0", "local", Enabled: true) { Order = 0 },
            new ContentEntry("mod-b", "Mod B", ContentKinds.Mod, "1.0", "local", Enabled: true) { Order = 1 },
            new ContentEntry("mod-c", "Mod C", ContentKinds.Mod, "1.0", "local", Enabled: false) { Order = 2 },
        };
        var profile = WorkspaceTestData.Profile("eco:test", "default", entries: entries) with
        {
            Edit = new ContentEditView(Enabled: true, Order: true, Sort: true),
        };
        var profileReads = 0;
        api.QueryContentProfiles = (_, _) =>
        {
            Interlocked.Increment(ref profileReads);
            return Task.FromResult(WorkspaceTestData.Page([profile], null, Stamp));
        };
        ContentToggleCommand? toggleCommand = null;
        ContentOrderCommand? orderCommand = null;
        ContentSortCommand? sortCommand = null;
        api.SetContentEnabled = (command, _) =>
        {
            toggleCommand = command;
            return Task.FromResult(profile);
        };
        api.ReorderContent = (command, _) =>
        {
            orderCommand = command;
            return Task.FromResult(profile);
        };
        api.SortContent = (command, _) =>
        {
            sortCommand = command;
            return Task.FromResult(profile);
        };
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;
        var selected = workspace.SelectedProfile!;
        var a = selected.Entries.Single(entry => entry.Id == "mod-a");
        var b = selected.Entries.Single(entry => entry.Id == "mod-b");
        var c = selected.Entries.Single(entry => entry.Id == "mod-c");

        workspace.Actions.Move(c, -1);
        workspace.Actions.Move(a, -1);
        workspace.Actions.Move(a, 2);
        workspace.Actions.Move(b, 1);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("inactive or out-of-range moves are refused");
        orderCommand.Should().BeNull();

        workspace.Actions.Move(a, 1);
        var moveDialog = await WaitDialogAsync(host);
        var readsBeforeMove = profileReads;
        await ConfirmAndApplyAsync(host, moveDialog);
        orderCommand.Should().NotBeNull();
        orderCommand!.InstanceId.Should().Be("default");
        orderCommand.GameId.Should().Be("eco:test");
        orderCommand.EntryIds.Should().Equal("mod-b", "mod-a");
        orderCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        await host.PumpUntilAsync(() =>
            profileReads > readsBeforeMove && !workspace.IsLoadingWorkspace);

        var toggleEntry = workspace.SelectedProfile!.Entries.Single(entry => entry.Id == "mod-b");
        workspace.Actions.Toggle(toggleEntry);
        var toggleDialog = await WaitDialogAsync(host);
        var readsBeforeToggle = profileReads;
        await ConfirmAndApplyAsync(host, toggleDialog);
        toggleCommand.Should().NotBeNull();
        toggleCommand!.InstanceId.Should().Be("default");
        toggleCommand.GameId.Should().Be("eco:test");
        toggleCommand.EntryIds.Should().Equal("mod-b");
        toggleCommand.Enabled.Should().BeFalse();
        toggleCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        await host.PumpUntilAsync(() =>
            profileReads > readsBeforeToggle && !workspace.IsLoadingWorkspace);

        workspace.Actions.Sort();
        var sortDialog = await WaitDialogAsync(host);
        var readsBeforeSort = profileReads;
        await ConfirmAndApplyAsync(host, sortDialog);
        sortCommand.Should().NotBeNull();
        sortCommand!.InstanceId.Should().Be("default");
        sortCommand.GameId.Should().Be("eco:test");
        sortCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        await host.PumpUntilAsync(() =>
            profileReads > readsBeforeSort && !workspace.IsLoadingWorkspace);
    }

    [AvaloniaFact]
    public async Task Content_bulk_set_enabled_uses_one_preview_validates_entries_and_keeps_single_toggle()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var entries = new[]
        {
            new ContentEntry("mod-a", "Mod A", ContentKinds.Mod, "1.0", "local", Enabled: true) { Order = 0 },
            new ContentEntry("mod-b", "Mod B", ContentKinds.Mod, "1.0", "local", Enabled: false),
            new ContentEntry("mod-c", "Mod C", ContentKinds.Mod, "1.0", "local", Enabled: true) { Order = 2 },
            new ContentEntry("mod-locked", "Mod Locked", ContentKinds.Mod, "1.0", "local", Enabled: true)
            {
                Order = 3,
                Facts = new Dictionary<string, string>(StringComparer.Ordinal) { ["editable"] = "false" },
            },
        };
        var profile = WorkspaceTestData.Profile("eco:test", "main", entries: entries) with
        {
            Edit = new ContentEditView(Enabled: true, Order: true, Sort: true),
        };
        var alternate = WorkspaceTestData.Profile(
            "eco:test",
            "alt",
            active: false,
            entries:
            [
                new ContentEntry("mod-a", "Mod A", ContentKinds.Mod, "1.0", "local", Enabled: true),
            ]) with
        {
            Edit = new ContentEditView(Enabled: true, Order: true, Sort: true),
        };
        var profileReads = 0;
        api.QueryContentProfiles = (_, _) =>
        {
            Interlocked.Increment(ref profileReads);
            return Task.FromResult(WorkspaceTestData.Page([profile, alternate], null, Stamp));
        };
        ContentToggleCommand? toggleCommand = null;
        var toggleCalls = 0;
        api.SetContentEnabled = (command, _) =>
        {
            toggleCommand = command;
            Interlocked.Increment(ref toggleCalls);
            return Task.FromResult(command.InstanceId == "alt" ? alternate : profile);
        };
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;
        workspace.SelectedProfile.Should().NotBeNull();
        workspace.SelectedProfile!.InstanceId.Should().Be("main");
        var main = workspace.SelectedProfile;
        var a = main.Entries.Single(entry => entry.Id == "mod-a");
        var c = main.Entries.Single(entry => entry.Id == "mod-c");
        var locked = main.Entries.Single(entry => entry.Id == "mod-locked");

        workspace.Actions.SetEnabled([], true);
        workspace.Actions.SetEnabled([a, a], true);
        workspace.Actions.SetEnabled([a, locked], true);
        workspace.Actions.SetEnabled([locked], true);
        workspace.Actions.SetEnabled([a with { InstanceId = "alt" }], true);
        workspace.Actions.SetEnabled([a with { GameId = "eco:other" }], true);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("invalid bulk selections never open consent");
        toggleCalls.Should().Be(0);

        var readsBefore = profileReads;
        workspace.Actions.SetEnabled([a, c], false);
        var dialog = await WaitDialogAsync(host);
        toggleCalls.Should().Be(0, "opening consent must not write");
        await ConfirmAndApplyAsync(host, dialog);
        toggleCalls.Should().Be(1);
        toggleCommand!.GameId.Should().Be("eco:test");
        toggleCommand.InstanceId.Should().Be("main");
        toggleCommand.EntryIds.Should().Equal("mod-a", "mod-c");
        toggleCommand.Enabled.Should().BeFalse();
        toggleCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        await host.PumpUntilAsync(() => profileReads > readsBefore && !workspace.IsLoadingWorkspace);

        var current = workspace.SelectedProfile!.Entries.Single(entry => entry.Id == "mod-b");
        workspace.Actions.SetEnabled([current], true);
        var cancelDialog = await WaitDialogAsync(host);
        cancelDialog.CloseCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
        await host.PumpAsync();
        toggleCalls.Should().Be(1, "cancelled consent never writes");

        var stale = workspace.SelectedProfile!.Entries.Single(entry => entry.Id == "mod-a");
        await workspace.SelectInstanceAsync("alt");
        await host.PumpUntilAsync(() => workspace.SelectedProfile?.InstanceId == "alt");
        workspace.Actions.SetEnabled([stale], true);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("entries from the previous profile are stale");
        toggleCalls.Should().Be(1);
    }

    [AvaloniaFact]
    public async Task Content_move_and_move_to_use_full_active_order_with_filters_and_inactive_entries()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var profile = WorkspaceTestData.Profile(
            "eco:test",
            "main",
            entries:
            [
                new ContentEntry("mod-a", "Alpha", ContentKinds.Mod, "1.0", "local", Enabled: true) { Order = 0 },
                new ContentEntry("mod-b", "Beta", ContentKinds.Mod, "1.0", "local", Enabled: true) { Order = 1 },
                new ContentEntry("mod-c", "Gamma", ContentKinds.Mod, "1.0", "local", Enabled: true) { Order = 2 },
                new ContentEntry("mod-off", "Hidden", ContentKinds.Mod, "1.0", "local", Enabled: false),
            ]) with
        {
            Edit = new ContentEditView(Enabled: true, Order: true, Sort: true),
        };
        var profileReads = 0;
        api.QueryContentProfiles = (_, _) =>
        {
            Interlocked.Increment(ref profileReads);
            return Task.FromResult(WorkspaceTestData.Page([profile], null, Stamp));
        };
        ContentOrderCommand? orderCommand = null;
        var orderCalls = 0;
        api.ReorderContent = (command, _) =>
        {
            orderCommand = command;
            Interlocked.Increment(ref orderCalls);
            return Task.FromResult(profile);
        };
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;
        workspace.SelectedProfile!.InstanceId.Should().Be("main");

        workspace.ContentSearch = "Beta";
        await host.PumpAsync();
        workspace.VisibleEntries.Should().ContainSingle()
            .Which.Id.Should().Be("mod-b");

        var readsBeforeMove = profileReads;
        workspace.Actions.Move(workspace.VisibleEntries[0], 1);
        var moveDialog = await WaitDialogAsync(host);
        await ConfirmAndApplyAsync(host, moveDialog);
        orderCalls.Should().Be(1);
        orderCommand!.GameId.Should().Be("eco:test");
        orderCommand.InstanceId.Should().Be("main");
        orderCommand.EntryIds.Should().Equal("mod-a", "mod-c", "mod-b");
        orderCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        await host.PumpUntilAsync(() =>
            profileReads > readsBeforeMove && !workspace.IsLoadingWorkspace);

        workspace.VisibleEntries.Should().ContainSingle()
            .Which.Id.Should().Be("mod-b");
        var readsBeforeMoveTo = profileReads;
        workspace.Actions.MoveTo(workspace.VisibleEntries[0], 0);
        var moveToDialog = await WaitDialogAsync(host);
        await ConfirmAndApplyAsync(host, moveToDialog);
        orderCalls.Should().Be(2);
        orderCommand!.EntryIds.Should().Equal("mod-b", "mod-a", "mod-c");
        await host.PumpUntilAsync(() =>
            profileReads > readsBeforeMoveTo && !workspace.IsLoadingWorkspace);

        var entries = workspace.SelectedProfile!.Entries;
        var beta = entries.Single(entry => entry.Id == "mod-b");
        var gamma = entries.Single(entry => entry.Id == "mod-c");
        var inactive = entries.Single(entry => entry.Id == "mod-off");
        workspace.Actions.MoveTo(inactive, 0);
        workspace.Actions.MoveTo(beta, -1);
        workspace.Actions.MoveTo(beta, 3);
        workspace.Actions.MoveTo(gamma, 2);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull(
            "inactive, out-of-range and unchanged moves never open consent");
        orderCalls.Should().Be(2);
    }

    [AvaloniaFact]
    public async Task Content_update_check_and_apply_use_exact_selected_instance_and_refresh_after_consent()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "main");
        var main = WorkspaceTestData.Profile("eco:test", "main");
        var alt = WorkspaceTestData.Profile("eco:test", "alt", active: false);
        api.QueryContentProfiles = (_, _) =>
            Task.FromResult(WorkspaceTestData.Page([main, alt], null, Stamp));
        var updateQueries = new ConcurrentQueue<ContentUpdatesQuery>();
        var updateReads = 0;
        api.QueryContentUpdates = (query, _) =>
        {
            updateQueries.Enqueue(query);
            Interlocked.Increment(ref updateReads);
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.UpdateStatus("eco:test", query.InstanceId)],
                null,
                Stamp));
        };
        var checkFeed = new OperationFeed();
        var applyFeed = new OperationFeed();
        api.WatchOperation = (id, after, ct) =>
            (id == "op-update-check" ? checkFeed : applyFeed).Watch(id, after, ct);
        var checkPlans = new ConcurrentQueue<ContentUpdateCheckQuery>();
        var updatePlans = new ConcurrentQueue<ContentUpdatePlanQuery>();
        var checkCommands = new ConcurrentQueue<ContentUpdateCheckCommand>();
        var applyCommands = new ConcurrentQueue<ContentUpdateApplyCommand>();
        api.PlanContentUpdateCheck = (query, _) =>
        {
            checkPlans.Enqueue(query);
            return Task.FromResult(UpdatePlan("check-plan", "check-hash"));
        };
        api.CheckContentUpdate = (command, _, _) =>
        {
            checkCommands.Enqueue(command);
            return Task.FromResult(Handle<ContentUpdateCheckOutcome>("op-update-check", checkFeed));
        };
        api.PlanContentUpdate = (query, _) =>
        {
            updatePlans.Enqueue(query);
            return Task.FromResult(UpdatePlan("update-plan", "update-hash"));
        };
        api.ApplyContentUpdate = (command, _, _) =>
        {
            applyCommands.Enqueue(command);
            return Task.FromResult(Handle<ContentUpdateResult>("op-update-apply", applyFeed));
        };

        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;
        await workspace.SelectInstanceAsync("alt");
        await host.PumpUntilAsync(() => workspace.SelectedProfile?.InstanceId == "alt");
        workspace.SelectedProfile!.InstanceId.Should().Be("alt");

        workspace.Actions.CheckUpdates();
        var checkDialog = await WaitDialogAsync(host, planned: true);
        checkPlans.Should().ContainSingle()
            .Which.Should().Be(new ContentUpdateCheckQuery("eco:test", "alt"));
        checkCommands.Should().BeEmpty("planning a check must not run it");
        checkDialog.Grants.Select(grant => grant.Kind)
            .Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        var readsBeforeCheck = updateReads;
        await ConfirmAndApplyAsync(host, checkDialog);
        var check = checkCommands.Should().ContainSingle().Subject;
        check.GameId.Should().Be("eco:test");
        check.InstanceId.Should().Be("alt");
        check.Consent.PlanId.Should().Be("check-plan");
        check.Consent.PlanHash.Should().Be("check-hash");
        checkFeed.Emit(new OperationFinishedEvent(
            "op-update-check",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await host.PumpUntilAsync(() =>
            updateReads > readsBeforeCheck && !workspace.IsLoadingWorkspace);
        updateQueries.Last().InstanceId.Should().Be("alt");

        workspace.Actions.CheckUpdates();
        var cancelDialog = await WaitDialogAsync(host, planned: true);
        checkPlans.Count.Should().Be(2);
        cancelDialog.CloseCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
        await host.PumpAsync();
        checkCommands.Should().ContainSingle("dismissing a check plan never starts it");

        workspace.Actions.ApplyUpdates();
        var applyDialog = await WaitDialogAsync(host, planned: true);
        updatePlans.Should().ContainSingle()
            .Which.Should().Be(new ContentUpdatePlanQuery("eco:test", "alt"));
        applyCommands.Should().BeEmpty("planning an update must not apply it");
        var readsBeforeApply = updateReads;
        await ConfirmAndApplyAsync(host, applyDialog);
        var apply = applyCommands.Should().ContainSingle().Subject;
        apply.GameId.Should().Be("eco:test");
        apply.InstanceId.Should().Be("alt");
        apply.Consent.PlanId.Should().Be("update-plan");
        apply.Consent.PlanHash.Should().Be("update-hash");
        applyFeed.Emit(new OperationFinishedEvent(
            "op-update-apply",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await host.PumpUntilAsync(() =>
            updateReads > readsBeforeApply && !workspace.IsLoadingWorkspace);
        updateQueries.Last().InstanceId.Should().Be("alt");
    }

    [AvaloniaFact]
    public async Task Apply_deployment_requires_profile_flag_and_plans_for_selected_instance()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test", instanceId: "main");
        var requiresDeployment = false;
        var profile = WorkspaceTestData.Profile("eco:test", "main");
        api.QueryContentProfiles = (_, _) => Task.FromResult(WorkspaceTestData.Page(
            [profile with { RequiresDeployment = requiresDeployment }],
            null,
            Stamp));
        var feed = new OperationFeed();
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        var deploymentPlans = new ConcurrentQueue<DeploymentQuery>();
        var deploymentCommands = new ConcurrentQueue<DeploymentApplyCommand>();
        api.PlanDeployment = (query, _) =>
        {
            deploymentPlans.Enqueue(query);
            return Task.FromResult(new ContentDeploymentPlanView(
                "deploy-plan",
                "deploy-hash",
                true,
                [new Effect(EffectKind.Write, "content")],
                [EffectKind.Write],
                [],
                "eco:test",
                query.InstanceId ?? "main",
                query.Method,
                [],
                [],
                []));
        };
        api.ApplyDeployment = (command, _, _) =>
        {
            deploymentCommands.Enqueue(command);
            return Task.FromResult(Handle<ContentDeploymentResult>("op-deploy-apply", feed));
        };
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;

        workspace.Actions.ApplyDeployment();
        await host.PumpAsync();
        deploymentPlans.Should().BeEmpty("a profile without the deployment flag refuses");
        host.ViewModel.ConsentDialog.Should().BeNull();

        requiresDeployment = true;
        await workspace.RefreshAsync();
        await host.PumpUntilAsync(() => !workspace.IsLoadingWorkspace
            && workspace.SelectedProfile?.Profile.RequiresDeployment == true);
        workspace.Actions.ApplyDeployment();
        var dialog = await WaitDialogAsync(host, planned: true);
        deploymentPlans.Should().ContainSingle()
            .Which.Should().Be(new DeploymentQuery("main", "eco:test"));
        deploymentCommands.Should().BeEmpty("planning deployment must not write");
        await ConfirmAndApplyAsync(host, dialog);
        var command = deploymentCommands.Should().ContainSingle().Subject;
        command.InstanceId.Should().Be("main");
        command.GameId.Should().Be("eco:test");
        command.Consent.PlanId.Should().Be("deploy-plan");
        command.Consent.PlanHash.Should().Be("deploy-hash");
        feed.Emit(new OperationFinishedEvent(
            "op-deploy-apply",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await host.PumpUntilAsync(() =>
            host.Shell.Operations.GetSession("op-deploy-apply")?.Finished == true);
    }

    [AvaloniaFact]
    public async Task Operation_success_does_not_refresh_after_the_workspace_moved_to_another_game()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        var cardA = WorkspaceTestData.Card("eco:test", displayName: "Game A");
        var cardB = WorkspaceTestData.Card("eco:other", displayName: "Game B");
        var gameReads = new ConcurrentDictionary<string, int>();
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([cardA, cardB]));
        api.GetGame = (gameId, _) =>
        {
            gameReads.AddOrUpdate(gameId, 1, (_, count) => count + 1);
            return Task.FromResult(gameId == "eco:other" ? cardB : cardA);
        };
        api.QueryTargets = (query, _) =>
        {
            var gameId = query.GameId ?? "eco:test";
            var target = WorkspaceTestData.Target(gameId, "main", active: true) with
            {
                Capabilities = [GameTargetCapabilities.Launch, GameTargetCapabilities.Backup],
            };
            return Task.FromResult(WorkspaceTestData.Page([target], null, Stamp));
        };
        api.QueryCheckpoints = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.Checkpoint(query.GameId ?? "eco:test", "main", "ckpt-" + query.GameId)],
            null,
            Stamp));
        api.QueryContentProfiles = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.Profile(query.GameId ?? "eco:test", "default")],
            null,
            Stamp));
        api.QueryContentUpdates = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.UpdateStatus(query.GameId ?? "eco:test", "default")],
            null,
            Stamp));
        api.GetDeploymentState = (query, _) =>
            Task.FromResult(WorkspaceTestData.Deployment(query.InstanceId ?? "default"));
        api.CreateCheckpoint = (_, _, _) =>
            Task.FromResult(Handle<GameTargetCheckpoint>("op-checkpoint-a", feed));
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;

        workspace.Actions.Checkpoint("before change");
        var dialog = await WaitDialogAsync(host);
        await ConfirmAndApplyAsync(host, dialog);

        host.ViewModel.OpenGame("eco:other");
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive
                && workspace.GameId == "eco:other"
                && workspace.HasLoadedWorkspace
                && workspace.SelectedTarget is not null);
        var readsA = ReadCount(gameReads, "eco:test");
        var readsB = ReadCount(gameReads, "eco:other");

        feed.Emit(new OperationFinishedEvent(
            "op-checkpoint-a",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await host.PumpUntilAsync(() =>
            host.Shell.Operations.GetSession("op-checkpoint-a")?.Finished == true);
        await host.PumpAsync();

        ReadCount(gameReads, "eco:test").Should().Be(readsA, "the old game is no longer shown");
        ReadCount(gameReads, "eco:other").Should().Be(readsB, "success must never refresh the newly selected game");
    }

    [AvaloniaFact]
    public async Task Shell_refresh_sets_library_game_on_game_and_content_routes_only()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await OpenWorkspaceAsync(api);
        var workspace = host.ViewModel.Workspace;

        workspace.LibraryGame.Should().NotBeNull();
        workspace.LibraryGame!.NavigationId.Should().Be("eco:test");

        host.ViewModel.Navigate(new GameContentRoute("eco:test", "default"));
        await host.PumpUntilAsync(() => host.ViewModel.IsGameActive);
        await host.PumpAsync();
        workspace.LibraryGame.Should().NotBeNull();
        workspace.LibraryGame!.NavigationId.Should().Be("eco:test");

        host.ViewModel.Navigate(new LibraryRoute());
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryRouteActive);
        await host.PumpAsync();
        workspace.LibraryGame.Should().BeNull();
    }
}
