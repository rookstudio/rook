using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class PackDesiredStatePlannerTests
{
    [Fact]
    public void ImportBuildsDeterministicPendingGeneration()
    {
        var pack = Pack(downloads:
        [
            Download("mods/b.jar", "b"),
            Download("mods/a.jar", "a"),
        ]);

        var first = PackDesiredStatePlanner.PlanImport(pack);
        var second = PackDesiredStatePlanner.PlanImport(pack);

        first.State.Revision.Should().Be(1);
        first.State.ActiveGeneration.Should().BeNull();
        first.Recipe.Downloads.Select(item => item.Target)
            .Should().Equal("mods/a.jar", "mods/b.jar");
        second.Recipe.Generation.Should().Be(first.Recipe.Generation);
        first.State.Provenance.Digest.Should().Be("sha256:" + first.Recipe.Generation);
    }

    [Theory]
    [InlineData("../escape.jar")]
    [InlineData("/absolute.jar")]
    [InlineData("mods\\escape.jar")]
    [InlineData("mods//empty.jar")]
    public void ImportRefusesUnconfinedTargets(string target)
    {
        var act = () => PackDesiredStatePlanner.PlanImport(
            Pack(downloads: [Download(target, "file")]));

        act.Should().Throw<PackResolutionException>().WithMessage("*not confined*");
    }

    [Fact]
    public void ImportRefusesCaseCollidingDownloadAndOverride()
    {
        var pack = Pack(
            downloads: [Download("mods/Same.jar", "download")],
            overrides: [Override("overrides/same.jar", "mods/same.jar")]);

        var act = () => PackDesiredStatePlanner.PlanImport(pack);

        act.Should().Throw<PackResolutionException>().WithMessage("*collision*");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(12, false)]
    public void ImportRefusesMissingPublisherBounds(long size, bool includeHash)
    {
        var hashes = includeHash ? Hash("a") : new Dictionary<string, string>();
        var download = Download("mods/a.jar", "a") with { ExactSize = size, Hashes = hashes };

        var act = () => PackDesiredStatePlanner.PlanImport(Pack(downloads: [download]));

        act.Should().Throw<PackResolutionException>();
    }

    [Fact]
    public void UserOwnedOverrideRequiresSeparateConsent()
    {
        var pack = Pack(overrides: [Override("overrides/config/a.json", "config/a.json")]);

        var act = () => PackDesiredStatePlanner.PlanImport(pack);

        act.Should().Throw<PackResolutionException>().WithMessage("*user-owned*consent*");
        var allowed = PackDesiredStatePlanner.PlanImport(
            pack, options: new PackImportOptions(AllowUserOwnedOverrides: true));
        allowed.Recipe.Overrides.Single().Custody.Should().Be(PackOverrideCustody.UserOwned);
    }

    [Fact]
    public void ExistingOverrideRequiresReplaceConsent()
    {
        var pack = Pack(overrides:
            [Override("overrides/options.txt", "options.txt") with { ExistingTarget = true }]);

        var act = () => PackDesiredStatePlanner.PlanImport(pack);

        act.Should().Throw<PackResolutionException>().WithMessage("*replacement consent*");
        var allowed = PackDesiredStatePlanner.PlanImport(
            pack, options: new PackImportOptions(ReplaceExisting: true));
        allowed.Recipe.Overrides.Single().ReplaceExisting.Should().BeTrue();
    }

    [Fact]
    public async Task ExportIsDeterministicAndContainsNoPrivateProductState()
    {
        var pending = PackDesiredStatePlanner.PlanImport(Pack(
            downloads: [Download("mods/a.jar", "a")]));

        var first = PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance);
        var second = PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance);
        var index = await EntryAsync(first, "modrinth.index.json");

        first.Should().Equal(second, "the same desired state exports the same bytes, always");
        index.ToLowerInvariant().Should().NotContain("account");
        index.ToLowerInvariant().Should().NotContain("secret");
        index.ToLowerInvariant().Should().NotContain("credential");
        index.Should().NotContain("/home/");
        index.Should().NotContain("ActiveGeneration");
    }

    [Fact]
    public async Task ExportedPackIsAnMrpackItsOwnInspectorPlansBackToTheSameGeneration()
    {
        var pending = PackDesiredStatePlanner.PlanImport(Pack(
            downloads: [Download("mods/b.jar", "b"), Download("mods/a.jar", "a")]));

        var exported = PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance);
        var pack = await MrpackArchive.InspectAsync(new MemoryStream(exported));

        // An export that its own inspector cannot read is not the format it claims to be; this is
        // the whole reason a `.mrpack` export writes an archive and an index rather than a summary.
        pack.Conflicts.Should().BeEmpty();
        pack.Format.Should().Be("mrpack");
        pack.Name.Should().Be("Test Pack");
        pack.Version.Should().Be("1.0.0");
        pack.ComponentRoots.Should().BeEquivalentTo(pending.Recipe.ComponentRoots);
        pack.Downloads.Select(item => item.Target).Should().Equal("mods/a.jar", "mods/b.jar");
        pack.Downloads.Select(item => item.ExactSize).Should().Equal(12L, 12L);
        pack.Downloads[0].Mirrors.Should().Equal(
            new Uri("https://cdn.modrinth.com/data/a.jar"));
        pack.Downloads[0].Hashes["sha512"].Should().Be(new string('a', 128));

        // The round trip is the claim: what was exported describes the same desired state, so
        // importing it again resolves the very generation the export came from.
        var replanned = PackDesiredStatePlanner.PlanImport(pack);
        replanned.Recipe.Generation.Should().Be(pending.Recipe.Generation);
    }

    [Fact]
    public void ExportRefusesAGenerationWhoseOverrideBytesItDoesNotHold()
    {
        var pending = PackDesiredStatePlanner.PlanImport(
            Pack(overrides: [Override("overrides/icon.png", "icon.png")]),
            options: new PackImportOptions(AllowUserOwnedOverrides: true));

        var act = () => PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance);

        act.Should().Throw<PackResolutionException>()
            .WithMessage("*override*silently drop*");
    }

    private static async Task<string> EntryAsync(byte[] mrpack, string name)
    {
        using var archive = new System.IO.Compression.ZipArchive(
            new MemoryStream(mrpack), System.IO.Compression.ZipArchiveMode.Read);
        var entry = archive.GetEntry(name)
            ?? throw new InvalidOperationException($"the exported pack has no '{name}'");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static InspectedPack Pack(
        IReadOnlyList<PackDownload>? downloads = null,
        IReadOnlyList<PackOverride>? overrides = null) => new(
            "mrpack", "Test Pack", "1.0.0", "test-pack",
            [new("net.minecraft", "1.20.1"), new("net.fabricmc.fabric-loader", "0.15.0")],
            downloads ?? [], overrides ?? [], []);

    private static PackDownload Download(string target, string seed) => new(
        target,
        [new Uri($"https://cdn.modrinth.com/data/{seed}.jar")],
        Hash(seed),
        12,
        "project-" + seed,
        "version-" + seed);

    private static PackOverride Override(string entry, string target) => new(
        entry, target, Hash("f"), 7);

    private static IReadOnlyDictionary<string, string> Hash(string seed) =>
        new Dictionary<string, string> { ["sha512"] = new(seed[0], 128) };
}
