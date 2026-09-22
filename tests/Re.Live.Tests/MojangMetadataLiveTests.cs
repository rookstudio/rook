using FluentAssertions;
using Re.Eco.Minecraft;
using ReLib.Meta.Abstractions;

namespace Re.Live.Tests;

/// <summary>Opt-in checks against Mojang's live metadata endpoint. Hermetic tests own malformed and
/// adversarial cases; this one detects a publisher contract that changed outside this repository.</summary>
public sealed class MojangMetadataLiveTests
{
    [Fact]
    [Trait("Category", "Live")]
    [Trait("Dependency", "Mojang")]
    public async Task Pinned1201StillMatchesMojangsPublishedContract()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var source = new MojangMetaSource(http);

        var component = await source.GetComponentAsync(
            WellKnownUids.Minecraft, "1.20.1", timeout.Token);

        component.Should().NotBeNull();
        component!.Version.Should().Be("1.20.1");
        component.ReleaseType.Should().Be("release");
        component.MainJarUrl.Should().Be(
            "https://piston-data.mojang.com/v1/objects/"
            + "0c3ec587af28e5a785c0b4a7b8a30f9a8f78f838/client.jar");
        component.MainJarSha1.Should().Be("0c3ec587af28e5a785c0b4a7b8a30f9a8f78f838");
        component.MainJarSize.Should().Be(23028853);
        component.AssetIndex.Should().NotBeNull();
        component.AssetIndex!.Id.Should().Be("5");
        component.AssetIndex.Sha1.Should().Be("78fe335ef048443d060bc53ace10bb0f41af7d50");
        component.AssetIndex.Size.Should().Be(413067);
        component.AssetIndex.TotalSize.Should().Be(650534850);
        component.JavaRequirement!.ComponentName.Should().Be("java-runtime-gamma");
        component.JavaRequirement.MajorVersions.Should().Equal([17]);
        component.Fragment!.MainClass.Should().Be("net.minecraft.client.main.Main");
        component.Fragment.GameArguments.Should().NotBeEmpty();
        component.Fragment.JvmArguments.Should().NotBeEmpty();
        component.Fragment.Libraries.Should().NotBeEmpty();
    }
}
