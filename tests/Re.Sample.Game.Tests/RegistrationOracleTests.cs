using System.Text.Json;
using FluentAssertions;
using Re.Module.Testing;
using Re.Sample.Game;
using Xunit;

namespace Re.Sample.Game.Tests;

/// <summary>The sample game is the second in-repo golden fixture: a small but real game module
/// that declares a game status, a command with a typed payload and a manifest contribution.</summary>
public sealed class RegistrationOracleTests
{
    [Fact]
    public async Task SampleGameRegistrationMatchesGolden()
    {
        var snapshot = await ModuleRegistrationOracle.CaptureAsync(
            new GameModule(),
            new ModuleTestHostOptions { ManifestPath = ManifestPath() });

        snapshot.ModuleIds.Should().Equal("sample-game");

        var goldenPath = GoldenPath();

        File.Exists(goldenPath).Should().BeTrue(
            $"the sample-game registration golden is missing at {goldenPath}; regenerate it deliberately");
        snapshot.CanonicalJson.Should().Be(File.ReadAllText(goldenPath));

        using var document = JsonDocument.Parse(snapshot.CanonicalJson);
        var module = document.RootElement.GetProperty("modules")[0];
        module.GetProperty("manifest").GetProperty("kind").GetString().Should().Be("game");
        module.GetProperty("manifest").GetProperty("capabilities")[0].GetString()
            .Should().Be("sample:status");
        module.GetProperty("games")[0].GetProperty("id").GetString().Should().Be("eco:sample");
        module.GetProperty("plugins")[0].GetProperty("commands")[0]
            .GetProperty("payloadName").GetString().Should().Be("SampleStatus");
        document.RootElement.GetProperty("cliSurface").GetProperty("commands")[0]
            .GetProperty("route").GetString().Should().Be("re.product.sample.status");
        snapshot.CanonicalJson.Should().NotContain(Path.GetTempPath());
    }

    private static string ManifestPath() =>
        Path.Combine(RepositoryRoot().FullName, "samples", "Re.Sample.Game", "module.json");

    private static string GoldenPath() =>
        Path.Combine(
            RepositoryRoot().FullName,
            "tests",
            "Re.Sample.Game.Tests",
            "Goldens",
            "sample-game.registration.json");

    private static DirectoryInfo RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "tests", "Re.Sample.Game.Tests")))
                return directory;
            directory = directory.Parent;
        }
        throw new InvalidOperationException(
            "Could not find the rook repository root above the test output directory.");
    }
}
