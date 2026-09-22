using FluentAssertions;
using Re.Eco.Minecraft;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Live.Tests;

/// <summary>Opt-in proof of the live-vendor Java path the acceptance journey substitutes a canned
/// resolver for. The journey proves the platform's half — an archive fetched under a promise,
/// projected into a confined tree, launched — against a fixed runtime description; this reaches the
/// real vendor, so it detects a runtime manifest whose contract changed outside this repository. It
/// is the same seam production takes: resolve the instance's profile to learn the required Java, then
/// ask ReLib to describe a pure, verified runtime plan. Hermetic tests own the malformed and
/// adversarial cases; this one only asks whether the vendor still answers in the shape planning
/// expects, and whether every artifact it names carries the digest a promise is built from.</summary>
public sealed class ManagedJavaLiveTests
{
    [Fact]
    [Trait("Category", "Live")]
    [Trait("Dependency", "Mojang")]
    public async Task Pinned1201DescribesAVerifiedRuntimeFromTheLiveVendor()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cache = Path.Combine(Path.GetTempPath(), $"re-live-java-{Guid.NewGuid():N}");
        try
        {
            var engine = new MinecraftEngine(http, new MojangMetaSource(http), cache);
            var profile = await engine.ResolveAsync(
                [new MetaComponentRef { Uid = WellKnownUids.Minecraft, Version = "1.20.1" }],
                timeout.Token);

            // 1.20.1 declares java-runtime-gamma / major 17; the merged profile must carry it, or the
            // description below has nothing to resolve against.
            profile.JavaRequirement.Should().NotBeNull(
                "the pinned version's profile declares which Java it needs");
            profile.JavaRequirement!.MajorVersions.Should().Contain(17);

            using var client = engine.Create();
            var plan = await client.DescribeJavaAsync(profile, timeout.Token);

            plan.MajorVersion.Should().Be(17, "the vendor must answer the required major");
            plan.Provider.Should().NotBeNullOrWhiteSpace();
            plan.ExecutablePath.Should().NotBeNullOrWhiteSpace(
                "a runtime with no executable is not launchable, so planning refuses it");
            plan.Artifacts.Should().NotBeEmpty("a runtime is at least its own files");

            // Every artifact is a promise the store will verify against: an absolute vendor URL, a
            // positive size, and a hex digest of exactly the length its algorithm names. A runtime
            // that named a file without a digest would be installed on trust, which planning refuses.
            foreach (var artifact in plan.Artifacts)
            {
                artifact.Url.Should().StartWith("https://", "a vendor artifact is fetched over TLS");
                artifact.Size.Should().BePositive();
                artifact.RelativePath.Should().NotBeNullOrWhiteSpace();
                var expectedLength = artifact.DigestAlgorithm == JavaRuntimeDigestAlgorithm.Sha256
                    ? 64
                    : 40;
                artifact.Digest.Should().HaveLength(expectedLength)
                    .And.MatchRegex("^[0-9a-f]+$",
                        "a promise is a lowercase-hex digest, the currency the store verifies in");
            }

            // The executable is one of the plan's own artifacts, so a launch points the JVM at a file
            // the plan actually fetches rather than a path it hopes exists.
            plan.Artifacts.Select(artifact => artifact.RelativePath)
                .Should().Contain(plan.ExecutablePath,
                    "the executable a launch runs must be an artifact the plan materializes");
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, recursive: true);
        }
    }
}
