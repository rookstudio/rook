using System.Collections.Concurrent;
using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.GameWorkspace;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.GameWorkspace;

public sealed class GameWorkspaceViewModelTests
{
    private const string GameId = "eco:test";

    private static async Task<ApplicationStateCoordinator> StartInProcessStateAsync(
        ApplicationRuntime runtime)
    {
        var snapshot = runtime.State.Snapshot();
        var state = new ApplicationStateCoordinator(
            runtime.Api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(
                snapshot.Revision,
                snapshot.CatalogGeneration,
                snapshot.DaemonEpoch));
        await state.StartAsync();
        return state;
    }

    private static void ConfigureEmptySections(
        ScriptedApplicationApi api,
        string gameId = GameId,
        StateStamp? stamp = null)
    {
        var effective = stamp ?? new StateStamp("gen-1", 0, "epoch-1");
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, effective));
        };
        api.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, effective));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, effective));
        };
        api.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, effective));
        };
    }

    [Fact]
    public async Task Workspace_loading_flag_is_false_without_selection_after_clear_and_dispose()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        using var workspace = new GameWorkspaceViewModel(api);

        workspace.IsLoadingWorkspace.Should().BeFalse();

        await workspace.SelectGameAsync(GameId);
        workspace.IsLoadingWorkspace.Should().BeFalse();

        workspace.ClearSelection();
        workspace.IsLoadingWorkspace.Should().BeFalse();

        await workspace.SelectGameAsync(GameId);
        workspace.IsLoadingWorkspace.Should().BeFalse();
        workspace.Dispose();
        workspace.IsLoadingWorkspace.Should().BeFalse();
    }

    [Fact]
    public async Task Workspace_preview_staleness_tracks_card_identity_changes_without_state()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var identityId = "player-1";
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch,
                    selectedIdentityId: identityId));
            },
            PreviewLaunch = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.LaunchPlan());
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Target(GameId, "main", active: true)],
                null,
                stamp));
        };
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);
        var plan = await workspace.PreviewLaunchAsync();

        plan.Should().NotBeNull();
        workspace.IsLaunchPreviewStale.Should().BeFalse();
        workspace.CanUseLaunchPreview.Should().BeTrue();
        workspace.LaunchPreviewCommand!.IdentityId.Should().Be("player-1");

        identityId = "player-2";
        await workspace.RefreshAsync();

        workspace.Game!.SelectedIdentity!.Id.Should().Be("player-2");
        workspace.LaunchPreview.Should().NotBeNull();
        workspace.LaunchPreviewCommand!.IdentityId.Should().Be("player-1");
        workspace.IsLaunchPreviewStale.Should().BeTrue();
        workspace.CanUseLaunchPreview.Should().BeFalse();

        await workspace.PreviewLaunchAsync();

        workspace.IsLaunchPreviewStale.Should().BeFalse();
        workspace.CanUseLaunchPreview.Should().BeTrue();
        workspace.LaunchPreviewCommand!.IdentityId.Should().Be("player-2");
    }

    [Fact]
    public async Task Workspace_selecting_instance_clears_preview_and_pending_errors()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var previewFails = false;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            PreviewLaunch = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (previewFails)
                {
                    return Task.FromException<LaunchPlanView>(
                        WorkspaceTestData.ApiError(ApiErrorCodes.PlanNotApplicable));
                }
                return Task.FromResult(WorkspaceTestData.LaunchPlan());
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Deployment(query.InstanceId!));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Target(GameId, "main", active: true)],
                null,
                stamp));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DeploymentState!.InstanceId.Should().Be("main");
        (await workspace.PreviewLaunchAsync()).Should().NotBeNull();

        await workspace.SelectInstanceAsync("alt");

        workspace.SelectedInstanceId.Should().Be("alt");
        workspace.LaunchPreview.Should().BeNull();
        workspace.LaunchPreviewCommand.Should().BeNull();
        workspace.PreviewError.Should().BeNull();
        workspace.IsLoadingPreview.Should().BeFalse();
        workspace.CanUseLaunchPreview.Should().BeFalse();
        workspace.DeploymentState!.InstanceId.Should().Be("alt");

        (await workspace.PreviewLaunchAsync()).Should().NotBeNull();
        previewFails = true;
        (await workspace.PreviewLaunchAsync()).Should().BeNull();
        workspace.PreviewError!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        workspace.LaunchPreview.Should().BeNull();

        workspace.SelectInstance("main");

        workspace.SelectedInstanceId.Should().Be("main");
        workspace.LaunchPreview.Should().BeNull();
        workspace.LaunchPreviewCommand.Should().BeNull();
        workspace.PreviewError.Should().BeNull();
        workspace.CanUseLaunchPreview.Should().BeFalse();
        workspace.DeploymentState.Should().BeNull();
        workspace.HasLoadedDeployment.Should().BeFalse();

        previewFails = false;
        (await workspace.PreviewLaunchAsync()).Should().NotBeNull();
        workspace.SelectInstance(null);

        workspace.SelectedInstanceId.Should().BeNull();
        workspace.LaunchPreview.Should().BeNull();
        workspace.PreviewError.Should().BeNull();
        workspace.CanUseLaunchPreview.Should().BeFalse();
        workspace.DeploymentState.Should().BeNull();
    }

    [Fact]
    public async Task Workspace_no_target_preview_cancels_in_flight_explicit_preview()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewToken = CancellationToken.None;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            PreviewLaunch = async (_, ct) =>
            {
                previewToken = ct;
                started.TrySetResult();
                await release.Task;
                return WorkspaceTestData.LaunchPlan();
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        using var workspace = new GameWorkspaceViewModel(api);
        await workspace.SelectGameAsync(GameId);

        var pending = workspace.PreviewLaunchAsync(new LaunchCommand(GameId, "ghost"));
        await started.Task.TimeoutAsync();
        workspace.IsLoadingPreview.Should().BeTrue();

        var missing = await workspace.PreviewLaunchAsync();

        missing.Should().BeNull();
        workspace.PreviewError!.Code.Should().Be(DesktopErrorCodes.LaunchTargetRequired);
        workspace.LaunchPreview.Should().BeNull();
        workspace.LaunchPreviewCommand.Should().BeNull();
        workspace.IsLoadingPreview.Should().BeFalse();
        previewToken.IsCancellationRequested.Should().BeTrue();

        release.TrySetResult();
        var late = await pending.TimeoutAsync();

        late.Should().BeNull();
        workspace.PreviewError!.Code.Should().Be(DesktopErrorCodes.LaunchTargetRequired);
        workspace.LaunchPreview.Should().BeNull();
        workspace.LaunchPreviewCommand.Should().BeNull();
        workspace.IsLoadingPreview.Should().BeFalse();
    }

    [Fact]
    public async Task Workspace_switch_ignores_late_failures_from_previous_game()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var gameAEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gameARelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gameAFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deployBEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deployBRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deployBFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewCEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewCRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockBDeployment = false;
        var blockCPreview = false;
        var api = new ScriptedApplicationApi
        {
            GetGame = async (gameId, _) =>
            {
                if (gameId == "game-a")
                {
                    gameAEntered.TrySetResult();
                    await gameARelease.Task;
                    gameAFailed.TrySetResult();
                    throw WorkspaceTestData.ApiError(ApiErrorCodes.Failed, "game A failed late");
                }
                return WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch,
                    selectedIdentityId: "player-1");
            },
            QueryTargets = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<GameTarget>(
                    query.GameId == "game-c"
                        ? [WorkspaceTestData.Target("game-c", "main", active: true)]
                        : [],
                    null,
                    stamp));
            },
            QueryCheckpoints = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, stamp));
            },
            QueryContentProfiles = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var gameId = query.GameId ?? string.Empty;
                return Task.FromResult(WorkspaceTestData.Page<ContentProfile>(
                    gameId is "game-b" or "game-c"
                        ? [WorkspaceTestData.Profile(gameId, "main", active: true)]
                        : [],
                    null,
                    stamp));
            },
            QueryContentUpdates = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, stamp));
            },
            GetDeploymentState = async (query, _) =>
            {
                if (blockBDeployment && query.GameId == "game-b")
                {
                    deployBEntered.TrySetResult();
                    await deployBRelease.Task;
                    deployBFailed.TrySetResult();
                    throw WorkspaceTestData.ApiError(ApiErrorCodes.Failed, "deployment B failed late");
                }
                return WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: "rev-" + query.GameId);
            },
            PreviewLaunch = async (command, _) =>
            {
                if (blockCPreview && command.GameId == "game-c")
                {
                    previewCEntered.TrySetResult();
                    await previewCRelease.Task;
                    throw WorkspaceTestData.ApiError(ApiErrorCodes.Failed, "preview C failed late");
                }
                return WorkspaceTestData.LaunchPlan(planId: "plan-" + command.GameId);
            },
        };
        using var workspace = new GameWorkspaceViewModel(api);

        var first = workspace.SelectGameAsync("game-a");
        await gameAEntered.Task.TimeoutAsync();
        await workspace.SelectGameAsync("game-b");

        workspace.GameId.Should().Be("game-b");
        workspace.Game!.GameId.Should().Be("game-b");
        workspace.GameError.Should().BeNull();
        workspace.HasLoadedWorkspace.Should().BeTrue();

        gameARelease.TrySetResult();
        await gameAFailed.Task.TimeoutAsync();
        await first.TimeoutAsync();
        await Task.Delay(25);
        workspace.GameId.Should().Be("game-b");
        workspace.Game!.GameId.Should().Be("game-b");
        workspace.GameError.Should().BeNull();
        workspace.IsLoadingGame.Should().BeFalse();
        workspace.HasLoadedWorkspace.Should().BeTrue();

        blockBDeployment = true;
        var deploymentPending = workspace.LoadDeploymentStateAsync();
        await deployBEntered.Task.TimeoutAsync();
        await workspace.SelectGameAsync("game-c");

        workspace.GameId.Should().Be("game-c");
        workspace.Game!.GameId.Should().Be("game-c");
        workspace.DeploymentState!.Revision.Should().Be("rev-game-c");
        workspace.DeploymentError.Should().BeNull();
        blockBDeployment = false;

        deployBRelease.TrySetResult();
        await deployBFailed.Task.TimeoutAsync();
        await deploymentPending.TimeoutAsync();
        workspace.GameId.Should().Be("game-c");
        workspace.Game!.GameId.Should().Be("game-c");
        workspace.DeploymentState!.Revision.Should().Be("rev-game-c");
        workspace.DeploymentError.Should().BeNull();
        workspace.HasLoadedWorkspace.Should().BeTrue();

        blockCPreview = true;
        var previewPending = workspace.PreviewLaunchAsync();
        await previewCEntered.Task.TimeoutAsync();
        await workspace.SelectGameAsync("game-b");

        workspace.GameId.Should().Be("game-b");
        workspace.Game!.GameId.Should().Be("game-b");
        workspace.PreviewError.Should().BeNull();
        workspace.LaunchPreview.Should().BeNull();
        blockCPreview = false;

        previewCRelease.TrySetResult();
        (await previewPending.TimeoutAsync()).Should().BeNull();
        workspace.GameId.Should().Be("game-b");
        workspace.GameError.Should().BeNull();
        workspace.PreviewError.Should().BeNull();
        workspace.LaunchPreview.Should().BeNull();
        workspace.IsLoadingPreview.Should().BeFalse();
        workspace.HasLoadedWorkspace.Should().BeTrue();
    }

    [Fact]
    public async Task Workspace_loads_readonly_sections_preserves_selection_and_previews_launch_plan()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var gameCalls = 0;
        var targetQueries = new ConcurrentQueue<TargetsQuery>();
        var checkpointQueries = new ConcurrentQueue<CheckpointQuery>();
        var profileQueries = new ConcurrentQueue<ContentProfilesQuery>();
        var updateQueries = new ConcurrentQueue<ContentUpdatesQuery>();
        var deploymentQueries = new ConcurrentQueue<DeploymentQuery>();
        var previewCommands = new ConcurrentQueue<LaunchCommand>();
        var deploymentCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                gameCalls++;
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    displayName: "Test Game",
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch,
                    capabilities: new GameCapabilities
                    {
                        CanLaunch = true,
                        HasMods = true,
                        ContributesInstances = true,
                    },
                    selectedIdentityId: "player-1"));
            },
            QueryTargets = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                targetQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Page(
                    [
                        WorkspaceTestData.Target(GameId, "main", active: true),
                        WorkspaceTestData.Target(GameId, "alt"),
                    ],
                    null,
                    stamp));
            },
            QueryCheckpoints = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                checkpointQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Page(
                    [WorkspaceTestData.Checkpoint(GameId, "main", "cp-1")],
                    null,
                    stamp));
            },
            QueryContentProfiles = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                profileQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Page(
                    [
                        WorkspaceTestData.Profile(GameId, "alt-profile", active: false),
                        WorkspaceTestData.Profile(GameId, "main", active: true),
                    ],
                    null,
                    stamp));
            },
            QueryContentUpdates = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                updateQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Page(
                    [WorkspaceTestData.UpdateStatus(GameId, "main", available: true)],
                    null,
                    stamp));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                deploymentQueries.Enqueue(query);
                var call = Interlocked.Increment(ref deploymentCalls);
                return Task.FromResult(WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: $"rev-{call}"));
            },
            PreviewLaunch = (command, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                previewCommands.Enqueue(command);
                return Task.FromResult(WorkspaceTestData.LaunchPlan());
            },
        };
        using var workspace = new GameWorkspaceViewModel(api, pageSize: 10);

        workspace.HasSelection.Should().BeFalse();
        workspace.Game.Should().BeNull();
        workspace.Targets.Should().BeEmpty();
        workspace.ContentProfiles.Should().BeEmpty();

        await workspace.SelectGameAsync(GameId);

        workspace.GameId.Should().Be(GameId);
        workspace.HasSelection.Should().BeTrue();
        workspace.Game!.GameId.Should().Be(GameId);
        workspace.Game.DisplayName.Should().Be("Test Game");
        workspace.GameStamp.Should().Be(stamp);
        workspace.GameError.Should().BeNull();
        workspace.IsLoadingGame.Should().BeFalse();
        workspace.HasLoadedGame.Should().BeTrue();
        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.IsLoadingWorkspace.Should().BeFalse();

        workspace.TargetsStamp.Should().Be(stamp);
        workspace.Targets.Select(target => target.Id).Should().Equal("main", "alt");
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedTarget!.Id.Should().Be("main");
        workspace.HasLoadedTargets.Should().BeTrue();
        workspace.IsTargetsEmpty.Should().BeFalse();
        workspace.TargetsError.Should().BeNull();
        targetQueries.Should().ContainSingle()
            .Which.GameId.Should().Be(GameId);

        workspace.CheckpointsStamp.Should().Be(stamp);
        workspace.Checkpoints.Should().ContainSingle()
            .Which.Id.Should().Be("cp-1");
        workspace.CheckpointsError.Should().BeNull();
        checkpointQueries.Should().ContainSingle()
            .Which.GameId.Should().Be(GameId);

        workspace.ContentProfilesStamp.Should().Be(stamp);
        workspace.ContentProfiles.Select(profile => profile.InstanceId)
            .Should().Equal("alt-profile", "main");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.ContentProfilesError.Should().BeNull();
        workspace.IsContentProfilesUnavailable.Should().BeFalse();
        profileQueries.Should().ContainSingle()
            .Which.GameId.Should().Be(GameId);

        workspace.ContentUpdatesStamp.Should().Be(stamp);
        workspace.ContentUpdates.Should().ContainSingle()
            .Which.Available.Should().BeTrue();
        workspace.ContentUpdatesError.Should().BeNull();
        var updateQuery = updateQueries.Should().ContainSingle().Subject;
        updateQuery.GameId.Should().Be(GameId);
        updateQuery.InstanceId.Should().Be("main");

        workspace.DeploymentState!.InstanceId.Should().Be("main");
        workspace.DeploymentState.Revision.Should().Be("rev-1");
        workspace.DeploymentError.Should().BeNull();
        workspace.HasLoadedDeployment.Should().BeTrue();
        deploymentQueries.Should().ContainSingle()
            .Which.Should().Be(new DeploymentQuery("main", GameId));
        gameCalls.Should().Be(1);

        var command = workspace.DefaultLaunchCommand;
        command.Should().Be(new LaunchCommand(GameId, "main", IdentityId: "player-1"));
        var plan = await workspace.PreviewLaunchAsync();
        plan.Should().NotBeNull();
        workspace.LaunchPreview.Should().BeSameAs(plan);
        workspace.LaunchPreviewCommand!.TargetId.Should().Be("main");
        workspace.PreviewError.Should().BeNull();
        workspace.IsLoadingPreview.Should().BeFalse();
        workspace.IsLaunchPreviewStale.Should().BeFalse();
        workspace.CanUseLaunchPreview.Should().BeTrue();
        previewCommands.Should().ContainSingle()
            .Which.Should().Be(new LaunchCommand(GameId, "main", IdentityId: "player-1"));

        workspace.SelectTarget("alt");
        workspace.SelectedTargetId.Should().Be("alt");
        workspace.LaunchPreview.Should().BeNull();
        workspace.DefaultLaunchCommand!.TargetId.Should().Be("alt");
        await workspace.PreviewLaunchAsync();
        workspace.LaunchPreview.Should().NotBeNull();
        previewCommands.Last().TargetId.Should().Be("alt");

        await workspace.RefreshAsync();

        gameCalls.Should().Be(2);
        workspace.GameStamp.Should().Be(stamp);
        workspace.SelectedTargetId.Should().Be("alt");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DeploymentState!.Revision.Should().Be("rev-2");
        workspace.TargetsError.Should().BeNull();
        workspace.CheckpointsError.Should().BeNull();
        workspace.ContentProfilesError.Should().BeNull();
        workspace.ContentUpdatesError.Should().BeNull();
        workspace.DeploymentError.Should().BeNull();
        workspace.LaunchPreview.Should().NotBeNull();
    }

    [Fact]
    public async Task Workspace_presents_empty_unavailable_sections_and_missing_game_refusal()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch,
                    capabilities: new GameCapabilities { HasMods = false }));
            },
            QueryTargets = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, stamp));
            },
            QueryCheckpoints = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, stamp));
            },
            QueryContentProfiles = (_, _) => Task.FromException<Page<ContentProfile>>(
                WorkspaceTestData.ApiError(ContentErrorCodes.NoGame)),
            QueryContentUpdates = (_, _) => Task.FromException<Page<ContentUpdateStatus>>(
                WorkspaceTestData.ApiError(ContentUpdateErrorCodes.NoCapability)),
        };
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);

        workspace.GameError.Should().BeNull();
        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.Targets.Should().BeEmpty();
        workspace.HasLoadedTargets.Should().BeTrue();
        workspace.IsTargetsEmpty.Should().BeTrue();
        workspace.TargetsError.Should().BeNull();
        workspace.Checkpoints.Should().BeEmpty();
        workspace.HasLoadedCheckpoints.Should().BeTrue();
        workspace.IsCheckpointsEmpty.Should().BeTrue();
        workspace.CheckpointsError.Should().BeNull();
        workspace.ContentProfilesError!.Code.Should().Be(ContentErrorCodes.NoGame);
        workspace.IsContentProfilesUnavailable.Should().BeTrue();
        workspace.IsContentProfilesEmpty.Should().BeFalse();
        workspace.SelectedInstanceId.Should().BeNull();
        workspace.DeploymentState.Should().BeNull();
        workspace.DeploymentError.Should().BeNull();
        workspace.HasLoadedDeployment.Should().BeFalse();
        workspace.ContentUpdatesError!.Code.Should().Be(ContentUpdateErrorCodes.NoCapability);
        workspace.IsContentUpdatesUnavailable.Should().BeTrue();
        workspace.ContentUpdates.Should().BeEmpty();
        workspace.IsContentUpdatesEmpty.Should().BeFalse();

        var missingCalls = 0;
        var missing = new ScriptedApplicationApi
        {
            GetGame = (gameId, _) => Task.FromException<GameCard>(
                WorkspaceTestData.ApiError(
                    ApiErrorCodes.GameNotFound,
                    $"No installed game contribution owns '{gameId}'.")),
            QueryTargets = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref missingCalls);
                return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, stamp));
            },
        };
        using var missingWorkspace = new GameWorkspaceViewModel(missing);

        await missingWorkspace.SelectGameAsync(GameId);

        missingWorkspace.GameError!.Code.Should().Be(ApiErrorCodes.GameNotFound);
        missingWorkspace.Game.Should().BeNull();
        missingWorkspace.HasLoadedGame.Should().BeFalse();
        missingWorkspace.HasLoadedWorkspace.Should().BeFalse();
        missingWorkspace.Targets.Should().BeEmpty();
        missingCalls.Should().Be(0, "sections are not queried when the game card does not exist");

        missing.GetGame = (gameId, _) => Task.FromResult(WorkspaceTestData.Card(gameId));
        missing.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, stamp));
        };
        missing.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, stamp));
        };
        missing.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, stamp));
        };

        await missingWorkspace.SelectGameAsync(GameId);

        missingWorkspace.GameError.Should().BeNull();
        missingWorkspace.Game.Should().NotBeNull();
        missingWorkspace.HasLoadedWorkspace.Should().BeTrue();
        missingCalls.Should().Be(1);
    }

    [Theory]
    [InlineData(ContentUpdateErrorCodes.NoCapability, true)]
    [InlineData(ContentUpdateErrorCodes.NotOwned, true)]
    [InlineData(ApiErrorCodes.CapabilityUnavailable, true)]
    [InlineData(ContentUpdateErrorCodes.CheckFailed, false)]
    public async Task Workspace_classifies_content_update_errors(
        string code,
        bool unavailable)
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(gameId));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryContentUpdates = (_, _) => Task.FromException<Page<ContentUpdateStatus>>(
            WorkspaceTestData.ApiError(code));
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);

        workspace.ContentUpdatesError!.Code.Should().Be(code);
        workspace.IsContentUpdatesUnavailable.Should().Be(unavailable);
    }

    [Fact]
    public async Task Workspace_queries_content_updates_for_exact_selected_instance_and_reloads()
    {
        await using var rig = await StateRig.CreateAsync();
        var updateQueries = new ConcurrentQueue<ContentUpdatesQuery>();
        rig.Api.GetGame = (gameId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Card(
                gameId,
                generation: stamp.CatalogGeneration,
                revision: stamp.Revision,
                epoch: stamp.DaemonEpoch));
        };
        rig.Api.QueryTargets = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Target(GameId, "main", active: true)],
                null,
                rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryCheckpoints = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>(
                [],
                null,
                rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryContentProfiles = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryContentUpdates = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            updateQueries.Enqueue(query);
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.UpdateStatus(GameId, query.InstanceId)],
                null,
                rig.State.CurrentStamp!.Value));
        };
        rig.Api.GetDeploymentState = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Deployment(query.InstanceId!));
        };
        using var workspace = new GameWorkspaceViewModel(rig.Api, rig.State, pageSize: 10);

        await workspace.SelectGameAsync(GameId);

        var initial = updateQueries.Should().ContainSingle().Subject;
        initial.GameId.Should().Be(GameId);
        initial.InstanceId.Should().Be("main");

        await workspace.SelectInstanceAsync("alt");
        await AsyncWait.UntilAsync(
            () => updateQueries.Any(query => query.InstanceId == "alt")
                && workspace.ContentUpdatesStamp is not null
                && !workspace.IsLoadingContentUpdates,
            because: "selecting an instance requeries updates for that exact instance");
        updateQueries.Last().InstanceId.Should().Be("alt");
        workspace.ContentUpdates.Should().ContainSingle()
            .Which.InstanceId.Should().Be("alt");

        workspace.SelectInstance("main");
        await AsyncWait.UntilAsync(
            () => updateQueries.Last().InstanceId == "main"
                && !workspace.IsLoadingContentUpdates,
            because: "returning to an instance requeries updates for that exact instance");
        var updateCalls = updateQueries.Count;
        await rig.EmitAndWaitAsync(Stamps.Domain(
            1,
            "content-updates",
            gameId: GameId,
            instanceId: "main"));
        await AsyncWait.UntilAsync(
            () => updateQueries.Count > updateCalls
                && workspace.ContentUpdatesStamp == new StateStamp("gen-1", 1, "epoch-1")
                && !workspace.IsLoadingContentUpdates,
            because: "a content-updates domain event requeries the selected instance");
        updateQueries.Last().InstanceId.Should().Be("main");
        workspace.ContentUpdates.Should().ContainSingle()
            .Which.InstanceId.Should().Be("main");
    }

    [Fact]
    public async Task Workspace_pages_targets_and_stale_cursor_restarts_first_page()
    {
        var stamp0 = new StateStamp("gen-1", 0, "epoch-1");
        var stamp1 = new StateStamp("gen-1", 1, "epoch-1");
        var cursors = new List<string?>();
        var targetsPageCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp1.CatalogGeneration,
                    revision: stamp1.Revision,
                    epoch: stamp1.DaemonEpoch));
            },
        };
        ConfigureEmptySections(api, stamp: stamp1);
        api.QueryTargets = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var cursor = query.Page?.Cursor;
            cursors.Add(cursor);
            if (cursor == "c1")
            {
                return Task.FromException<Page<GameTarget>>(
                    WorkspaceTestData.ApiError(ApiErrorCodes.StaleCursor));
            }
            var page = Interlocked.Increment(ref targetsPageCalls);
            return Task.FromResult(page == 1
                ? WorkspaceTestData.Page(
                    [
                        WorkspaceTestData.Target(GameId, "a", active: true),
                        WorkspaceTestData.Target(GameId, "b"),
                    ],
                    "c1",
                    stamp0)
                : WorkspaceTestData.Page(
                    [WorkspaceTestData.Target(GameId, "c", active: true)],
                    null,
                    stamp1));
        };
        using var workspace = new GameWorkspaceViewModel(api, pageSize: 2);

        await workspace.SelectGameAsync(GameId);

        workspace.Targets.Select(target => target.Id).Should().Equal("a", "b");
        workspace.TargetsNextCursor.Should().Be("c1");
        workspace.TargetsHasMore.Should().BeTrue();
        workspace.SelectedTargetId.Should().Be("a");
        workspace.TargetsStamp.Should().Be(stamp0);

        await workspace.LoadMoreTargetsAsync();

        workspace.TargetsError.Should().BeNull();
        workspace.Targets.Select(target => target.Id).Should().Equal("c");
        workspace.TargetsHasMore.Should().BeFalse();
        workspace.TargetsNextCursor.Should().BeNull();
        workspace.TargetsStamp.Should().Be(stamp1);
        workspace.SelectedTargetId.Should().Be("c");
        cursors.Should().Equal(null, "c1", null);
    }

    [Fact]
    public async Task Workspace_pages_checkpoints_profiles_and_updates_with_bounded_page_size()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var targetCursors = new List<string?>();
        var checkpointCursors = new List<string?>();
        var profileCursors = new List<string?>();
        var updateCursors = new List<string?>();
        var targetFirst = 0;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            QueryTargets = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                targetCursors.Add(query.Page?.Cursor);
                return Task.FromResult(query.Page?.Cursor is null
                    ? WorkspaceTestData.Page(
                        [WorkspaceTestData.Target(GameId, Interlocked.Increment(ref targetFirst) + "a")],
                        "targets-next",
                        stamp)
                    : WorkspaceTestData.Page(
                        [WorkspaceTestData.Target(GameId, "target-second")],
                        null,
                        stamp));
            },
            QueryCheckpoints = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                checkpointCursors.Add(query.Page?.Cursor);
                return Task.FromResult(query.Page?.Cursor is null
                    ? WorkspaceTestData.Page(
                        [WorkspaceTestData.Checkpoint(GameId, "main", "cp-a")],
                        "checkpoints-next",
                        stamp)
                    : WorkspaceTestData.Page(
                        [WorkspaceTestData.Checkpoint(GameId, "main", "cp-second")],
                        null,
                        stamp));
            },
            QueryContentProfiles = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                profileCursors.Add(query.Page?.Cursor);
                return Task.FromResult(query.Page?.Cursor is null
                    ? WorkspaceTestData.Page(
                        [WorkspaceTestData.Profile(GameId, "main", active: true)],
                        "profiles-next",
                        stamp)
                    : WorkspaceTestData.Page(
                        [WorkspaceTestData.Profile(GameId, "alt", active: false)],
                        null,
                        stamp));
            },
            QueryContentUpdates = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                updateCursors.Add(query.Page?.Cursor);
                return Task.FromResult(query.Page?.Cursor is null
                    ? WorkspaceTestData.Page(
                        [WorkspaceTestData.UpdateStatus(GameId, "main")],
                        "updates-next",
                        stamp)
                    : WorkspaceTestData.Page(
                        [WorkspaceTestData.UpdateStatus(GameId, "alt", available: true)],
                        null,
                        stamp));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Deployment(query.InstanceId!));
            },
        };
        using var workspace = new GameWorkspaceViewModel(api, pageSize: 1);

        await workspace.SelectGameAsync(GameId);

        workspace.Targets.Should().HaveCount(1);
        workspace.TargetsHasMore.Should().BeTrue();
        workspace.Checkpoints.Should().HaveCount(1);
        workspace.CheckpointsHasMore.Should().BeTrue();
        workspace.ContentProfiles.Should().HaveCount(1);
        workspace.ContentProfilesHasMore.Should().BeTrue();
        workspace.ContentUpdates.Should().HaveCount(1);
        workspace.ContentUpdatesHasMore.Should().BeTrue();

        await workspace.LoadMoreTargetsAsync();
        await workspace.LoadMoreCheckpointsAsync();
        await workspace.LoadMoreContentProfilesAsync();
        await workspace.LoadMoreContentUpdatesAsync();

        workspace.Targets.Should().HaveCount(2);
        workspace.TargetsHasMore.Should().BeFalse();
        workspace.Checkpoints.Select(cp => cp.Id).Should().Equal("cp-a", "cp-second");
        workspace.CheckpointsHasMore.Should().BeFalse();
        workspace.ContentProfiles.Select(profile => profile.InstanceId)
            .Should().Equal("main", "alt");
        workspace.ContentProfilesHasMore.Should().BeFalse();
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.ContentUpdates.Select(update => update.InstanceId)
            .Should().Equal("main", "alt");
        workspace.ContentUpdatesHasMore.Should().BeFalse();
        targetCursors.Should().Equal(null, "targets-next");
        checkpointCursors.Should().Equal(null, "checkpoints-next");
        profileCursors.Should().Equal(null, "profiles-next");
        updateCursors.Should().Equal(null, "updates-next");
        workspace.TargetsError.Should().BeNull();
        workspace.CheckpointsError.Should().BeNull();
        workspace.ContentProfilesError.Should().BeNull();
        workspace.ContentUpdatesError.Should().BeNull();
    }

    [Fact]
    public async Task Workspace_selects_instances_loads_deployment_and_reports_unavailability()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var deploymentQueries = new ConcurrentQueue<DeploymentQuery>();
        var failDeployment = false;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                deploymentQueries.Enqueue(query);
                if (failDeployment)
                {
                    return Task.FromException<ContentDeploymentState>(
                        WorkspaceTestData.ApiError(ContentDeploymentErrorCodes.NoCapability));
                }
                return Task.FromResult(WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: "rev-" + query.InstanceId));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DeploymentState!.Revision.Should().Be("rev-main");
        workspace.IsDeploymentUnavailable.Should().BeFalse();

        await workspace.SelectInstanceAsync("alt");

        workspace.SelectedInstanceId.Should().Be("alt");
        workspace.DeploymentState!.InstanceId.Should().Be("alt");
        workspace.DeploymentState.Revision.Should().Be("rev-alt");
        workspace.DeploymentError.Should().BeNull();
        workspace.HasLoadedDeployment.Should().BeTrue();
        deploymentQueries.Last().Should().Be(new DeploymentQuery("alt", GameId));

        failDeployment = true;
        await workspace.SelectInstanceAsync("main");

        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DeploymentState.Should().BeNull();
        workspace.DeploymentError!.Code.Should().Be(ContentDeploymentErrorCodes.NoCapability);
        workspace.IsDeploymentUnavailable.Should().BeTrue();
        workspace.HasLoadedDeployment.Should().BeFalse();

        failDeployment = false;
        await workspace.LoadDeploymentStateAsync();

        workspace.DeploymentState!.Revision.Should().Be("rev-main");
        workspace.DeploymentError.Should().BeNull();
        workspace.IsDeploymentUnavailable.Should().BeFalse();
        workspace.HasLoadedDeployment.Should().BeTrue();

        workspace.SelectInstance(null);

        workspace.SelectedInstanceId.Should().BeNull();
        workspace.DeploymentState.Should().BeNull();
        workspace.DeploymentError.Should().BeNull();
        workspace.HasLoadedDeployment.Should().BeFalse();
        await FluentActions.Awaiting(() => workspace.LoadDeploymentStateAsync())
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Workspace_preview_requires_target_surfaces_refusal_and_respects_cancellation()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var previewCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            PreviewLaunch = (command, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref previewCalls);
                return Task.FromException<LaunchPlanView>(
                    WorkspaceTestData.ApiError(ApiErrorCodes.PlanNotApplicable));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);

        workspace.SelectedTargetId.Should().BeNull();
        workspace.DefaultLaunchCommand.Should().BeNull();
        workspace.CanUseLaunchPreview.Should().BeFalse();
        var missing = await workspace.PreviewLaunchAsync();
        missing.Should().BeNull();
        workspace.PreviewError!.Code.Should().Be(DesktopErrorCodes.LaunchTargetRequired);
        previewCalls.Should().Be(0);

        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Target(GameId, "main", active: true)],
                null,
                stamp));
        };
        await workspace.LoadTargetsAsync();
        workspace.SelectedTargetId.Should().Be("main");
        workspace.PreviewError.Should().BeNull();
        workspace.DefaultLaunchCommand.Should().NotBeNull();

        var refused = await workspace.PreviewLaunchAsync();
        refused.Should().BeNull();
        workspace.LaunchPreview.Should().BeNull();
        workspace.PreviewError!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        workspace.PreviewError.SuggestedActions.Select(action => action.Kind)
            .Should().Contain(PresentedActionKinds.ReviewPlan);
        workspace.IsLoadingPreview.Should().BeFalse();
        workspace.IsLaunchPreviewStale.Should().BeFalse();
        previewCalls.Should().Be(1);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = false;
        api.PreviewLaunch = async (_, ct) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("unreachable");
            }
            catch (OperationCanceledException)
            {
                canceled = true;
                throw;
            }
        };
        using var cts = new CancellationTokenSource();
        var pending = workspace.PreviewLaunchAsync(cts.Token);
        await started.Task.TimeoutAsync();
        cts.Cancel();
        await FluentActions.Awaiting(() => pending).Should().ThrowAsync<OperationCanceledException>();

        canceled.Should().BeTrue();
        workspace.IsLoadingPreview.Should().BeFalse();
        workspace.LaunchPreview.Should().BeNull();
        workspace.PreviewError.Should().BeNull();
    }

    [Fact]
    public async Task Workspace_concurrent_select_joins_single_load_and_cancellation_stops_host_call()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var tokenCanceled = false;
        var api = new ScriptedApplicationApi
        {
            GetGame = async (gameId, ct) =>
            {
                Interlocked.Increment(ref calls);
                started.TrySetResult();
                try
                {
                    await release.Task.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    tokenCanceled = true;
                    throw;
                }
                return WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch);
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        using var workspace = new GameWorkspaceViewModel(api);
        using var cts = new CancellationTokenSource();
        var first = workspace.SelectGameAsync(GameId, cts.Token);
        await started.Task.TimeoutAsync();
        var joined = workspace.SelectGameAsync(GameId);

        calls.Should().Be(1, "a concurrent select joins the active load");
        cts.Cancel();

        await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => joined).Should().ThrowAsync<OperationCanceledException>();

        tokenCanceled.Should().BeTrue();
        calls.Should().Be(1);
        workspace.IsLoadingGame.Should().BeFalse();
        workspace.Game.Should().BeNull();
        workspace.GameError.Should().BeNull();
        workspace.HasLoadedWorkspace.Should().BeFalse();

        api.GetGame = (gameId, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(WorkspaceTestData.Card(
                gameId,
                generation: stamp.CatalogGeneration,
                revision: stamp.Revision,
                epoch: stamp.DaemonEpoch));
        };
        await workspace.SelectGameAsync(GameId);

        calls.Should().Be(2);
        workspace.Game.Should().NotBeNull();
        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.GameError.Should().BeNull();
    }

    [Fact]
    public async Task Workspace_catalog_epoch_and_domain_invalidation_reload_sections_and_preserve_selection()
    {
        await using var rig = await StateRig.CreateAsync();
        var gameCalls = 0;
        var targetCalls = 0;
        var checkpointCalls = 0;
        var profileCalls = 0;
        var updateCalls = 0;
        var deploymentCalls = 0;
        rig.Api.GetGame = (gameId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref gameCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Card(
                gameId,
                displayName: $"Test Game v{stamp.Revision}",
                generation: stamp.CatalogGeneration,
                revision: stamp.Revision,
                epoch: stamp.DaemonEpoch,
                selectedIdentityId: "player-1"));
        };
        rig.Api.QueryTargets = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref targetCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Target(GameId, "main", active: true, version: $"v{stamp.Revision}"),
                    WorkspaceTestData.Target(GameId, "alt", version: $"v{stamp.Revision}"),
                ],
                null,
                stamp));
        };
        rig.Api.QueryCheckpoints = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref checkpointCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Checkpoint(GameId, "main", $"cp-{stamp.Revision}")],
                null,
                stamp));
        };
        rig.Api.QueryContentProfiles = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref profileCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        rig.Api.QueryContentUpdates = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref updateCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.UpdateStatus(
                        GameId,
                        "main",
                        available: true,
                        due: stamp.Revision >= 2),
                ],
                null,
                stamp));
        };
        rig.Api.GetDeploymentState = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref deploymentCalls);
            var revision = rig.State.CurrentStamp?.Revision ?? -1;
            return Task.FromResult(WorkspaceTestData.Deployment(
                query.InstanceId!,
                revision: $"rev-{revision}"));
        };
        rig.Api.PreviewLaunch = (command, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var revision = rig.State.CurrentStamp?.Revision ?? -1;
            return Task.FromResult(WorkspaceTestData.LaunchPlan(
                planId: $"plan-{revision}"));
        };
        using var workspace = new GameWorkspaceViewModel(rig.Api, rig.State, pageSize: 10);
        await workspace.SelectGameAsync(GameId);

        workspace.GameStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.TargetsStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.CheckpointsStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.ContentProfilesStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.ContentUpdatesStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DeploymentState!.Revision.Should().Be("rev-0");
        var plan = await workspace.PreviewLaunchAsync();
        plan!.PlanId.Should().Be("plan-0");
        workspace.IsLaunchPreviewStale.Should().BeFalse();
        workspace.CanUseLaunchPreview.Should().BeTrue();

        await rig.EmitAndWaitAsync(Stamps.Domain(
            1,
            "targets",
            epoch: "epoch-1",
            gameId: GameId));
        await AsyncWait.UntilAsync(
            () => workspace.GameStamp == new StateStamp("gen-1", 1, "epoch-1")
                && workspace.TargetsStamp == new StateStamp("gen-1", 1, "epoch-1")
                && workspace.Targets[0].Version == "v1"
                && workspace.HasLoadedWorkspace,
            because: "a targets domain event reloads the card and targets and restores readiness");

        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.IsLoadingWorkspace.Should().BeFalse();
        workspace.CheckpointsStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.ContentProfilesStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.ContentUpdatesStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        workspace.DeploymentState!.Revision.Should().Be("rev-0");
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.IsLaunchPreviewStale.Should().BeTrue();
        workspace.CanUseLaunchPreview.Should().BeFalse();
        gameCalls.Should().Be(2);
        targetCalls.Should().Be(2);
        checkpointCalls.Should().Be(1);
        profileCalls.Should().Be(1);
        updateCalls.Should().Be(1);
        deploymentCalls.Should().Be(1);

        await workspace.PreviewLaunchAsync();
        workspace.IsLaunchPreviewStale.Should().BeFalse();

        await rig.EmitAndWaitAsync(Stamps.Catalog(2, "gen-2", epoch: "epoch-1"));
        await AsyncWait.UntilAsync(
            () => workspace.GameStamp == new StateStamp("gen-2", 2, "epoch-1")
                && workspace.TargetsStamp == new StateStamp("gen-2", 2, "epoch-1")
                && workspace.CheckpointsStamp == new StateStamp("gen-2", 2, "epoch-1")
                && workspace.ContentProfilesStamp == new StateStamp("gen-2", 2, "epoch-1")
                && workspace.ContentUpdatesStamp == new StateStamp("gen-2", 2, "epoch-1")
                && workspace.DeploymentState?.Revision == "rev-2"
                && workspace.HasLoadedWorkspace,
            because: "catalog invalidation reloads the card and every workspace section and restores readiness");
        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.IsLoadingWorkspace.Should().BeFalse();
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.Game!.DisplayName.Should().Be("Test Game v2");
        workspace.Checkpoints[0].Id.Should().Be("cp-2");
        workspace.IsLaunchPreviewStale.Should().BeTrue();

        await rig.EmitAndWaitAsync(Stamps.Resync(
            3,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => workspace.GameStamp == new StateStamp("gen-2", 3, "epoch-2")
                && workspace.TargetsStamp == new StateStamp("gen-2", 3, "epoch-2")
                && workspace.CheckpointsStamp == new StateStamp("gen-2", 3, "epoch-2")
                && workspace.ContentProfilesStamp == new StateStamp("gen-2", 3, "epoch-2")
                && workspace.ContentUpdatesStamp == new StateStamp("gen-2", 3, "epoch-2")
                && workspace.DeploymentState?.Revision == "rev-3"
                && workspace.HasLoadedWorkspace,
            because: "an epoch resync reloads every workspace section under the new epoch and restores readiness");
        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.IsLoadingWorkspace.Should().BeFalse();
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");

        var checkpointsBeforeContent = checkpointCalls;
        var updatesBeforeContent = updateCalls;
        var profilesBeforeContent = profileCalls;
        var deploymentBeforeContent = deploymentCalls;
        var emptyFrames = 0;
        void Observe()
        {
            if (workspace.Game is null || workspace.Targets.Count == 0 || workspace.ContentProfiles.Count == 0
                || workspace.SelectedTargetId != "main" || workspace.SelectedInstanceId != "main")
                Interlocked.Increment(ref emptyFrames);
        }
        workspace.Changed += Observe;
        await rig.EmitAndWaitAsync(Stamps.Domain(
            4,
            "content",
            epoch: "epoch-2",
            gameId: GameId));
        await AsyncWait.UntilAsync(
            () => workspace.GameStamp == new StateStamp("gen-2", 4, "epoch-2")
                && workspace.TargetsStamp == new StateStamp("gen-2", 4, "epoch-2")
                && workspace.ContentProfilesStamp == new StateStamp("gen-2", 4, "epoch-2")
                && workspace.DeploymentState?.Revision == "rev-4"
                && workspace.HasLoadedWorkspace,
            because: "content edits refresh target summaries alongside the profile, card and deployment state");
        workspace.Changed -= Observe;
        emptyFrames.Should().Be(0, "same-game edits retain the last complete view until replaced");
        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.IsLoadingWorkspace.Should().BeFalse();
        workspace.Targets.Single(t => t.Id == workspace.SelectedTargetId).Version.Should().Be("v4");
        checkpointCalls.Should().Be(checkpointsBeforeContent);
        updateCalls.Should().Be(updatesBeforeContent);
        profileCalls.Should().Be(profilesBeforeContent + 1);
        deploymentCalls.Should().Be(deploymentBeforeContent + 1);
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");
    }

    [Fact]
    public async Task Workspace_rejects_stale_epoch_card_and_retries_with_current_stamp()
    {
        await using var rig = await StateRig.CreateAsync();
        var calls = 0;
        rig.Api.GetGame = (gameId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref calls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Card(
                gameId,
                generation: stamp.CatalogGeneration,
                revision: stamp.Revision,
                epoch: call == 1 ? "epoch-old" : stamp.DaemonEpoch));
        };
        rig.Api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, rig.State.CurrentStamp!.Value));
        };
        using var workspace = new GameWorkspaceViewModel(rig.Api, rig.State);

        await workspace.SelectGameAsync(GameId);

        calls.Should().BeGreaterThanOrEqualTo(2);
        workspace.GameError.Should().BeNull();
        workspace.GameStamp.Should().Be(rig.State.CurrentStamp);
        workspace.Game.Should().NotBeNull();
    }

    [Fact]
    public async Task Workspace_selecting_matching_target_moves_content_deployment_and_diagnostics()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var deploymentQueries = new ConcurrentQueue<DeploymentQuery>();
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch,
                    selectedIdentityId: "player-1"));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                deploymentQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: "rev-" + query.InstanceId));
            },
            PreviewLaunch = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.LaunchPlan());
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Target(GameId, "main", active: true),
                    WorkspaceTestData.Target(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DeploymentState!.InstanceId.Should().Be("main");
        workspace.Diagnostics.InstanceId.Should().Be("main");
        (await workspace.PreviewLaunchAsync()).Should().NotBeNull();

        workspace.SelectTarget("alt");
        await AsyncWait.UntilAsync(
            () => workspace.DeploymentState?.InstanceId == "alt" && workspace.HasLoadedWorkspace,
            because: "the matching inactive target pulls its content profile and deployment");

        workspace.SelectedTargetId.Should().Be("alt");
        workspace.SelectedTarget!.Id.Should().Be("alt");
        workspace.SelectedInstanceId.Should().Be("alt");
        workspace.Diagnostics.InstanceId.Should().Be("alt");
        workspace.DeploymentState!.Revision.Should().Be("rev-alt");
        workspace.DeploymentError.Should().BeNull();
        workspace.LaunchPreview.Should().BeNull();
        workspace.LaunchPreviewCommand.Should().BeNull();
        workspace.DefaultLaunchCommand.Should().Be(
            new LaunchCommand(GameId, "alt", IdentityId: "player-1"));
        deploymentQueries.Last().Should().Be(new DeploymentQuery("alt", GameId));
        var plan = await workspace.PreviewLaunchAsync();
        plan.Should().NotBeNull();
        workspace.LaunchPreviewCommand!.TargetId.Should().Be("alt");

        var deploymentCallsBeforeRefresh = deploymentQueries.Count;
        await workspace.RefreshAsync();

        workspace.SelectedTargetId.Should().Be("alt");
        workspace.SelectedInstanceId.Should().Be("alt");
        workspace.Diagnostics.InstanceId.Should().Be("alt");
        workspace.DeploymentState!.InstanceId.Should().Be("alt");
        workspace.DeploymentState.Revision.Should().Be("rev-alt");
        workspace.LaunchPreview.Should().NotBeNull();
        deploymentQueries.Count.Should().Be(deploymentCallsBeforeRefresh + 1);
        deploymentQueries.Last().Should().Be(new DeploymentQuery("alt", GameId));
    }

    [Fact]
    public async Task Workspace_selecting_target_without_exact_profile_preserves_explicit_instance()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var deploymentQueries = new ConcurrentQueue<DeploymentQuery>();
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                deploymentQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: "rev-" + query.InstanceId));
            },
            PreviewLaunch = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.LaunchPlan());
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Target(GameId, "main", active: true),
                    WorkspaceTestData.Target(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "alt-profile", active: true),
                    WorkspaceTestData.Profile(GameId, "other", active: false),
                ],
                null,
                stamp));
        };
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);
        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("alt-profile");
        workspace.DeploymentState!.InstanceId.Should().Be("alt-profile");

        await workspace.SelectInstanceAsync("other");
        workspace.SelectedInstanceId.Should().Be("other");
        workspace.DeploymentState!.InstanceId.Should().Be("other");
        (await workspace.PreviewLaunchAsync()).Should().NotBeNull();

        workspace.SelectTarget("alt");

        workspace.SelectedTargetId.Should().Be("alt");
        workspace.SelectedInstanceId.Should().Be("other");
        workspace.DeploymentState!.InstanceId.Should().Be("other");
        workspace.Diagnostics.InstanceId.Should().Be("other");
        workspace.LaunchPreview.Should().BeNull();
        workspace.DefaultLaunchCommand!.TargetId.Should().Be("alt");
        var plan = await workspace.PreviewLaunchAsync();
        plan.Should().NotBeNull();
        workspace.LaunchPreviewCommand!.TargetId.Should().Be("alt");

        var deploymentCallsBeforeRefresh = deploymentQueries.Count;
        await workspace.RefreshAsync();

        workspace.SelectedTargetId.Should().Be("alt");
        workspace.SelectedInstanceId.Should().Be("other");
        workspace.Diagnostics.InstanceId.Should().Be("other");
        workspace.DeploymentState!.InstanceId.Should().Be("other");
        deploymentQueries.Count.Should().Be(deploymentCallsBeforeRefresh + 1);
        deploymentQueries.Last().Should().Be(new DeploymentQuery("other", GameId));
    }

    [Fact]
    public async Task Workspace_delayed_feeds_apply_target_content_match_after_load()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var targetsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var targetsRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var profilesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var profilesRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deploymentQueries = new ConcurrentQueue<DeploymentQuery>();
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                deploymentQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: "rev-" + query.InstanceId));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = async (_, ct) =>
        {
            targetsStarted.TrySetResult();
            await targetsRelease.Task.WaitAsync(ct);
            return WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Target(GameId, "main", active: true),
                    WorkspaceTestData.Target(GameId, "alt", active: false),
                ],
                null,
                stamp);
        };
        api.QueryContentProfiles = async (_, ct) =>
        {
            profilesStarted.TrySetResult();
            await profilesRelease.Task.WaitAsync(ct);
            return WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp);
        };
        using var workspace = new GameWorkspaceViewModel(api);

        var loading = workspace.SelectGameAsync(GameId);
        await targetsStarted.Task.TimeoutAsync();
        await profilesStarted.Task.TimeoutAsync();
        workspace.SelectTarget("alt");
        targetsRelease.TrySetResult();
        profilesRelease.TrySetResult();
        await loading.TimeoutAsync();

        workspace.GameError.Should().BeNull();
        workspace.HasLoadedWorkspace.Should().BeTrue();
        workspace.SelectedTargetId.Should().Be("alt");
        workspace.SelectedInstanceId.Should().Be("alt");
        workspace.Diagnostics.InstanceId.Should().Be("alt");
        workspace.DeploymentState!.InstanceId.Should().Be("alt");
        workspace.DefaultLaunchCommand!.TargetId.Should().Be("alt");
        deploymentQueries.Should().ContainSingle()
            .Which.Should().Be(new DeploymentQuery("alt", GameId));
    }

    [Fact]
    public async Task Workspace_delayed_selection_keeps_reselected_target_and_explicit_instance()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var profilesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var profilesRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deploymentQueries = new ConcurrentQueue<DeploymentQuery>();
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                deploymentQueries.Enqueue(query);
                return Task.FromResult(WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: "rev-" + query.InstanceId));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Target(GameId, "main", active: true),
                    WorkspaceTestData.Target(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        api.QueryContentProfiles = async (_, ct) =>
        {
            profilesStarted.TrySetResult();
            await profilesRelease.Task.WaitAsync(ct);
            return WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp);
        };
        using var workspace = new GameWorkspaceViewModel(api);

        var loading = workspace.SelectGameAsync(GameId);
        await profilesStarted.Task.TimeoutAsync();
        workspace.SelectTarget("alt");
        workspace.SelectTarget("main");
        profilesRelease.TrySetResult();
        await loading.TimeoutAsync();

        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DefaultLaunchCommand!.TargetId.Should().Be("main");
        deploymentQueries.Should().ContainSingle()
            .Which.Should().Be(new DeploymentQuery("main", GameId));

        profilesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        profilesRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        deploymentQueries.Clear();
        using var second = new GameWorkspaceViewModel(api);

        var secondLoading = second.SelectGameAsync(GameId);
        await profilesStarted.Task.TimeoutAsync();
        second.SelectTarget("alt");
        second.SelectInstance("main");
        profilesRelease.TrySetResult();
        await secondLoading.TimeoutAsync();

        second.SelectedTargetId.Should().Be("alt");
        second.SelectedInstanceId.Should().Be("main");
        second.Diagnostics.InstanceId.Should().Be("main");
        second.DefaultLaunchCommand!.TargetId.Should().Be("alt");
        deploymentQueries.Should().ContainSingle()
            .Which.Should().Be(new DeploymentQuery("main", GameId));
    }

    [Fact]
    public async Task Workspace_delayed_missing_target_never_falls_back_or_launches_other_target()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var targetsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var targetsRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var profilesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var profilesRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            GetDeploymentState = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Deployment(query.InstanceId!));
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = async (_, ct) =>
        {
            targetsStarted.TrySetResult();
            await targetsRelease.Task.WaitAsync(ct);
            return WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Target(GameId, "main", active: true),
                    WorkspaceTestData.Target(GameId, "alt", active: false),
                ],
                null,
                stamp);
        };
        api.QueryContentProfiles = async (_, ct) =>
        {
            profilesStarted.TrySetResult();
            await profilesRelease.Task.WaitAsync(ct);
            return WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp);
        };
        using var workspace = new GameWorkspaceViewModel(api);

        var loading = workspace.SelectGameAsync(GameId);
        await targetsStarted.Task.TimeoutAsync();
        await profilesStarted.Task.TimeoutAsync();
        workspace.SelectTarget("ghost");
        targetsRelease.TrySetResult();
        profilesRelease.TrySetResult();
        await loading.TimeoutAsync();

        workspace.SelectedTargetId.Should().Be("ghost");
        workspace.SelectedTarget.Should().BeNull();
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DefaultLaunchCommand.Should().BeNull();
        var missing = await workspace.PreviewLaunchAsync();
        missing.Should().BeNull();
        workspace.PreviewError!.Code.Should().Be(DesktopErrorCodes.LaunchTargetRequired);

        await workspace.RefreshAsync();

        workspace.SelectedTargetId.Should().Be("ghost");
        workspace.SelectedTarget.Should().BeNull();
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DefaultLaunchCommand.Should().BeNull();
    }

    [Fact]
    public async Task Workspace_target_switch_ignores_late_deployment_result_for_previous_instance()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var altEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var altRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockAlt = false;
        var api = new ScriptedApplicationApi
        {
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
            GetDeploymentState = async (query, _) =>
            {
                if (blockAlt && query.InstanceId == "alt")
                {
                    altEntered.TrySetResult();
                    await altRelease.Task;
                }
                return WorkspaceTestData.Deployment(
                    query.InstanceId!,
                    revision: "rev-" + query.InstanceId);
            },
        };
        ConfigureEmptySections(api, stamp: stamp);
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Target(GameId, "main", active: true),
                    WorkspaceTestData.Target(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page(
                [
                    WorkspaceTestData.Profile(GameId, "main", active: true),
                    WorkspaceTestData.Profile(GameId, "alt", active: false),
                ],
                null,
                stamp));
        };
        using var workspace = new GameWorkspaceViewModel(api);

        await workspace.SelectGameAsync(GameId);
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.DeploymentState!.InstanceId.Should().Be("main");

        blockAlt = true;
        workspace.SelectTarget("alt");
        await altEntered.Task.TimeoutAsync();
        workspace.SelectedTargetId.Should().Be("alt");
        workspace.SelectedInstanceId.Should().Be("alt");

        workspace.SelectTarget("main");
        await AsyncWait.UntilAsync(
            () => workspace.SelectedInstanceId == "main"
                && workspace.DeploymentState?.InstanceId == "main"
                && workspace.HasLoadedWorkspace,
            because: "selecting main again reloads main deployment while alt deployment is still pending");

        blockAlt = false;
        altRelease.TrySetResult();
        await Task.Delay(25);

        workspace.SelectedTargetId.Should().Be("main");
        workspace.SelectedInstanceId.Should().Be("main");
        workspace.Diagnostics.InstanceId.Should().Be("main");
        workspace.DeploymentState!.InstanceId.Should().Be("main");
        workspace.DeploymentState.Revision.Should().Be("rev-main");
        workspace.DeploymentError.Should().BeNull();
    }

    [Fact]
    public async Task Workspace_uses_in_process_runtime_readonly_and_reports_missing_capabilities()
    {
        var fixture = InProcessRuntimeFixture.Create();
        var runtime = fixture.Runtime;
        await using var state = await StartInProcessStateAsync(runtime);
        var before = runtime.State.Snapshot();
        using var workspace = new GameWorkspaceViewModel(runtime.Api, state);

        await workspace.SelectGameAsync(InProcessRuntimeFixture.GameId);

        workspace.GameError.Should().BeNull();
        workspace.Game!.GameId.Should().Be(InProcessRuntimeFixture.GameId);
        workspace.Game.DisplayName.Should().Be("Test Game");
        workspace.GameStamp.Should().Be(new StateStamp(
            before.CatalogGeneration,
            before.Revision,
            before.DaemonEpoch));
        workspace.Targets.Select(target => target.Id).Should().BeEquivalentTo(["main", "alt"]);
        workspace.TargetsError.Should().BeNull();
        workspace.SelectedTargetId.Should().Be("main");
        workspace.CheckpointsError!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        workspace.IsCheckpointsEmpty.Should().BeFalse();
        workspace.ContentProfilesError!.Code.Should().Be(ContentErrorCodes.NoGame);
        workspace.IsContentProfilesUnavailable.Should().BeTrue();
        workspace.SelectedInstanceId.Should().BeNull();
        workspace.DeploymentState.Should().BeNull();
        workspace.DeploymentError.Should().BeNull();
        workspace.ContentUpdatesError!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        workspace.IsContentUpdatesUnavailable.Should().BeTrue();
        workspace.DefaultLaunchCommand.Should().Be(
            new LaunchCommand(InProcessRuntimeFixture.GameId, "main"));

        var preview = await workspace.PreviewLaunchAsync();
        preview.Should().BeNull();
        workspace.PreviewError!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        workspace.LaunchPreview.Should().BeNull();
        runtime.State.Snapshot().Should().Be(before, "workspace reads and preview never mutate host state");
    }
}
