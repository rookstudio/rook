using FluentAssertions;
using Re.Steam;

namespace Re.Live.Tests;

/// <summary>Opt-in proof that the host's actual Steam roots and manifests parse through the
/// production discovery path. This intentionally fails, rather than skips, when Steam is absent:
/// a live contract that was not checked must not read as checked.</summary>
public sealed class SteamLiveTests
{
    [Fact]
    [Trait("Category", "Live")]
    [Trait("Dependency", "Steam")]
    public void DiscoversTheHostSteamClientAndNamesItsRoots()
    {
        OperatingSystem.IsLinux().Should().BeTrue("this smoke targets the Linux host");

        var report = SteamEnvironment.Describe();

        report.Root.Should().NotBeNull(
            $"Steam discovery must name a root; searched: {report.Detail}");
        report.Detail.Should().Contain(report.Root!);
        report.Libraries.Should().NotBeEmpty();
    }
}
