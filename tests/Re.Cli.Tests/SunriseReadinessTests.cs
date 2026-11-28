using FluentAssertions;
using Re.Cli.App;
using Re.Cli.Commands.Product;
using Re.Eco.Sunrise;

namespace Re.Cli.Tests;

/// <summary>Sunrise reports first-run readiness from local launcher state, and its status command
/// names the shortest command sequence for the state it found.</summary>
public sealed class SunriseReadinessTests
{
    private const string Tag = "dev-2026-11-24-f8aa80e";

    [Fact]
    public async Task NoBuildIsNotReadyAndPointsAtSetup()
    {
        var readiness = new SunriseReadiness(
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
        var readiness = new SunriseReadiness(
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
        var readiness = new SunriseReadiness(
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
        SunriseStatus status,
        ISunriseSessionSource? sessions = null) =>
        await new SunriseOperationsAdapter(new FakeLauncher(status), null!, sessions)
            .ExecuteAsync("sunrise.status", new SunriseStatusInput(), null!, default);

    private static string? Next(ProductCommandResult result) =>
        result.Fields.Single(field => field.Label == "Next").Value;

    private static SunriseVersion InstalledBuild() =>
        new(Tag, "Dev build", null, Installed: true, AvailableHere: true, Prerelease: false);

    private static SunriseStatus Status(
        string? selected = null,
        bool prepared = false,
        params SunriseVersion[] versions) =>
        new(
            "/data/sunrise",
            "rl built-in",
            [],
            new SunriseVersions(versions, selected),
            new SunriseAccounts([], SignInConfigured: false, Owner: false),
            prepared);

    private sealed class FakeLauncher(SunriseStatus status) : ISunriseLauncher
    {
        public string Executable => status.LauncherPath;

        public Task<SunriseStatus> StatusAsync(CancellationToken ct) =>
            Task.FromResult(status);

        public Task<IReadOnlyList<SunriseInstance>> InstancesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SunriseInstance>>(status.Instances);

        public Task<SunriseVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
            Task.FromResult(status.Versions);

        public Task<SunriseAccounts> AccountsAsync(CancellationToken ct) =>
            Task.FromResult(status.Accounts);

        public Task<IReadOnlyList<SunriseMod>> ModsAsync(
            string instanceId,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SunriseMod>>([]);
    }

    private sealed class FakeSessions(bool canProvide) : ISunriseSessionSource
    {
        public Task<bool> CanProvideAsync(CancellationToken ct) =>
            Task.FromResult(canProvide);

        public Task<SunriseSession?> GetAsync(CancellationToken ct) =>
            Task.FromResult<SunriseSession?>(null);
    }
}
