using System.Text.Json;
using FluentAssertions;
using Re.Application.Doctor;
using Re.Module.Sdk;
using Re.Module.Sharing;
using Re.Module.Testing;

namespace Re.Sharing.Tests;

/// <summary>The Sharing module is the first frozen parity fixture for the attribute-driven
/// registration slice: its complete registration graph is captured through the real host and CLI
/// surface and compared against a committed golden. No registration path is changed here.</summary>
public sealed class SharingRegistrationOracleTests
{
    [Fact]
    public async Task SharingRegistrationMatchesGolden()
    {
        var snapshot = await CaptureAsync();

        snapshot.ModuleIds.Should().Equal("sharing");
        snapshot.SchemaVersion.Should().Be(ModuleRegistrationOracle.SchemaVersion);

        var goldenPath = GoldenPath();

        File.Exists(goldenPath).Should().BeTrue(
            $"the Sharing registration golden is missing at {goldenPath}; regenerate it deliberately");
        snapshot.CanonicalJson.Should().Be(File.ReadAllText(goldenPath));
    }

    [Fact]
    public async Task SharingCaptureIsDeterministicAndCommandsAreComplete()
    {
        var first = await CaptureAsync();
        var second = await CaptureAsync();

        second.CanonicalJson.Should().Be(first.CanonicalJson);

        using var document = JsonDocument.Parse(first.CanonicalJson);
        var module = document.RootElement.GetProperty("modules")[0];
        module.GetProperty("id").GetString().Should().Be("sharing");
        var plugin = module.GetProperty("plugins")[0];
        plugin.GetProperty("id").GetString().Should().Be("re.product.sharing");
        plugin.GetProperty("commands").GetArrayLength().Should().Be(14);
        plugin.GetProperty("exports").GetArrayLength().Should().Be(1);

        var cliCommands = document.RootElement.GetProperty("cliSurface").GetProperty("commands");
        cliCommands.GetArrayLength().Should().Be(14);
        cliCommands.EnumerateArray().Select(command => command.GetProperty("route").GetString())
            .Should().Contain("re.product.share.list", "re.product.share.import");

        first.CanonicalJson.Should().NotContain(Path.GetTempPath());
        first.CanonicalJson.Should().NotContain("re-module-testing");
        first.CanonicalJson.Should().NotContain("test-generation");
    }

    [Fact]
    public async Task SharingCaptureDetectsADeliberateRegistrationChange()
    {
        var baseline = await CaptureAsync();
        var changed = await ModuleRegistrationOracle.CaptureAsync(
            new ChangedSharingModule(),
            new ModuleTestHostOptions { ManifestPath = ManifestPath() });

        changed.CanonicalJson.Should().NotBe(baseline.CanonicalJson);

        using var document = JsonDocument.Parse(changed.CanonicalJson);
        var probes = document.RootElement.GetProperty("modules")[0].GetProperty("doctorProbes");
        probes.GetArrayLength().Should().Be(1);
        probes[0].GetProperty("id").GetString().Should().Be("sharing.extra-probe");
    }

    private static async Task<ModuleRegistrationSnapshot> CaptureAsync() =>
        await ModuleRegistrationOracle.CaptureAsync(
            new SharingModule(),
            new ModuleTestHostOptions { ManifestPath = ManifestPath() });

    private static string ManifestPath() =>
        Path.Combine(
            RepositoryRoot().FullName,
            "modules",
            "Re.Module.Sharing",
            "module.json");

    private static string GoldenPath() =>
        Path.Combine(
            RepositoryRoot().FullName,
            "tests",
            "Re.Sharing.Tests",
            "Goldens",
            "sharing.registration.json");

    private static DirectoryInfo RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "tests", "Re.Sharing.Tests")))
                return directory;
            directory = directory.Parent;
        }
        throw new InvalidOperationException(
            "Could not find the rook repository root above the test output directory.");
    }

    private sealed class ChangedSharingModule : ILauncherModule
    {
        public string Id => "sharing";

        public IReadOnlyList<ModuleCommandGroup> Groups =>
            new SharingModule().Groups;

        public void Configure(IModuleConfiguration builder)
        {
            new SharingModule().Configure(builder);
            builder.AddDoctorProbe(new ExtraProbe());
        }
    }

    private sealed class ExtraProbe : IDoctorProbe
    {
        public string Id => "sharing.extra-probe";

        public DoctorArea Area => DoctorArea.Ecosystem;

        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DoctorFinding>>([]);
    }
}
