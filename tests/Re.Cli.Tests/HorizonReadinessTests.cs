using FluentAssertions;
using Re.Cli.App;
using Re.Cli.Commands.Product;
using Re.Eco.Horizon;

namespace Re.Cli.Tests;

/// <summary>Sunrise reports first-run readiness from local launcher state, and its status command
/// names the shortest command sequence for the state it found.</summary>
public sealed class HorizonReadinessTests
{
    private const string Tag = "dev-2026-11-24-f8aa80e";

    [Fact]
    public async Task NoBuildIsNotReadyAndPointsAtSetup()
    {
        var readiness = new HorizonReadiness(
            new FakeLauncher(Status()), new FakeSessions(canProvide: false));

        var report = await readiness.InspectAsync();

        report.EcosystemId.Should().Be("eco:sunrise");
        report.DisplayName.Should().Be("Sunrise");
        report.Ready.Should().BeFalse();
        report.Summary.Should().Be("No build installed");
        report.Next.Should().Be("rl sunrise setup");
        report.Steps.Select(step => step.Label).Should().Equal(
            "Build installed", "Resources prepared", "Ready to play");
        report.Steps.Should().OnlyContain(step => !step.Done);
        report.Steps.Select(step => step.Command).Should().OnlyContain(
            command => command == "rl sunrise setup");
    }

    [Fact]
    public async Task InstalledBuildWithoutResourcesPointsAtPrepareForThatBuild()
    {
        var readiness = new HorizonReadiness(
            new FakeLauncher(Status(selected: Tag, prepared: false, InstalledBuild())),
            new FakeSessions(canProvide: false));

        var report = await readiness.InspectAsync();

        report.Ready.Should().BeFalse();
        report.Summary.Should().Be("Build installed but not prepared");
        report.Next.Should().Be($"rl sunrise prepare --build {Tag}");
        report.Steps[0].Done.Should().BeTrue();
        report.Steps[0].Command.Should().BeNull();
        report.Steps[1].Done.Should().BeFalse();
        report.Steps[2].Done.Should().BeFalse();
        report.Steps[1].Command.Should().Be($"rl sunrise prepare --build {Tag}");
        report.Steps[2].Command.Should().Be($"rl sunrise prepare --build {Tag}");
    }

    [Fact]
    public async Task InstalledAndPreparedBuildIsReadyWithNoFurtherSetup()
    {
        var readiness = new HorizonReadiness(
            new FakeLauncher(Status(selected: Tag, prepared: true, InstalledBuild())),
            new FakeSessions(canProvide: false));

        var report = await readiness.InspectAsync();

        report.Ready.Should().BeTrue();
        report.Summary.Should().Be("Ready to play");
        report.Next.Should().Be(
            "rl sunrise play --offline --username NAME --allow-launch");
        report.Steps.Should().OnlyContain(step => step.Done);
        report.Steps.Should().OnlyContain(step => step.Command == null);
    }

    [Fact]
    public async Task StatusNextIsSetupWhenNoBuildIsInstalled()
    {
        var result = await StatusAsync(Status());

        result.Succeeded.Should().BeTrue();
        Next(result).Should().Be("rl sunrise setup");
    }

    [Fact]
    public async Task StatusNextPreparesTheInstalledBuild()
    {
        var result = await StatusAsync(
            Status(selected: Tag, prepared: false, InstalledBuild()));

        result.Succeeded.Should().BeTrue();
        Next(result).Should().Be($"rl sunrise prepare --build {Tag}");
    }

    [Fact]
    public async Task StatusNextIsOnlinePlayWhenReadyWithASession()
    {
        var result = await StatusAsync(
            Status(selected: Tag, prepared: true, InstalledBuild()),
            new FakeSessions(canProvide: true));

        result.Succeeded.Should().BeTrue();
        Next(result).Should().Be("rl sunrise play --allow-launch");
    }

    [Fact]
    public async Task StatusNextIsOfflinePlayWhenReadyWithoutASession()
    {
        var result = await StatusAsync(
            Status(selected: Tag, prepared: true, InstalledBuild()));

        result.Succeeded.Should().BeTrue();
        Next(result).Should().Be(
            "rl sunrise play --offline --username NAME --allow-launch");
    }

    private static async Task<ProductCommandResult> StatusAsync(
        HorizonStatus status,
        IHorizonSessionSource? sessions = null) =>
        await new HorizonOperationsAdapter(new FakeLauncher(status), null!, sessions)
            .ExecuteAsync("horizon.status", new HorizonStatusInput(), null!, default);

    private static string? Next(ProductCommandResult result) =>
        result.Fields.Single(field => field.Label == "Next").Value;

    private static HorizonVersion InstalledBuild() =>
        new(Tag, "Dev build", null, Installed: true, AvailableHere: true, Prerelease: false);

    private static HorizonStatus Status(
        string? selected = null,
        bool prepared = false,
        params HorizonVersion[] versions) =>
        new(
            "/data/sunrise",
            "rl built-in",
            [],
            new HorizonVersions(versions, selected),
            new HorizonAccounts([], SignInConfigured: false, Owner: false),
            prepared);

    private sealed class FakeLauncher(HorizonStatus status) : IHorizonLauncher
    {
        public string Executable => status.LauncherPath;

        public Task<HorizonStatus> StatusAsync(CancellationToken ct) =>
            Task.FromResult(status);

        public Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HorizonInstance>>(status.Instances);

        public Task<HorizonVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
            Task.FromResult(status.Versions);

        public Task<HorizonAccounts> AccountsAsync(CancellationToken ct) =>
            Task.FromResult(status.Accounts);

        public Task<IReadOnlyList<HorizonMod>> ModsAsync(
            string instanceId,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HorizonMod>>([]);
    }

    private sealed class FakeSessions(bool canProvide) : IHorizonSessionSource
    {
        public Task<bool> CanProvideAsync(CancellationToken ct) =>
            Task.FromResult(canProvide);

        public Task<HorizonSession?> GetAsync(CancellationToken ct) =>
            Task.FromResult<HorizonSession?>(null);
    }
}
