using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.LauncherHost;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.Cli.Tests;

public sealed class ApplicationInstallTriggerHostTests
{
    private static readonly string[] TriggerEnvironmentVariables =
    [
        ApplicationInstallDetector.SteamPathOverrideVariable,
        ApplicationInstallDetector.DiscordPathOverrideVariable,
        ApplicationInstallDetector.EpicPathOverrideVariable,
    ];

    [Fact]
    public async Task Host_wires_one_lazy_cached_detector_and_explicit_refresh_reprobes()
    {
        var root = Directory.CreateTempSubdirectory("rook-trigger-host-").FullName;
        var steam = Directory.CreateDirectory(Path.Combine(root, "steam")).FullName;
        var discord = Path.Combine(root, "missing-discord");
        var epic = Path.Combine(root, "missing-epic");
        var previous = SaveEnvironment();
        try
        {
            SetOverrides(steam, discord, epic);
            var clock = new GenerationTestClock(
                new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                time: clock);

            var detector = host.Current.Services.Find<IApplicationInstallDetector>();
            detector.Should().NotBeNull();
            host.Current.Services.Find<IApplicationTriggerSource>().Should().NotBeNull();

            var cliServices = host.Runtime.CreateModuleServices(
                host.Runtime.ProductSettings,
                daemonMode: false,
                host.Runtime.ModuleTrust,
                revocations: null,
                revocationError: null,
                timeProvider: clock);
            cliServices.Find<IApplicationInstallDetector>().Should().BeSameAs(detector);
            cliServices.Find<IApplicationTriggerSource>().Should().NotBeNull();

            // No probe ran at host/generation construction: the first query stamps the advanced time.
            clock.Advance(TimeSpan.FromMinutes(1));
            var first = await host.Current.Api.QueryApplicationInstallTriggersAsync();
            first.ObservedAt.Should().Be(clock.GetUtcNow());
            first.FromCache.Should().BeFalse();
            first.Triggers.Should().Equal(ApplicationTriggerIds.AppInstalledSteam);

            var json = Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(
                first, ApplicationApiJsonContext.Default.ApplicationInstallTriggerSnapshot));
            json.Should().Contain("\"triggers\"");
            json.Should().Contain("\"observedAt\"");
            json.Should().Contain("\"fromCache\"");
            json.Should().NotContain(root);
            json.Should().NotContain("present");

            Directory.Delete(steam);
            clock.Advance(TimeSpan.FromSeconds(10));
            var cached = await host.Current.Api.QueryApplicationInstallTriggersAsync();
            cached.FromCache.Should().BeTrue();
            cached.ObservedAt.Should().Be(first.ObservedAt);
            cached.Triggers.Should().Equal(ApplicationTriggerIds.AppInstalledSteam);

            clock.Advance(TimeSpan.FromMinutes(1));
            var refreshed = await host.Current.Api.QueryApplicationInstallTriggersAsync(refresh: true);
            refreshed.FromCache.Should().BeFalse();
            refreshed.ObservedAt.Should().Be(clock.GetUtcNow());
            refreshed.Triggers.Should().BeEmpty();

            var reloaded = await host.Launcher.Generations.ReloadAsync();
            reloaded.Services.Find<IApplicationInstallDetector>().Should().BeSameAs(
                detector,
                "the host runtime owns one cached detector across generations");
        }
        finally
        {
            RestoreEnvironment(previous);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Generation_without_trigger_source_fails_closed_with_capability_unavailable()
    {
        await using var host = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, _) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-no-triggers")));

        var query = () => host.Current.Api.QueryApplicationInstallTriggersAsync();
        var error = (await query.Should().ThrowAsync<ApiException>()).Which;

        error.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        error.Error.Details!["capability"].Should().Be("application-triggers");
    }

    private static Dictionary<string, string?> SaveEnvironment()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var variable in TriggerEnvironmentVariables)
            values[variable] = Environment.GetEnvironmentVariable(variable);
        return values;
    }

    private static void SetOverrides(string steam, string discord, string epic)
    {
        Environment.SetEnvironmentVariable(
            ApplicationInstallDetector.SteamPathOverrideVariable, steam);
        Environment.SetEnvironmentVariable(
            ApplicationInstallDetector.DiscordPathOverrideVariable, discord);
        Environment.SetEnvironmentVariable(
            ApplicationInstallDetector.EpicPathOverrideVariable, epic);
    }

    private static void RestoreEnvironment(Dictionary<string, string?> previous)
    {
        foreach (var (variable, value) in previous)
            Environment.SetEnvironmentVariable(variable, value);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
