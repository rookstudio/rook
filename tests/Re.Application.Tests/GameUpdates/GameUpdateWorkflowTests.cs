using FluentAssertions;
using Re.Product;

namespace Re.Application.GameUpdates;

public sealed class GameUpdateWorkflowTests
{
    [Fact]
    public async Task AMandatoryAvailableUpdateBlocksTheLaunch()
    {
        var game = new FakeGame("eco:always") { Available = true, Mandatory = true };
        var workflow = new GameUpdateWorkflow(Registry(game));

        var gate = await workflow.PrepareLaunchAsync(game.GameId, "main");

        gate.Attempted.Should().BeTrue();
        gate.Satisfied.Should().BeFalse();
        gate.InstalledVersion.Should().Be("1.0.0");
        gate.RequiredVersion.Should().Be("2.0.0");
        gate.BlockingReason.Should().Contain("runs only on 2.0.0");
        gate.Next.Should().Be(
            "rl game update apply eco:always --instance main --yes --allow-download");
    }

    [Fact]
    public async Task AnOptionalUpdateNeverBlocks()
    {
        var game = new FakeGame("eco:optional") { Available = true };
        var workflow = new GameUpdateWorkflow(Registry(game));

        var gate = await workflow.PrepareLaunchAsync(game.GameId, null);

        gate.Attempted.Should().BeTrue();
        gate.Satisfied.Should().BeTrue();
        gate.Next.Should().BeNull();
        gate.RequiredVersion.Should().Be("2.0.0");
    }

    [Fact]
    public async Task AFailedCheckWarnsWithoutBlocking()
    {
        var game = new FakeGame("eco:broken") { FailCheck = true };
        var workflow = new GameUpdateWorkflow(Registry(game));

        var gate = await workflow.PrepareLaunchAsync(game.GameId, null);

        gate.Attempted.Should().BeTrue();
        gate.Satisfied.Should().BeTrue();
        gate.Warning.Should().Be("the update source is unreachable");
    }

    [Fact]
    public async Task ALaunchForAGameWithoutTheCapabilityIsNotAttempted()
    {
        var workflow = new GameUpdateWorkflow(new GameStatusRegistry());

        var gate = await workflow.PrepareLaunchAsync("eco:plain", null);

        gate.Attempted.Should().BeFalse();
        gate.Satisfied.Should().BeTrue();
    }

    [Fact]
    public async Task ApplyRefusesWithoutConfirmationAndNeverCallsTheGame()
    {
        var game = new FakeGame("eco:always") { Available = true };
        var workflow = new GameUpdateWorkflow(Registry(game));

        var act = () => workflow.ApplyAsync(new GameUpdateRequest(game.GameId));

        (await act.Should().ThrowAsync<GameUpdateException>())
            .Which.Code.Should().Be(GameUpdateErrorCodes.ConfirmationRequired);
        game.Applied.Should().Be(0);
    }

    [Fact]
    public async Task ApplyStampsTheGameItResolved()
    {
        var game = new FakeGame("eco:always") { Available = true };
        var workflow = new GameUpdateWorkflow(Registry(game));

        var result = await workflow.ApplyAsync(
            new GameUpdateRequest(Confirmed: true, AllowDownload: true));

        result.Updated.Should().BeTrue();
        game.LastApply?.GameId.Should().Be("eco:always");
        game.LastApply!.AllowDownload.Should().BeTrue();
    }

    [Fact]
    public async Task AnAmbiguousRequestNamesTheGameItNeeds()
    {
        var workflow = new GameUpdateWorkflow(
            Registry(new FakeGame("eco:a"), new FakeGame("eco:b")));

        var act = () => workflow.CheckAsync(null, null);

        (await act.Should().ThrowAsync<GameUpdateException>())
            .Which.Code.Should().Be(GameUpdateErrorCodes.AmbiguousGame);
    }

    [Fact]
    public async Task VerifyAndRepairUseTheIntegrityCapability()
    {
        var game = new FakeGame("eco:always");
        var workflow = new GameUpdateWorkflow(Registry(game));

        var verified = await workflow.VerifyAsync(game.GameId, null);
        verified.Complete.Should().BeFalse();
        verified.Missing.Should().Be(1);
        verified.Findings.Should().ContainSingle()
            .Which.Path.Should().Be("Client/HytaleClient");

        var unconfirmed = () => workflow.RepairAsync(new GameRepairRequest(game.GameId));
        (await unconfirmed.Should().ThrowAsync<GameUpdateException>())
            .Which.Code.Should().Be(GameUpdateErrorCodes.ConfirmationRequired);
        game.Repaired.Should().Be(0);

        var repaired = await workflow.RepairAsync(
            new GameRepairRequest(game.GameId, Confirmed: true, AllowDownload: true));
        repaired.Repaired.Should().Be(1);
        repaired.Findings.Single().Repaired.Should().BeTrue();
        game.LastRepair?.AllowDownload.Should().BeTrue();
    }

