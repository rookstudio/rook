using FluentAssertions;
using Re.Application.Play;
using Re.Product;
using Re.Testing;

namespace Re.Application.Tests.Product;

public sealed class GameTargetRegistryTests
{
    [Fact]
    public async Task PublishedTargetsAreTheCanonicalList()
    {
        var game = new TargetGame();
        var statuses = new GameStatusRegistry();
        statuses.Add(game);
        var registry = new GameTargetRegistry(statuses);

        var targets = await registry.ListAsync();

        targets.Select(target => target.Id).Should().Equal("creative", "survival");
        targets.Select(target => target.Active).Should().Equal(false, true);
        targets.Should().OnlyContain(target =>
            target.GameId == "eco:target"
            && target.Capabilities.Contains(GameTargetCapabilities.Share));
    }

    [Fact]
    public async Task LegacyInstanceStatusIsProjectedWhenNoTargetsArePublished()
    {
        var statuses = new GameStatusRegistry();
        statuses.Add(new LegacyInstanceGame());
        var registry = new GameTargetRegistry(statuses);

        var target = await registry.FindAsync("eco:legacy", "old");

        target.Should().NotBeNull();
        target!.Kind.Should().Be(GameTargetKind.Instance);
        target.Isolation.Should().Be(GameTargetIsolation.Isolated);
        target.Installed.Should().BeTrue();
    }

    [Fact]
    public async Task SelectDelegatesToTheGameRule()
    {
        var game = new TargetGame();
        var statuses = new GameStatusRegistry();
        statuses.Add(game);
        var registry = new GameTargetRegistry(statuses);

        var selected = await registry.SelectAsync("eco:target", "creative");

        selected.Id.Should().Be("creative");
        selected.Active.Should().BeTrue();
        game.Selected.Should().Be("creative");
    }

    [Fact]
    public async Task GlobalTargetWithoutARuleRefusesSelection()
    {
        var statuses = new GameStatusRegistry();
        statuses.Add(new GlobalGame());
        var registry = new GameTargetRegistry(statuses);

        var action = () => registry.SelectAsync("eco:global", "install");

        await action.Should().ThrowAsync<GameTargetException>()
            .Where(exception => exception.Code == GameTargetErrorCodes.NoSwitch);
    }

    [Fact]
    public async Task PublishedTargetsCarryLedgerProjectedActivity()
    {
        var stats = await StatsWithInstanceActivityAsync("eco:published", "main", 45);
        var statuses = new GameStatusRegistry();
        statuses.Add(new PublishedActivityGame());
        var registry = new GameTargetRegistry(statuses, stats);

        var target = await registry.FindAsync("eco:published", "main");

        target.Should().NotBeNull();
        target!.Activity.Should().NotBeNull();
        target.Activity!.PlayedSeconds.Should().Be(45);
        target.Activity.Running.Should().BeFalse();
    }

    [Fact]
    public async Task LegacyProjectionUsesCanLaunchAndProjectsInstanceActivity()
    {
        var stats = await StatsWithInstanceActivityAsync("eco:legacy-launch", "old", 30);
        var statuses = new GameStatusRegistry();
        statuses.Add(new LaunchableLegacyGame());
        var registry = new GameTargetRegistry(statuses, stats);

        var target = await registry.FindAsync("eco:legacy-launch", "old");

        target.Should().NotBeNull();
        target!.Capabilities.Should().Contain(GameTargetCapabilities.Launch);
        target.Activity.Should().NotBeNull();
        target.Activity!.PlayedSeconds.Should().Be(30);
    }

