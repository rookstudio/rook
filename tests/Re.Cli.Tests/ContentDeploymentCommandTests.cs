using System.Text.Json.Nodes;
using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application;
using Re.Cli.App;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The deployment verbs are CLI adapters over IContentDeployment. They discover the
/// capability on the same IGameStatus contribution, keep consent in the command before any game
/// call, and expose read/plan separately from mutate.</summary>
public sealed class ContentDeploymentCommandTests
{
    [Fact]
    public async Task StatusInspectsShallowWithoutPlanningOrMutating()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.status",
            new ContentStatusInput(Instance: "main"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        result.Payload.Should().BeOfType<ContentDeploymentState>()
            .Which.InstanceId.Should().Be("main");
        game.InspectCalls.Should().Be(1);
        game.LastDeep.Should().BeFalse();
        game.PlanCalls.Should().Be(0);
        game.ApplyCalls.Should().Be(0);
        game.PurgeCalls.Should().Be(0);
    }

    [Fact]
    public async Task DiffPlansWithTheRequestedMethodAndReturnsThePlan()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.diff",
            new ContentDiffInput(Instance: "main", Method: ContentDeploymentMethods.Copy),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        result.Payload.Should().BeOfType<ContentDeploymentPlan>()
            .Which.PlanHash.Should().Be("plan-hash");
        game.PlanCalls.Should().Be(1);
        game.LastMethod.Should().Be(ContentDeploymentMethods.Copy);
        game.ApplyCalls.Should().Be(0);
    }

    [Fact]
    public async Task ConflictsMergesPlanAndRecordConflictsWithStableKinds()
    {
        var planConflict = new ContentFileConflict(
            new ContentFileTarget("game", "mods/a.jar"),
            ["a", "b"],
            ContentDeploymentErrorCodes.DuplicateTarget,
            "Two entries claim the path.",
            "a");
        var recordConflict = new ContentFileConflict(
            new ContentFileTarget("game", "mods/b.jar"),
            ["b"],
            ContentDeploymentErrorCodes.ModifiedTarget,
            "The target changed after ownership was recorded.");
        var game = new FakeDeploymentGame
        {
            Plan = new ContentDeploymentPlan(
                "main", "plan", "plan-hash", ContentDeploymentMethods.Copy, false, [], [planConflict], []),
            State = new ContentDeploymentState(
                "main", "revision", ContentDeploymentMethods.Copy, [], [planConflict, recordConflict], []),
        };
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.conflicts",
            new ContentConflictsInput(Instance: "main"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var report = result.Payload.Should().BeOfType<ContentDeploymentPlan>().Subject;
        report.CanApply.Should().BeFalse();
        report.Conflicts.Should().HaveCount(2);
        report.Conflicts.Select(conflict => conflict.Kind).Should().BeEquivalentTo(
            [ContentDeploymentErrorCodes.DuplicateTarget, ContentDeploymentErrorCodes.ModifiedTarget]);
        report.Conflicts[0].WinnerEntryId.Should().Be("a");
        report.Conflicts[0].EntryIds.Should().Equal("a", "b");
        game.PlanCalls.Should().Be(1);
        game.InspectCalls.Should().Be(1);
        game.ApplyCalls.Should().Be(0);
    }

    [Fact]
    public async Task DeployWithoutYesRefusesBeforeAnyCapabilityCall()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.deploy",
            new ContentDeployInput(Instance: "main", PlanHash: "plan-hash"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(ContentDeploymentErrorCodes.ConsentRequired);
        game.InspectCalls.Should().Be(0);
        game.PlanCalls.Should().Be(0);
        game.ApplyCalls.Should().Be(0);
        game.PurgeCalls.Should().Be(0);
    }

    [Fact]
    public async Task DeployWithoutPlanHashRefusesBeforeAnyCapabilityCall()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.deploy",
            new ContentDeployInput(Instance: "main", Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(ContentDeploymentErrorCodes.PlanMismatch);
        game.ApplyCalls.Should().Be(0);
        game.PlanCalls.Should().Be(0);
    }

    [Fact]
    public async Task DeployCarriesConsentMethodAndPlanHash()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.deploy",
            new ContentDeployInput(
                Instance: "main",
                Method: ContentDeploymentMethods.Hardlink,
                PlanHash: "plan-hash",
                Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        result.Payload.Should().BeOfType<ContentDeploymentResult>()
            .Which.OperationId.Should().Be("attempt");
        game.ApplyCalls.Should().Be(1);
        game.LastRequest.Should().NotBeNull();
        game.LastRequest!.InstanceId.Should().Be("main");
        game.LastRequest.Confirmed.Should().BeTrue();
        game.LastRequest.Method.Should().Be(ContentDeploymentMethods.Hardlink);
        game.LastRequest.ExpectedPlanHash.Should().Be("plan-hash");
        game.PurgeCalls.Should().Be(0);
    }

    [Fact]
    public async Task DeployMapsTheEngineStageOntoOperationProgress()
    {
        var game = new FakeDeploymentGame();
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var stages = new List<OperationProgress>();
        var adapter = new ContentOperationsAdapter(
            registry, progress: new InlineProgress<OperationProgress>(stages.Add));

        var result = await adapter.ExecuteAsync(
            "content.deploy",
            new ContentDeployInput(Instance: "main", PlanHash: "plan-hash", Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        stages.Should().ContainSingle();
        stages[0].StageKey.Should().Be("content.write");
        stages[0].CompletedFiles.Should().Be(1);
        stages[0].TotalFiles.Should().Be(2);
        stages[0].Fraction.Should().Be(0.5);
    }

    [Fact]
    public async Task DeployOnAGameWithoutDeploymentIsATypedRefusal()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new PlanOnlyGame());
        var adapter = new ContentOperationsAdapter(registry);

        var result = await adapter.ExecuteAsync(
            "content.deploy",
            new ContentDeployInput(Instance: "main", PlanHash: "plan-hash", Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(ContentDeploymentErrorCodes.NoCapability);
    }

    [Fact]
    public async Task UnknownMethodIsRefusedBeforeTheGame()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.diff",
            new ContentDiffInput(Instance: "main", Method: "reflink"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(ContentDeploymentErrorCodes.UnsupportedMethod);
        game.InspectCalls.Should().Be(0);
        game.PlanCalls.Should().Be(0);
    }

    [Fact]
    public async Task PurgeCarriesConsentAndForce()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var refused = await adapter.ExecuteAsync(
            "content.purge",
            new ContentPurgeInput(Instance: "main"),
            new NoContext(),
            CancellationToken.None);
        refused.Error!.Code.Should().Be(ContentDeploymentErrorCodes.ConsentRequired);
        game.PurgeCalls.Should().Be(0);

        var purged = await adapter.ExecuteAsync(
            "content.purge",
            new ContentPurgeInput(Instance: "main", Force: true, Yes: true),
            new NoContext(),
            CancellationToken.None);
        purged.Succeeded.Should().BeTrue(purged.Error?.Message);
        game.PurgeCalls.Should().Be(1);
        game.LastPurge.Should().NotBeNull();
        game.LastPurge!.Confirmed.Should().BeTrue();
        game.LastPurge.Force.Should().BeTrue();
    }

    [Fact]
    public async Task IngestSelectsModifiedAndUntrackedAndCarriesTheirTargets()
    {
        var game = new FakeDeploymentGame
        {
            State = new ContentDeploymentState(
                "main",
                "revision",
                ContentDeploymentMethods.Copy,
                [
                    new ContentFileState(
                        new ContentFileTarget("game", "mods/edited.jar"),
                        "edited", ContentDeploymentStates.Modified, "b", "a"),
                    new ContentFileState(
                        new ContentFileTarget("game", "mods/local.jar"),
                        null, ContentDeploymentStates.Untracked, "c", null),
                    new ContentFileState(
                        new ContentFileTarget("game", "mods/ok.jar"),
                        "ok", ContentDeploymentStates.Deployed, "d", "d"),
                ],
                [],
                []),
        };
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.ingest",
            new ContentIngestInput(
                Instance: "main", AllModified: true, AllUntracked: true, Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        result.Payload.Should().BeOfType<ContentDeploymentIngestResult>()
            .Which.Adopted.Should().Be(2);
        game.IngestCalls.Should().Be(1);
        game.LastIngest!.Confirmed.Should().BeTrue();
        game.LastIngest.Targets!.Select(target => target.Target.RelativePath)
            .Should().Equal("mods/edited.jar", "mods/local.jar");
        game.LastIngest.Targets!.Select(target => target.EntryId)
            .Should().Equal("edited", null);
    }

    [Fact]
    public async Task IngestWithoutASelectorRefusesBeforeInspecting()
    {
        var game = new FakeDeploymentGame();
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.ingest",
            new ContentIngestInput(Instance: "main", Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Error!.Code.Should().Be(ContentDeploymentErrorCodes.PlanMismatch);
        game.InspectCalls.Should().Be(0);
        game.IngestCalls.Should().Be(0);
    }

    [Fact]
    public async Task VerifyUsesDeepInspectionAndReportsDriftAsAFinding()
    {
        var game = new FakeDeploymentGame
        {
            State = new ContentDeploymentState(
                "main",
                "revision",
                ContentDeploymentMethods.Copy,
                [
                    new ContentFileState(
                        new ContentFileTarget("game", "mods/ok.jar"),
                        "ok", ContentDeploymentStates.Deployed, "a", "a"),
                    new ContentFileState(
                        new ContentFileTarget("game", "mods/edited.jar"),
                        "edited", ContentDeploymentStates.Modified, "b", "a"),
                    new ContentFileState(
                        new ContentFileTarget("game", "saves/world.dat"),
                        null, ContentDeploymentStates.Untracked, "c", null),
                ],
                [],
                []),
        };
        var adapter = Adapter(game);

        var result = await adapter.ExecuteAsync(
            "content.verify",
            new ContentVerifyInput(Instance: "main"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var verification = result.Payload
            .Should().BeOfType<LauncherContentDeploymentVerification>().Subject;
        verification.Ok.Should().BeFalse();
        verification.Tracked.Should().Be(2);
        verification.Deployed.Should().Be(1);
        verification.Modified.Should().Be(1);
        verification.Findings.Should().ContainSingle()
            .Which.Target.RelativePath.Should().Be("mods/edited.jar");
        game.LastDeep.Should().BeTrue();
        game.ApplyCalls.Should().Be(0);
        game.PurgeCalls.Should().Be(0);
    }

    [Fact]
    public async Task AmbiguousDeploymentGamesRequireGame()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeDeploymentGame("eco:one"));
        registry.Add(new FakeDeploymentGame("eco:two"));
        var adapter = new ContentOperationsAdapter(registry);

        var ambiguous = await adapter.ExecuteAsync(
            "content.status",
            new ContentStatusInput(Instance: "main"),
            new NoContext(),
            CancellationToken.None);
        ambiguous.Error!.Code.Should().Be(ContentErrorCodes.Ambiguous);

        var selected = await adapter.ExecuteAsync(
            "content.status",
            new ContentStatusInput(Game: "eco:two", Instance: "main"),
            new NoContext(),
            CancellationToken.None);
        selected.Succeeded.Should().BeTrue(selected.Error?.Message);
    }

    [Fact]
    public void EveryDeclaredContentCommandIsRegistered()
    {
        var builder = new RecordingBuilder();
        new ContentProductPlugin(new GameStatusRegistry()).Configure(builder);
        var declared = typeof(ContentProductPlugin).Assembly.GetTypes()
            .Select(type => (Type: type, Command: type.GetCustomAttribute<CommandAttribute>()))
            .Where(item => item.Command?.Id.StartsWith(
                "re.platform/content.", StringComparison.Ordinal) == true)
            .Where(item => item.Type.GetConstructors(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(constructor => constructor.GetParameters().Any(parameter =>
                    parameter.ParameterType == typeof(IContentOperations))))
            .Select(item => item.Type)
            .ToArray();

        declared.Should().NotBeEmpty();
        declared.Should().OnlyContain(type => builder.Commands.Contains(type));
        builder.Commands.Should().Contain(typeof(ContentShowCommand));
        builder.Commands.Should().Contain(typeof(ContentEnableCommand));
        builder.Commands.Should().Contain(typeof(ContentDisableCommand));
        builder.Commands.Should().Contain(typeof(ContentOrderCommand));
        builder.Commands.Should().Contain(typeof(ContentSortCommand));
    }

    private static ContentOperationsAdapter Adapter(FakeDeploymentGame game)
    {
        var registry = new GameStatusRegistry();
        registry.Add(game);
        return new ContentOperationsAdapter(registry);
    }

    private sealed class FakeDeploymentGame(string gameId = "eco:deploy")
        : IGameStatus, IContentGame, IContentDeployment, IContentDeploymentIngest
    {
        public string Id => gameId;

        public string DisplayName => "Deployment test";

        public string GameId => gameId;

        public int InspectCalls { get; private set; }

        public int PlanCalls { get; private set; }

        public int ApplyCalls { get; private set; }

        public int PurgeCalls { get; private set; }

        public int IngestCalls { get; private set; }

        public bool LastDeep { get; private set; }

        public bool NullState { get; init; }

        public bool NullPlan { get; init; }

        public bool NullResult { get; init; }

        public string? LastMethod { get; private set; }

        public ContentDeploymentRequest? LastRequest { get; private set; }

        public ContentDeploymentPurgeRequest? LastPurge { get; private set; }

        public ContentDeploymentIngestRequest? LastIngest { get; private set; }

        public ContentDeploymentState State { get; init; } = new(
            "main",
            "revision",
            ContentDeploymentMethods.Copy,
            [],
            [],
            []);

        public ContentDeploymentPlan Plan { get; init; } = new(
            "main",
            "plan",
            "plan-hash",
            ContentDeploymentMethods.Copy,
            true,
            [],
            [],
            []);

        public ContentDeploymentResult Result { get; init; } = new(
            true,
            "attempt",
            "revision",
            1,
            0,
            0,
            []);

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>(
            [
                new ContentProfile(
                    GameId, "main", "Main", "1.0", [], new ContentPolicy()),
            ]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));

        public Task<ContentDeploymentState> InspectAsync(
            string instanceId, bool deep = false, CancellationToken ct = default)
        {
            InspectCalls++;
            LastDeep = deep;
            return NullState
                ? Task.FromResult<ContentDeploymentState>(null!)
                : Task.FromResult(State with { InstanceId = instanceId });
        }

        public Task<ContentDeploymentPlan> PlanAsync(
            string instanceId,
            string method = ContentDeploymentMethods.Auto,
            CancellationToken ct = default)
        {
            PlanCalls++;
            LastMethod = method;
            return NullPlan
                ? Task.FromResult<ContentDeploymentPlan>(null!)
                : Task.FromResult(Plan with { InstanceId = instanceId, Method = method });
        }

        public Task<ContentDeploymentRecovery> RecoverAsync(
            string instanceId, CancellationToken ct = default) =>
            Task.FromResult(new ContentDeploymentRecovery(
                instanceId, false, null, ContentDeploymentRecoveryOutcomes.None, []));

        public Task<ContentDeploymentResult> ApplyAsync(
            ContentDeploymentRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default)
        {
            ApplyCalls++;
            LastRequest = request;
            progress?.Report(new ContentApplyProgress("write", 1, 2));
            return NullResult
                ? Task.FromResult<ContentDeploymentResult>(null!)
                : Task.FromResult(Result);
        }

        public Task<ContentDeploymentResult> PurgeAsync(
            ContentDeploymentPurgeRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default)
        {
            PurgeCalls++;
            LastPurge = request;
            return Task.FromResult(Result with { OperationId = "purge" });
        }

        public Task<ContentDeploymentIngestResult> IngestAsync(
            ContentDeploymentIngestRequest request,
            CancellationToken ct = default)
        {
            IngestCalls++;
            LastIngest = request;
            return Task.FromResult(new ContentDeploymentIngestResult(
                true, "ingest-attempt", "revision", request.Targets?.Count ?? 0, 0, []));
        }
    }

    [Fact]
    public async Task NullDeploymentResultsAreStableRefusals()
    {
        var state = await Adapter(new FakeDeploymentGame { NullState = true }).ExecuteAsync(
            "content.status", new ContentStatusInput(Instance: "main"),
            new NoContext(), CancellationToken.None);
        state.Succeeded.Should().BeFalse();
        state.Error!.Code.Should().Be(ContentDeploymentErrorCodes.NoCapability);

        var plan = await Adapter(new FakeDeploymentGame { NullPlan = true }).ExecuteAsync(
            "content.diff", new ContentDiffInput(Instance: "main"),
            new NoContext(), CancellationToken.None);
        plan.Succeeded.Should().BeFalse();
        plan.Error!.Code.Should().Be(ContentDeploymentErrorCodes.NoCapability);

        var apply = await Adapter(new FakeDeploymentGame { NullResult = true }).ExecuteAsync(
            "content.deploy", new ContentDeployInput(
                Instance: "main", PlanHash: "plan-hash", Yes: true),
            new NoContext(), CancellationToken.None);
        apply.Succeeded.Should().BeFalse();
        apply.Error!.Code.Should().Be(ContentDeploymentErrorCodes.NoCapability);
    }

    private sealed class PlanOnlyGame : IGameStatus, IContentGame
    {
        public string Id => "eco:plan";

        public string DisplayName => "Plan only";

        public string GameId => Id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>(
            [
                new ContentProfile(GameId, "main", "Main", "1.0", [], new ContentPolicy()),
            ]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));
    }

    private sealed class RecordingBuilder : IPluginBuilder
    {
        public PluginId Id => new("re.test");

        public List<Type> Commands { get; } = [];

        public void DefineExtensionPoint<TContribution>(
            ExtensionPointId id, ExtensionPointPolicy policy)
        {
        }

        public void Contribute<TContribution>(
            ExtensionPointId id, TContribution contribution, ContributionMeta? meta = null)
        {
        }

        public void Contribute<TContribution>(
            ExtensionPointId id,
            Func<IServiceProvider, TContribution> factory,
            ContributionMeta? meta = null)
        {
        }

        public void Export<TService>(Func<IServiceProvider, TService> factory)
            where TService : class
        {
        }

        public IImport<TService> Import<TService>(ImportPolicy policy = ImportPolicy.Optional)
            where TService : class =>
            throw new NotSupportedException();

        public void AddCommand<TCommand, TIn, TOut>()
            where TCommand : ICommand<TIn, TOut> =>
            Commands.Add(typeof(TCommand));

        public void Component<TComponent>()
            where TComponent : class
        {
        }

        public void Component<TComponent>(Func<JsonObject, JsonObject?> migrate)
            where TComponent : class
        {
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");

        public ILogger Log => NullLogger.Instance;

        public IJobs Jobs { get; } = new InMemoryJobs();

        public IPrompt Prompt => throw new NotSupportedException();

        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}


internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
