using FluentAssertions;

namespace Re.Steam.Tests;

public sealed class SteamClientTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-steam-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task BuildsExactLaunchInstallAndWorkshopArguments()
    {
        var root = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        var environment = SteamEnvironment.Discover([], new SteamDiscoveryOptions(
            Root: root, Home: _root))!;
        var runner = new RecordingRunner();
        var client = new SteamClient(environment, runner);

        await client.LaunchAsync(1281930, ["-world", "My World"], default);
        await client.InstallAsync(105600, default);
        await client.ValidateAsync(105600, default);
        await client.DownloadWorkshopAsync(1281930, [2562953970, 2563309347], default);

        runner.Requests.Should().HaveCount(4);
        runner.Requests[0].Arguments.Should().ContainInOrder(
            "-applaunch", "1281930", "-world", "My World");
        runner.Requests[0].WaitForExit.Should().BeFalse();
        runner.Requests[1].Arguments.Should().Contain("steam://install/105600");
        runner.Requests[1].WaitForExit.Should().BeFalse();
        runner.Requests[2].Arguments.Should().Contain("steam://validate/105600");
        runner.Requests[3].Arguments.Should().ContainInOrder(
            "+workshop_download_item", "1281930", "2562953970",
            "+workshop_download_item", "1281930", "2563309347");
    }

    private sealed class RecordingRunner : ISteamCommandRunner
    {
        public List<SteamCommandSpec> Requests { get; } = [];

        public Task<SteamCommandResult> RunAsync(SteamCommandSpec spec, CancellationToken ct)
        {
            Requests.Add(spec);
            return Task.FromResult(new SteamCommandResult(true, 0, string.Empty, string.Empty));
        }
    }
}
