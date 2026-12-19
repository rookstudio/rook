using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.Application.Api;
using Re.Application.Launching;
using Re.Application.Product;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Product.Api;
using Re.Testing;
using Re.Vocab.Core;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Actions;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Host;

public sealed class ApplicationRuntimeTests
{
    private static ApplicationStateCoordinator StartState(
        InProcessRuntimeFixture fixture,
        out StateCursor cursor)
    {
        var snapshot = fixture.Runtime.State.Snapshot();
        cursor = new StateCursor(
            snapshot.Revision,
            snapshot.CatalogGeneration,
            snapshot.DaemonEpoch);
        return new ApplicationStateCoordinator(
            fixture.Runtime.Api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: cursor);
    }

    private static OperationBoard Board(IApplicationApi api) => new(
        api,
        new OperationBoardOptions
        {
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
            MaxReconnectAttempts = 2,
            OutcomeReadTimeout = TimeSpan.FromSeconds(3),
        });

    [Fact]
    public async Task In_process_detached_launch_journey_populates_typed_outcome()
    {
        using var temp = new TempDirectory();
        var runner = new DetachedLaunchRunner(Path.Combine(temp.Path, "game"));
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(new PluginId("test.vocabulary"), new LaunchVocabularyPlugin(), TrustLevel.Trusted);
        host.AddPlugin(new PluginId("test.launch"), new DetachedLaunchPlugin(runner), TrustLevel.Signed);
        await host.BuildAsync();
        var workspace = new KernelWorkspace(Path.Combine(temp.Path, "kernel"));
        Directory.CreateDirectory(Path.Combine(workspace.World, "main"));
        var games = new GameStatusRegistry();
        games.Add(new SwitchableGame());
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = games,
            Targets = new GameTargetRegistry(games),
            Launch = new LaunchWorkflow(host, workspace),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });
        var api = runtime.Api;
        var snapshot = runtime.State.Snapshot();
        await using var state = new ApplicationStateCoordinator(
            api,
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
        await using var board = Board(api);
        var consent = new PlanConsentCoordinator(state);
        var command = new LaunchCommand(
            InProcessRuntimeFixture.GameId,
            "main",
            Detach: true,
            SubjectKind: DetachedLaunchPlugin.Kind);

        using var review = await consent.ReviewAsync(
            ct => api.PreviewLaunchAsync(command, ct));
        review.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        review.Plan.CanApply.Should().BeTrue();
        review.RequiredGrants.Should().Contain(EffectKind.Process);

        var handle = await consent.ApplyAsync(
            review,
            PlanApproval.Confirm(review.Plan),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var session = await board.TrackAsync(handle, review.IdempotencyKey);
        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Status.Should().Be(OperationStatus.Succeeded);
        var outcome = session.TypedOutcome.Should().BeOfType<OperationOutcome<LaunchOutcome>>().Subject;
        outcome.Value.Should().NotBeNull();
        outcome.Value!.Started.Should().BeTrue();
        outcome.Value.Successful.Should().BeTrue();
        outcome.Value.Detached.Should().BeTrue();
        outcome.Value.ExitCode.Should().BeNull("a detached launch has no observed exit");
        runner.Starts.Should().Be(1);
    }

    [Fact]
    public async Task In_process_launch_action_journey_through_plan_consent_and_terminal_outcome()
    {
        using var temp = new TempDirectory();
        var runner = new DetachedLaunchRunner(Path.Combine(temp.Path, "game"));
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(new PluginId("test.vocabulary"), new LaunchVocabularyPlugin(), TrustLevel.Trusted);
        host.AddPlugin(new PluginId("test.launch"), new DetachedLaunchPlugin(runner), TrustLevel.Signed);
        await host.BuildAsync();
        var workspace = new KernelWorkspace(Path.Combine(temp.Path, "kernel"));
        Directory.CreateDirectory(Path.Combine(workspace.World, "main"));
        var games = new GameStatusRegistry();
        games.Add(new SwitchableGame());
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = games,
            Targets = new GameTargetRegistry(games),
            Launch = new LaunchWorkflow(host, workspace),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });
        var api = runtime.Api;
        var snapshot = runtime.State.Snapshot();
        await using var state = new ApplicationStateCoordinator(
            api,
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
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new GameActionsViewModel(api, new PlanConsentCoordinator(state), board);
        var command = new LaunchCommand(
            InProcessRuntimeFixture.GameId,
            "main",
            Detach: true,
            SubjectKind: DetachedLaunchPlugin.Kind);
        using var action = actions.CreateLaunch(command);

        var review = await action.PlanAsync();

        review.Should().NotBeNull();
        review!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.RequiredGrants.Should().Contain(EffectKind.Process);

        var session = await action.ApplyAsync(PlanApproval.Confirm(review.Plan));

        session.Should().NotBeNull();
        await session!.WaitForTerminalAsync().TimeoutAsync();
        await action.Completion.TimeoutAsync();
        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Error.Should().BeNull();
        action.Outcome.Should().BeOfType<OperationOutcome<LaunchOutcome>>()
            .Which.Value!.Started.Should().BeTrue();
        action.Outcome!.Value!.Detached.Should().BeTrue();
        runner.Starts.Should().Be(1);
        await AsyncWait.UntilAsync(
            () => state.CurrentStamp is { Revision: >= 1 },
            because: "the launch operation publishes a games domain event");
        board.PromptQueue.Count.Should().Be(0);
    }

    [Fact]
    public async Task In_process_journey_plan_consent_operation_prompt_cancel_and_state_invalidation()
    {
        var fixture = InProcessRuntimeFixture.Create();
        var api = fixture.Runtime.Api;
        var state = StartState(fixture, out _);
        await state.StartAsync();
        await using var board = Board(api);
        using var cache = new QueryCache(state);
        var consent = new PlanConsentCoordinator(state);

        // 1. Cache the overview snapshot at revision 0.
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "all"),
            ["games", "accounts", "targets", "content", "checkpoints", "settings", "identity"]);
        var overviewLoads = 0;
        var initialOverview = await cache.GetOrLoadAsync(
            descriptor,
            async ct =>
            {
                Interlocked.Increment(ref overviewLoads);
                return await api.GetOverviewAsync(new OverviewQuery(false, false), ct);
            });
        initialOverview.Games.Should().ContainSingle(card =>
            card.GameId == InProcessRuntimeFixture.GameId);
        initialOverview.StateRevision.Should().Be(0);
        overviewLoads.Should().Be(1);

        // 2. Read-only plan -> explicit approval -> operation handle.
        using var review = await consent.ReviewAsync(
            ct => api.PlanTargetSwitchAsync(InProcessRuntimeFixture.GameId, "alt", ct));
        review.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        review.CanApply.Should().BeTrue();
        review.RequiredGrants.Should().Contain(EffectKind.Write);
        review.Effects.Should().Contain(effect => effect.Kind == EffectKind.Write);

        var handle = await consent.ApplyAsync(
            review,
            PlanApproval.Confirm(review.Plan),
            (_, grant, key, ct) => api.SelectTargetAsync(
                new TargetSelectCommand(InProcessRuntimeFixture.GameId, "alt", grant),
                key,
                ct));
        review.Phase.Should().Be(PlanConsentPhase.Running);
        review.OperationId.Should().Be(handle.OperationId);
        review.CanApply.Should().BeFalse();

        // 3. Track the real host operation and read its terminal typed outcome.
        var switchSession = await board.TrackAsync(handle, review.IdempotencyKey);
        var switched = await switchSession.WaitForTerminalAsync().TimeoutAsync();
        switched.Status.Should().Be(OperationStatus.Succeeded);
        switchSession.TypedOutcome.Should().BeOfType<OperationOutcome<GameTarget>>()
            .Which.Value!.Id.Should().Be("alt");
        switchSession.Title.Should().NotBeNullOrWhiteSpace();

        // 4. The target-switch domain event invalidates the cached overview; the next read is fresh.
        await AsyncWait.UntilAsync(
            () => state.CurrentStamp is { Revision: >= 1 } && cache.Count == 0,
            because: "the target switch must publish a targets domain event that invalidates the cache");
        var refreshed = await cache.GetOrLoadAsync(
            descriptor,
            async ct =>
            {
                Interlocked.Increment(ref overviewLoads);
                return await api.GetOverviewAsync(new OverviewQuery(false, false), ct);
            });
        overviewLoads.Should().Be(2);
        refreshed.StateRevision.Should().BeGreaterThanOrEqualTo(1);

        // 5. Real prompt-producing operation: answer the text prompt, then cancel while the secret
        // prompt is pending. The host cooperatively cancels and the terminal event clears the queue.
        var login = await board.StartAsync<AccountLoginOutcome>(
            (key, ct) => api.StartLoginAsync(
                new AccountLoginCommand(InProcessRuntimeFixture.ProviderId),
                new ConsentGrant(Granted:
                [
                    EffectKind.Write,
                    EffectKind.Network,
                    EffectKind.Secret,
                ]),
                key,
                ct));
        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Text },
            because: "account login should ask for a username");
        var textPrompt = board.PromptQueue.Current!;
        textPrompt.OperationId.Should().Be(login.OperationId);
        textPrompt.OperationTitle.Should().NotBeNullOrWhiteSpace();
        await board.AnswerPromptAsync(
            login.OperationId,
            textPrompt.Prompt.PromptId,
            new PromptAnswer(textPrompt.Prompt.PromptId, Text: "alice"));

        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Secret },
            because: "account login should ask for the secret key after the username");
        var secretPrompt = board.PromptQueue.Current!;
        secretPrompt.OperationId.Should().Be(login.OperationId);
        secretPrompt.Prompt.DefaultText.Should().BeNull();

        var cancel = await board.CancelAsync(login.OperationId);
        cancel.Accepted.Should().BeTrue();
        login.LastCancelResult.Should().Be(cancel);
        var canceled = await login.WaitForTerminalAsync().TimeoutAsync();
        canceled.Status.Should().Be(OperationStatus.Canceled);
        board.PromptQueue.Count.Should().Be(0);
        login.PendingPrompts.Should().BeEmpty();
        login.TypedOutcome.Should().BeOfType<OperationOutcome<AccountLoginOutcome>>()
            .Which.Status.Should().Be(OperationStatus.Canceled);
        var serialized = System.Text.Json.JsonSerializer.Serialize(login.State);
        serialized.Should().NotContain("alice")
            .And.NotContain("very-secret");
    }

    [Fact]
    public async Task In_process_operations_feed_handles_stale_cursor_after_target_switch_mutation()
    {
        var fixture = InProcessRuntimeFixture.Create();
        var api = fixture.Runtime.Api;
        await using var board = Board(api);
        var cursors = new List<string?>();
        await using var feed = new PagedFeed<GameTarget>(
            async (page, ct) =>
            {
                cursors.Add(page.Cursor);
                return await api.QueryTargetsAsync(
                    new TargetsQuery(GameId: InProcessRuntimeFixture.GameId, Page: page),
                    ct);
            },
            keySelector: target => $"{target.GameId}:{target.Id}",
            pageSize: 1);

        await feed.LoadFirstAsync();
        feed.Items.Should().ContainSingle();
        feed.NextCursor.Should().NotBeNull();
        var staleCursor = feed.NextCursor!;

        var plan = await api.PlanTargetSwitchAsync(InProcessRuntimeFixture.GameId, "alt");
        var handle = await api.SelectTargetAsync(
            new TargetSelectCommand(
                InProcessRuntimeFixture.GameId,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            "act-in-process-switch");
        var session = await board.TrackAsync(handle);
        (await session.WaitForTerminalAsync().TimeoutAsync()).Status
            .Should().Be(OperationStatus.Succeeded);

        // The old page cursor was bound to revision 0; the host refuses it with query.stale-cursor.
        // PagedFeed resets pagination and reloads the first page instead of surfacing a fatal error.
        await feed.LoadMoreAsync();
        feed.Error.Should().BeNull();
        feed.Items.Should().ContainSingle();
        feed.Stamp!.Value.Revision.Should().Be(fixture.Runtime.State.Snapshot().Revision);
        cursors.Should().Contain(staleCursor);
        cursors[^1].Should().BeNull("stale cursor recovery must restart from the first page");
    }

    private sealed class LaunchVocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var policy = new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                TrustLevel.Signed,
                WireMode.Serializable);
            builder.DefineExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds, policy);
            builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, policy);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class DetachedLaunchPlugin(DetachedLaunchRunner runner) : IPlugin
    {
        public const string Kind = "eco:test/launch";

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Launchable], "Detached launch test"));
            builder.Export<ILaunchable>(_ => runner);
            builder.Export<IStorageBoundaryProvider>(_ => new LaunchBoundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LaunchBoundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject,
            CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)],
                []));
    }

    private sealed class DetachedLaunchRunner(string executable) : ILaunchable
    {
        public int Starts { get; private set; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) =>
            Task.FromResult(new LaunchDescription(
                executable,
                [],
                subject.Id,
                new Dictionary<string, string>(),
                new Dictionary<string, SecretRef>(),
                ProcessOwnership.Platform,
                Caveat: "detached test launch"));

        public Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            return Task.FromResult(new ProcessOutcome(
                Started: true,
                Successful: true,
                ExitCode: null,
                StandardOutput: null,
                StandardError: null,
                Error: null,
                Duration: TimeSpan.Zero,
                ProcessId: 4242));
        }
    }
}
