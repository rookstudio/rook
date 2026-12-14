using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Cli.App;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The platform content surface reads a game's IContentGame and IContentApply
/// capabilities from the same IGameStatus contribution; listing and planning never mutate an
/// instance, and install carries explicit consent to the game.</summary>
public sealed class ContentCommandTests
{
    [Fact]
    public async Task ListSearchAndPlanUseTheGameCapability()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame());
        var adapter = new ContentOperationsAdapter(registry);
        var context = new NoContext();

        var listed = await adapter.ExecuteAsync(
            "content.list", new ContentListInput(), context, CancellationToken.None);
        listed.Succeeded.Should().BeTrue();
        var profiles = listed.Payload.Should().BeOfType<LauncherContentProfileList>().Subject;
        profiles.Profiles.Should().ContainSingle(profile =>
            profile.InstanceId == "main"
            && profile.Entries.Single().Id == "modrinth:sodium");

        var searched = await adapter.ExecuteAsync(
            "content.search",
            new ContentSearchInput("sodium", Instance: "main"),
            context, CancellationToken.None);
        searched.Succeeded.Should().BeTrue();
        searched.Payload.Should().BeOfType<LauncherContentPackageList>()
            .Which.Packages.Should().ContainSingle(package => package.Id == "modrinth:sodium");

        var planned = await adapter.ExecuteAsync(
            "content.plan",
            new ContentPlanInput("modrinth:sodium@1.0,modrinth:iris", Instance: "main"),
            context, CancellationToken.None);
        planned.Succeeded.Should().BeTrue();
        var resolution = planned.Payload.Should().BeOfType<ContentResolution>().Subject;
        resolution.CanApply.Should().BeTrue();
        resolution.Packages.Should().HaveCount(2);
        resolution.Packages.Should().Contain(package =>
            package.Id == "modrinth:sodium" && package.Version == "1.0");
    }

    [Fact]
    public async Task SearchPassesSourcePageAndProfileVersion()
    {
        var registry = new GameStatusRegistry();
        var game = new FakeGame();
        registry.Add(game);
        var adapter = new ContentOperationsAdapter(registry);

        var searched = await adapter.ExecuteAsync(
            "content.search",
            new ContentSearchInput(
                "sodium", Instance: "main", Source: "curseforge", Page: 2),
            new NoContext(),
            CancellationToken.None);

        searched.Succeeded.Should().BeTrue();
        game.LastQuery.Should().NotBeNull();
        game.LastQuery!.Source.Should().Be("curseforge");
        game.LastQuery.Page.Should().Be(2);
        game.LastQuery.GameVersion.Should().Be("1.0");
        game.LastQuery.InstanceId.Should().Be("main");
    }

    [Fact]
    public async Task InstallCarriesConsentAndReturnsTheAppliedClosure()
    {
        var registry = new GameStatusRegistry();
        var game = new FakeGame();
        registry.Add(game);
        var adapter = new ContentOperationsAdapter(registry);

        var installed = await adapter.ExecuteAsync(
            "content.install",
            new ContentInstallInput(
                "modrinth:sodium@1.0,modrinth:iris",
                Instance: "main",
                Policy: ContentVersionPolicies.Exact,
                AllowDownload: true,
                Yes: true),
            new NoContext(),
            CancellationToken.None);

        installed.Succeeded.Should().BeTrue(installed.Error?.Message);
        var result = installed.Payload.Should().BeOfType<ContentApplyResult>().Subject;
        result.Applied.Should().BeTrue();
        result.Packages.Should().HaveCount(2);
        result.Warnings.Should().ContainSingle().Which.Should().Be("fixture warning");
        result.NextCommand.Should().NotBeNull();
        installed.Fields.Should().ContainEquivalentOf(
            new ResultField("Next", "rl content list"));
        var request = game.LastApplyRequest;
        request.Should().NotBeNull();
        request!.InstanceId.Should().Be("main");
        request.Confirmed.Should().BeTrue();
        request.AllowDownload.Should().BeTrue();
        request.Policy.Should().Be(ContentVersionPolicies.Exact);
        request.Selections.Should().Contain(selection =>
            selection.PackageId == "modrinth:sodium" && selection.Version == "1.0");
    }

    [Fact]
    public async Task InstallTakesACheckpointBeforeTheGameWrites()
    {
        var registry = new GameStatusRegistry();
        var game = new FakeGame();
        registry.Add(game);
        var checkpoints = new FakeCheckpoints();
        var adapter = new ContentOperationsAdapter(
            registry, new FakeTargets(game.GameId), checkpoints);

        var installed = await adapter.ExecuteAsync(
            "content.install",
            new ContentInstallInput(
                "modrinth:sodium", Instance: "main", AllowDownload: true, Yes: true),
            new NoContext(),
            CancellationToken.None);

        installed.Succeeded.Should().BeTrue(installed.Error?.Message);
        checkpoints.Created.Should().Be("main");
        game.LastApplyRequest.Should().NotBeNull();
    }

    [Fact]
    public async Task InstallWithoutConfirmationIsRefusedBeforeApply()
    {
        var registry = new GameStatusRegistry();
        var game = new FakeGame();
        registry.Add(game);
        var adapter = new ContentOperationsAdapter(registry);

        var installed = await adapter.ExecuteAsync(
            "content.install",
            new ContentInstallInput("modrinth:sodium", Instance: "main", AllowDownload: true),
            new NoContext(),
            CancellationToken.None);

        installed.Succeeded.Should().BeFalse();
        installed.Error!.Code.Should().Be(ContentErrorCodes.ConsentRequired);
        game.LastApplyRequest.Should().BeNull();
    }

    [Fact]
    public async Task InstallOnAPlanOnlyGameIsATypedRefusal()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new PlanOnlyGame());
        var adapter = new ContentOperationsAdapter(registry);

        var installed = await adapter.ExecuteAsync(
            "content.install",
            new ContentInstallInput("modrinth:sodium", Instance: "main", Yes: true),
            new NoContext(),
            CancellationToken.None);

        installed.Succeeded.Should().BeFalse();
        installed.Error!.Code.Should().Be(ContentErrorCodes.NoApply);
    }

    [Fact]
    public async Task MissingInstanceAndAmbiguousGameAreTypedRefusals()
    {
        var empty = new GameStatusRegistry();
        var noGame = await new ContentOperationsAdapter(empty).ExecuteAsync(
            "content.list", new ContentListInput(), new NoContext(), CancellationToken.None);
        noGame.Succeeded.Should().BeFalse();
        noGame.Error!.Code.Should().Be(ContentErrorCodes.NoGame);

        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame());
        registry.Add(new FakeGame("eco:other"));
        var adapter = new ContentOperationsAdapter(registry);
        var noInstance = await adapter.ExecuteAsync(
            "content.search",
            new ContentSearchInput("sodium"),
            new NoContext(), CancellationToken.None);
        noInstance.Succeeded.Should().BeFalse();
        noInstance.Error!.Code.Should().Be(ContentErrorCodes.NoInstance);

        var ambiguous = await adapter.ExecuteAsync(
            "content.plan",
            new ContentPlanInput("modrinth:sodium", Instance: "main"),
            new NoContext(), CancellationToken.None);
        ambiguous.Succeeded.Should().BeFalse();
        ambiguous.Error!.Code.Should().Be(ContentErrorCodes.Ambiguous);
    }

    [Fact]
    public async Task InstallInstanceSelectsTheActiveProfileInAMultiProfileGame()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new ActiveProfileGame());
        var adapter = new ContentOperationsAdapter(registry);

        var shown = await adapter.ExecuteAsync(
            "content.show",
            new ContentShowInput(Game: "eco:active", Instance: ContentInstanceIds.Single),
            new NoContext(),
            CancellationToken.None);

        shown.Succeeded.Should().BeTrue(shown.Error?.Message);
        var profile = shown.Payload.Should().BeOfType<ContentProfile>().Subject;
        profile.InstanceId.Should().Be("active");
        profile.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task OmittedInstanceResolvesTheSingleInstallProfile()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new SingleInstallGame());
        var adapter = new ContentOperationsAdapter(registry);

        var shown = await adapter.ExecuteAsync(
            "content.show",
            new ContentShowInput(Game: "eco:single"),
            new NoContext(),
            CancellationToken.None);

        shown.Succeeded.Should().BeTrue(shown.Error?.Message);
        shown.Payload.Should().BeOfType<ContentProfile>()
            .Which.InstanceId.Should().Be(ContentInstanceIds.Single);
    }

    [Fact]
    public async Task NamedInstanceSelectsThatProfile()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new ActiveProfileGame());
        var adapter = new ContentOperationsAdapter(registry);

        var shown = await adapter.ExecuteAsync(
            "content.show",
            new ContentShowInput(Game: "eco:active", Instance: "secondary"),
            new NoContext(),
            CancellationToken.None);

        shown.Succeeded.Should().BeTrue(shown.Error?.Message);
        shown.Payload.Should().BeOfType<ContentProfile>()
            .Which.InstanceId.Should().Be("secondary");
    }

    [Fact]
    public async Task InstallInstanceAcrossTwoGamesIsStillAmbiguous()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new SingleInstallGame("eco:single-a"));
        registry.Add(new SingleInstallGame("eco:single-b"));
        var adapter = new ContentOperationsAdapter(registry);

        var shown = await adapter.ExecuteAsync(
            "content.show",
            new ContentShowInput(Instance: ContentInstanceIds.Single),
            new NoContext(),
            CancellationToken.None);

        shown.Succeeded.Should().BeFalse();
        shown.Error!.Code.Should().Be(ContentErrorCodes.Ambiguous);
    }

    private sealed class FakeGame(string gameId = "eco:test")
        : IGameStatus, IContentGame, IContentApply
    {
        public ContentQuery? LastQuery { get; private set; }

        public ContentApplyRequest? LastApplyRequest { get; private set; }

        public string Id => gameId;

        public string DisplayName => "Test game";

        public string GameId => gameId;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>(
            [
                new ContentProfile(
                    GameId,
                    "main",
                    "Test instance",
                    "1.0",
                    [
                        new ContentEntry(
                            "modrinth:sodium", "Sodium", ContentKinds.Mod, "0.5.0",
                            "modrinth", Enabled: true),
                    ],
                    new ContentPolicy())
                {
                    Sources = [new ContentSource("net", "https://api.modrinth.com/", "catalog")],
                },
            ]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default)
        {
            LastQuery = query;
            return Task.FromResult<IReadOnlyList<ContentPackage>>(
            [
                new ContentPackage(
                    "modrinth:sodium", "Sodium", ContentKinds.Mod,
                    Source: "modrinth", Summary: "Rendering"),
            ]);
        }

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(
                true,
                request.Selections.Select(selection => new ContentPackage(
                    selection.PackageId,
                    selection.PackageId,
                    ContentKinds.Mod,
                    selection.Version ?? "0.5.0",
                    "modrinth")).ToArray()));

        public Task<ContentApplyResult> ApplyAsync(
            ContentApplyRequest request,
            IProgress<ContentApplyProgress>? progress,
            CancellationToken ct = default)
        {
            LastApplyRequest = request;
            progress?.Report(new ContentApplyProgress(
                ContentApplyStages.Write, 1, 1, 1));
            return Task.FromResult(new ContentApplyResult(
                true,
                request.Selections.Select(selection => new ContentPackage(
                    selection.PackageId,
                    selection.PackageId,
                    ContentKinds.Mod,
                    selection.Version ?? "0.5.0",
                    "modrinth")).ToArray(),
                ["fixture warning"],
                "legacy content list")
            {
                NextCommand = new LauncherNextCommand("content list", []),
            });
        }
    }

    [Fact]
    public async Task NullSearchPlanAndApplyAreRefusalsNotCrashes()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new NullResultGame());
        var adapter = new ContentOperationsAdapter(registry);

        var search = await adapter.ExecuteAsync(
            "content.search", new ContentSearchInput("sodium", Instance: "main"),
            new NoContext(), CancellationToken.None);
        search.Succeeded.Should().BeTrue();
        search.Payload.Should().BeOfType<LauncherContentPackageList>()
            .Which.Packages.Should().BeEmpty();

        var plan = await adapter.ExecuteAsync(
            "content.plan", new ContentPlanInput("modrinth:sodium", Instance: "main"),
            new NoContext(), CancellationToken.None);
        plan.Succeeded.Should().BeFalse();
        plan.Error!.Code.Should().Be(ContentErrorCodes.Unresolvable);

        var install = await adapter.ExecuteAsync(
            "content.install", new ContentInstallInput("modrinth:sodium", Instance: "main", Yes: true),
            new NoContext(), CancellationToken.None);
        install.Succeeded.Should().BeFalse();
        install.Error!.Code.Should().Be(ContentErrorCodes.NoApply);
    }

    private sealed class NullResultGame : IGameStatus, IContentGame, IContentApply
    {
        public string Id => "eco:null-results";
        public string DisplayName => "Null results";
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
            Task.FromResult<IReadOnlyList<ContentPackage>>(null!);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult<ContentResolution>(null!);

        public Task<ContentApplyResult> ApplyAsync(
            ContentApplyRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default) =>
            Task.FromResult<ContentApplyResult>(null!);
    }

    private sealed class FakeTargets(string gameId) : IGameTargetRegistry
    {
        private readonly GameTarget _target = new(
            gameId, "Test game", "main", "Test instance",
            GameTargetKind.Profile, GameTargetIsolation.Switched,
            "1.0", 1, Active: true)
        {
            Capabilities =
            [
                GameTargetCapabilities.Content,
                GameTargetCapabilities.Backup,
            ],
            CheckpointSets = ["main"],
        };

        public Task<IReadOnlyList<GameTarget>> ListAsync(
            string? game = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTarget>>([_target]);

        public Task<GameTarget?> FindAsync(
            string game, string targetId, CancellationToken ct = default) =>
            Task.FromResult<GameTarget?>(string.Equals(targetId, "main", StringComparison.Ordinal)
                ? _target
                : null);

        public Task<GameTarget> SelectAsync(
            string game, string targetId, CancellationToken ct = default) =>
            Task.FromResult(_target);

        public Task<GameTarget> CreateAsync(
            string game, GameTargetCreateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(
            string game, string targetId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeCheckpoints : IGameTargetCheckpoints
    {
        public string? Created { get; private set; }

        public Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
            string? gameId = null, string? targetId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTargetCheckpoint>>([]);

        public Task<GameTargetCheckpoint> CreateAsync(
            string gameId, string targetId, string reason, CancellationToken ct = default)
        {
            Created = targetId;
            return Task.FromResult(new GameTargetCheckpoint(
                "cp-content", gameId, "Test game", targetId, "Test instance",
                DateTimeOffset.UtcNow, reason, 1, 1, []));
        }

        public Task<GameTargetCheckpointRestore> RestoreAsync(
            string checkpointId, CancellationToken ct = default) =>
            Task.FromResult(new GameTargetCheckpointRestore(checkpointId, 1, 1, [], []));

        public Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    [Fact]
    public async Task ANullProfileListIsAnEmptyListNotACrash()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new NullProfileGame());
        var adapter = new ContentOperationsAdapter(registry);

        var listed = await adapter.ExecuteAsync(
            "content.list", new ContentListInput(), new NoContext(), CancellationToken.None);

        listed.Succeeded.Should().BeTrue();
        listed.Payload.Should().BeOfType<LauncherContentProfileList>()
            .Which.Profiles.Should().BeEmpty();
    }

    private sealed class ActiveProfileGame : IGameStatus, IContentGame
    {
        public string Id => "eco:active";
        public string DisplayName => "Active profiles";
        public string GameId => Id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>(
            [
                new ContentProfile(GameId, "active", "Active", "1.0", [], new ContentPolicy())
                {
                    IsActive = true,
                },
                new ContentProfile(GameId, "secondary", "Secondary", "1.0", [], new ContentPolicy())
                {
                    IsActive = false,
                },
            ]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));
    }

    private sealed class SingleInstallGame(string gameId = "eco:single")
        : IGameStatus, IContentGame
    {
        public string Id => gameId;
        public string DisplayName => "Single install";
        public string GameId => gameId;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>(
            [
                new ContentProfile(
                    GameId, ContentInstanceIds.Single, "Single install", "1.0", [],
                    new ContentPolicy()),
            ]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));
    }

    private sealed class NullProfileGame : IGameStatus, IContentGame
    {
        public string Id => "eco:null-profiles";
        public string DisplayName => "Null profiles";
        public string GameId => Id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>(null!);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));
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
                new ContentProfile(
                    GameId, "main", "Plan instance", "1.0", [], new ContentPolicy()),
            ]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));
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
