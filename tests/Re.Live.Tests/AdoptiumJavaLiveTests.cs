using FluentAssertions;
using Re.Eco.Minecraft.Java;
using ReLib;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Live.Tests;

/// <summary>Opt-in proof of the second live Java vendor. The Mojang live case proves the default
/// chain's first source still answers; this one reaches Adoptium directly, the fallback a version
/// Mojang does not vend would land on, so it detects an Adoptium v3 contract that drifted outside
/// this repository. It drives ReLib's real Adoptium source — the same one the default chain wires —
/// then feeds its description through this ecosystem's own planner, proving the live plan both
/// carries a verifiable promise for every artifact and translates into a confined, content-addressed
/// generation rather than merely parsing. Hermetic tests own the malformed and adversarial cases;
/// this one only asks whether the vendor still answers in the shape planning expects.</summary>
public sealed class AdoptiumJavaLiveTests
{
    [Fact]
    [Trait("Category", "Live")]
    [Trait("Dependency", "Adoptium")]
    public async Task Temurin21DescribesAVerifiedArchiveTheEcosystemCanPlan()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var requirement = new JavaRequirement { MajorVersions = [21] };

        var plan = await JavaRuntimeSources.Adoptium(http).DescribeAsync(requirement, timeout.Token);

        plan.Should().NotBeNull(
            "Adoptium vends a current LTS Temurin for this platform, so a describe must resolve one");
        plan!.Provider.Should().Be("adoptium");
        plan.MajorVersion.Should().Be(21, "the vendor must answer the required major");
        plan.ExecutablePath.Should().NotBeNullOrWhiteSpace(
            "a runtime with no executable is not launchable, so planning refuses it");

        // Adoptium ships one archive whose leading component the projection strips; the executable is
        // a path inside that tree rather than an artifact named on its own, so it is not asserted to
        // be one of the artifacts (unlike Mojang's per-file runtime).
        plan.Recipe.Kind.Should().BeOneOf(
            JavaRuntimeTreeRecipeKind.TarGzip, JavaRuntimeTreeRecipeKind.Zip);
        plan.Recipe.StripLeadingPathComponents.Should().Be(1);
        var archive = plan.Artifacts.Should().ContainSingle(
            "an Adoptium runtime is delivered as a single archive").Subject;
        archive.Url.Should().StartWith("https://", "a vendor artifact is fetched over TLS");
        archive.Size.Should().BePositive();
        archive.DigestAlgorithm.Should().Be(JavaRuntimeDigestAlgorithm.Sha256,
            "Adoptium publishes a SHA-256 beside each package");
        archive.Digest.Should().HaveLength(64)
            .And.MatchRegex("^[0-9a-f]+$",
                "a promise is a lowercase-hex digest, the currency the store verifies in");

        // The live plan must survive this ecosystem's own translation: the planner turns the vendor's
        // description into a confined, content-addressed generation, so a shape it cannot admit fails
        // here rather than at install time on a player's machine.
        var translated = ManagedJavaPlanner.Translate(
            "eco.minecraft/instance/live-adoptium", requirement, plan);

        translated.Provider.Should().Be("adoptium");
        translated.MajorVersion.Should().Be(21);
        translated.Generation.Should().NotBeNullOrWhiteSpace();
        translated.Steps.Should().HaveCount(2, "one bounded fetch of the archive, then its projection");
        translated.ExecutableTarget.Should().StartWith(translated.GenerationTarget + "/");
        translated.Sources.Should().OnlyContain(source => source.Prefix.StartsWith("https://"));
    }
}
