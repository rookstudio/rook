using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Sample.Managed;

namespace Re.Cli.Tests;

/// <summary>The trust ceiling (<see cref="PlatformTrust"/>). The target model's success sign is that
/// no ecosystem ever needs <see cref="TrustLevel.Trusted"/> (<c>docs/target-and-path.md</c> §3), and a
/// sign nothing executes is a hope; these are the executable form of it.</summary>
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

    /// <summary>The set is exact on purpose: an id that merely looks like the platform's is a
    /// third party. This is the test that turns red if the check ever becomes a prefix match — which
    /// is what it would become the day ids arrive from a manifest and the shortcut looks harmless.</summary>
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

    /// <summary>A ceiling that also lifts is a grant. Nothing in the platform verifies a signature
    /// yet, so an unsigned package staying unsigned is the whole of what this function can honestly
    /// promise.</summary>
    [Theory]
    [InlineData(TrustLevel.Unsigned)]
    [InlineData(TrustLevel.Signed)]
    public void TheCeilingNeverRaisesAClaim(TrustLevel claimed)
    {
        PlatformTrust.Clamp(ManagedProfilePlugin.Id, claimed).Should().Be(claimed);
        PlatformTrust.Clamp(ReCliPlugin.PluginId, claimed).Should().Be(claimed);
    }
}