    [Fact]
    public async Task StrictModeBlocksAFailedCheckForAMandatoryGame()
    {
        var game = new FakeGame("eco:always") { FailCheck = true, RequiresCurrent = true };
        var settings = new FakeSettings();
        var workflow = new GameUpdateWorkflow(Registry(game), settings);
        await workflow.SetStrictAsync(true);

        var gate = await workflow.PrepareLaunchAsync(game.GameId, null);

        gate.Satisfied.Should().BeFalse();
        gate.BlockingReason.Should().Contain("strict policy");
        gate.Next.Should().Be("rl game update check eco:always");
    }

    [Fact]
    public async Task LenientModeWarnsOnTheSameFailure()
    {
        var game = new FakeGame("eco:always") { FailCheck = true, RequiresCurrent = true };
        var workflow = new GameUpdateWorkflow(Registry(game), new FakeSettings());

        var gate = await workflow.PrepareLaunchAsync(game.GameId, null);

        gate.Satisfied.Should().BeTrue();
        gate.Warning.Should().Be("the update source is unreachable");
    }

    [Fact]
    public async Task AVersionsCapabilityIsResolvedAndAListlessGameRefuses()
    {
        var game = new FakeGame("eco:select") { Versions = ["1.0.0", "2.0.0"] };
        var workflow = new GameUpdateWorkflow(Registry(game));

        var versions = await workflow.ListVersionsAsync(game.GameId, null);

        versions.Select(version => version.Version).Should().Equal("1.0.0", "2.0.0");

        var registry = new GameStatusRegistry();
        registry.Add(new PlainGame("eco:plain"));
        var plain = new GameUpdateWorkflow(registry);
        var act = () => plain.ListVersionsAsync("eco:plain", null);
        (await act.Should().ThrowAsync<GameUpdateException>())
            .Which.Code.Should().Be(GameUpdateErrorCodes.VersionsUnavailable);
    }

    private static GameStatusRegistry Registry(params FakeGame[] games)
    {
        var registry = new GameStatusRegistry();
        foreach (var game in games)
            registry.Add(game);
        return registry;
    }

    private sealed class PlainGame(string gameId) : IGameStatus
    {
        public string Id => gameId;
        public string DisplayName => gameId;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));
    }

    private sealed class FakeSettings : IGameUpdatePolicySettings
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public Task<string> ReadAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_values.TryGetValue(key, out var value) ? value : string.Empty);

        public Task WriteAsync(string key, string value, CancellationToken ct = default)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGame(string gameId) : IGameStatus, IGameUpdate, IGameVerify, IGameVersions
    {
        bool IGameUpdate.RequiresCurrentVersion => RequiresCurrent;

        public Task<IReadOnlyList<GameVersionInfo>> ListAsync(
            string? instanceId,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameVersionInfo>>(
                (Versions ?? []).Select(version => new GameVersionInfo(version)).ToArray());

        public string Id => gameId;
        public string DisplayName => gameId;
        public string GameId => gameId;
        public bool Available { get; init; }
        public bool Mandatory { get; init; }
        public bool FailCheck { get; init; }
        public bool RequiresCurrent { get; init; }
        public IReadOnlyList<string>? Versions { get; init; }
        public int Applied { get; private set; }
        public int Repaired { get; private set; }
        public GameUpdateRequest? LastApply { get; private set; }
        public GameRepairRequest? LastRepair { get; private set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<GameUpdateCheck> CheckAsync(
            string? instanceId,
            CancellationToken ct = default)
        {
            if (FailCheck)
                throw new GameUpdateException(
                    GameUpdateErrorCodes.CheckFailed, "the update source is unreachable");
            return Task.FromResult(new GameUpdateCheck(
                GameId,
                instanceId,
                "1.0.0",
                "2.0.0",
                Available,
                Mandatory,
                Available ? "2.0.0 is available" : "the install is current"));
        }

        public Task<GameUpdateResult> ApplyAsync(
            GameUpdateRequest request,
            IProgress<GameUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            LastApply = request;
            Applied++;
            return Task.FromResult(new GameUpdateResult(
                GameId, request.InstanceId, true, "1.0.0", "2.0.0", "updated"));
        }

        public Task<GameVerifyResult> VerifyAsync(
            string? instanceId,
            CancellationToken ct = default) =>
            Task.FromResult(new GameVerifyResult(
                GameId, instanceId, false, 10, 1, 0, "one file is missing")
            {
                Findings = [new GameVerifyFinding(
                    "missing", "The client executable is missing.", "Client/HytaleClient")],
            });

        public Task<GameVerifyResult> RepairAsync(
            GameRepairRequest request,
            IProgress<GameUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            LastRepair = request;
            Repaired++;
            return Task.FromResult(new GameVerifyResult(
                GameId, request.InstanceId, true, 10, 1, 1, "restored one file")
            {
                Findings =
                [
                    new GameVerifyFinding(
                        "missing", "The client executable is missing.", "Client/HytaleClient")
                    {
                        Repaired = true,
                    },
                ],
            });
        }
    }
}