    private static async Task<PlayStatsService> StatsWithInstanceActivityAsync(
        string gameId, string instanceId, long seconds)
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var started = DateTimeOffset.UtcNow.AddMinutes(-5);
        await stats.BeginAsync(new PlaySessionStart(
            gameId, gameId, SessionId: $"{gameId}-session",
            InstanceId: instanceId, InstanceName: instanceId, StartedAt: started));
        await stats.FinishAsync(
            $"{gameId}-session",
            new PlaySessionFinish(
                PlaySessionStates.Exited,
                EndedAt: started.AddSeconds(seconds),
                Duration: TimeSpan.FromSeconds(seconds),
                ExitCode: 0,
                Started: true,
                Successful: true));
        return stats;
    }

    private sealed class PublishedActivityGame : IGameStatus
    {
        public string Id => "eco:published";
        public string DisplayName => "Published";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", [])
            {
                Targets =
                [
                    new GameTarget(
                        Id, DisplayName, "main", "Main",
                        GameTargetKind.Profile, GameTargetIsolation.Switched,
                        null, 0, Active: true),
                ],
            });
    }

    private sealed class LaunchableLegacyGame : IGameStatus
    {
        public string Id => "eco:legacy-launch";
        public string DisplayName => "Legacy launch";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", [])
            {
                Instances =
                [
                    new LauncherInstanceView(
                        "old", "Old", Id, "1.0",
                        Selected: true, Installed: true, PendingInstall: false, AccountId: null),
                ],
                SelectedInstanceId = "old",
                Capabilities = new GameCapabilities { CanLaunch = true },
            });
    }

    [Fact]
    public async Task CreateAndDeleteDelegateToTheGameLifecycle()
    {
        var game = new LifecycleGame();
        var statuses = new GameStatusRegistry();
        statuses.Add(game);
        var registry = new GameTargetRegistry(statuses);

        var created = await registry.CreateAsync(
            game.Id, new GameTargetCreateRequest("second"));
        await registry.DeleteAsync(game.Id, "first");

        created.Id.Should().Be("second");
        game.Deleted.Should().Be("first");
    }

    private sealed class TargetGame : IGameStatus, IGameTargetSwitch
    {
        public string Selected { get; private set; } = "survival";

        public string Id => "eco:target";
        public string DisplayName => "Target";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id, DisplayName, Ready: true, Summary: "ready", Steps: [])
            {
                Targets =
                [
                    Target("survival", "Survival", Active: Selected == "survival"),
                    Target("creative", "Creative", Active: Selected == "creative"),
                ],
            });

        public Task<GameTarget> SelectTargetAsync(
            string targetId, CancellationToken ct = default)
        {
            Selected = targetId;
            return Task.FromResult(Target(targetId, targetId, Active: true));
        }

        private static GameTarget Target(string id, string name, bool Active) =>
            new(
                "eco:target",
                "Target",
                id,
                name,
                GameTargetKind.Profile,
                GameTargetIsolation.Switched,
                null,
                0,
                Active)
            {
                Capabilities = [GameTargetCapabilities.Share],
            };
    }

    [Fact]
    public async Task NullPublishedTargetEntriesAreIgnored()
    {
        var statuses = new GameStatusRegistry();
        statuses.Add(new NullTargetGame());
        var registry = new GameTargetRegistry(statuses);

        var targets = await registry.ListAsync();

        targets.Should().ContainSingle().Which.Id.Should().Be("valid");
    }

    [Fact]
    public async Task ProjectedLifecycleGameAdvertisesCreationBeforeItsFirstTarget()
    {
        var statuses = new GameStatusRegistry();
        statuses.Add(new UnpublishedLifecycleGame());
        var registry = new GameTargetRegistry(statuses);

        var target = await registry.FindAsync("eco:unpublished-lifecycle", "install");

        target.Should().NotBeNull();
        target!.Rules.CanCreate.Should().BeTrue();
    }

    [Fact]
    public async Task ProjectedOrdinaryGameDoesNotAdvertiseCreation()
    {
        var statuses = new GameStatusRegistry();
        statuses.Add(new UnpublishedGame());
        var registry = new GameTargetRegistry(statuses);

        var target = await registry.FindAsync("eco:unpublished", "install");

        target.Should().NotBeNull();
        target!.Rules.CanCreate.Should().BeFalse();
    }

    private sealed class UnpublishedLifecycleGame : IGameStatus, IGameTargetLifecycle
    {
        public string Id => "eco:unpublished-lifecycle";
        public string DisplayName => "Unpublished lifecycle";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id, DisplayName, Ready: true, Summary: "ready", Steps: []));

        public Task<GameTarget> CreateTargetAsync(
            GameTargetCreateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteTargetAsync(string targetId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class UnpublishedGame : IGameStatus
    {
        public string Id => "eco:unpublished";
        public string DisplayName => "Unpublished";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id, DisplayName, Ready: true, Summary: "ready", Steps: []));
    }

    private sealed class LifecycleGame : IGameStatus, IGameTargetLifecycle
    {
        public string Id => "eco:lifecycle";
        public string DisplayName => "Lifecycle";
        public string? Deleted { get; private set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id, DisplayName, Ready: true, Summary: "ready", Steps: [])
            {
                Targets =
                [
                    new GameTarget(
                        Id, DisplayName, "first", "First",
                        GameTargetKind.Profile, GameTargetIsolation.Switched,
                        null, 0, Active: true)
                    {
                        Rules = new GameTargetRules(CanCreate: true, CanDelete: true),
                    },
                ],
            });

        public Task<GameTarget> CreateTargetAsync(
            GameTargetCreateRequest request, CancellationToken ct = default) =>
            Task.FromResult(new GameTarget(
                Id, DisplayName, request.Name, request.Name,
                GameTargetKind.Profile, GameTargetIsolation.Switched,
                null, 0, Active: false)
            {
                Rules = new GameTargetRules(CanCreate: true, CanDelete: true),
            });

        public Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
        {
            Deleted = targetId;
            return Task.CompletedTask;
        }
    }

    private sealed class NullTargetGame : IGameStatus
    {
        public string Id => "eco:null-target";
        public string DisplayName => "Null target";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", [])
            {
                Targets =
                [
                    null!,
                    new GameTarget(
                        Id, DisplayName, "valid", "Valid",
                        GameTargetKind.Profile, GameTargetIsolation.Switched,
                        null, 0, Active: true),
                ],
            });
    }

    private sealed class LegacyInstanceGame : IGameStatus
    {
        public string Id => "eco:legacy";
        public string DisplayName => "Legacy";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id, DisplayName, Ready: true, Summary: "ready", Steps: [])
            {
                Instances =
                [
                    new LauncherInstanceView(
                        "old", "Old", Id, "1.0", Selected: true,
                        Installed: true, PendingInstall: false, AccountId: null),
                ],
                SelectedInstanceId = "old",
            });
    }

    private sealed class GlobalGame : IGameStatus
    {
        public string Id => "eco:global";
        public string DisplayName => "Global";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id, DisplayName, Ready: true, Summary: "ready", Steps: [])
            {
                Targets =
                [
                    new GameTarget(
                        Id, DisplayName, "install", "Install",
                        GameTargetKind.Global, GameTargetIsolation.GlobalMutation,
                        null, 0, Active: true)
                    {
                        Rules = new GameTargetRules(CanSelect: false),
                    },
                ],
            });
    }
}
