using Re.Host;
using Re.LauncherHost;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Sample.Managed;

namespace Re.Cli.Tests;

/// <summary>The trust ceiling: no ecosystem may ever need <see cref="TrustLevel.Trusted"/> (docs/app-invariants.md).</summary>
public class PlatformTrustTests
{
    [Fact]
    public void ThePlatformsOwnPluginsKeepTheTierTheyClaim()
    {
        foreach (var id in new[] { PlatformVocabularyPlugin.PluginId, ReCliPlugin.PluginId })
        {
            PlatformTrust.IsPlatformOwned(id).Should().BeTrue();
            PlatformTrust.Clamp(id, TrustLevel.Trusted).Should().Be(TrustLevel.Trusted);
        }
    }

    [Fact]
    public void AnEcosystemAskingForTrustedGetsSigned() =>
        PlatformTrust.Clamp(ManagedProfilePlugin.Id, TrustLevel.Trusted)
            .Should().Be(TrustLevel.Signed, "an ecosystem must never need the first-party tier");

    /// <summary>The set is exact, not a prefix match; this turns red the day it becomes one.</summary>
    [Theory]
    [InlineData("re.cli.evil")]
    [InlineData("re.vocab2")]
    [InlineData("re.")]
    [InlineData("RE.CLI")]
    public void AnIdThatMerelyResemblesThePlatformsIsStillAThirdParty(string lookalike)
    {
        var id = new PluginId(lookalike);

        PlatformTrust.IsPlatformOwned(id).Should().BeFalse();
        PlatformTrust.Clamp(id, TrustLevel.Trusted).Should().Be(TrustLevel.Signed);
    }

    /// <summary>The ceiling never raises a claim; nothing verifies signatures yet.</summary>
    [Theory]
    [InlineData(TrustLevel.Unsigned)]
    [InlineData(TrustLevel.Signed)]
    public void TheCeilingNeverRaisesAClaim(TrustLevel claimed)
    {
        PlatformTrust.Clamp(ManagedProfilePlugin.Id, claimed).Should().Be(claimed);
        PlatformTrust.Clamp(ReCliPlugin.PluginId, claimed).Should().Be(claimed);
    }
}
