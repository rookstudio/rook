using System.IO.Compression;
using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

public sealed class ContentArchiveInstallerTests
{
    [Fact]
    public async Task ManualMappingPlansAndAppliesThroughTheDeploymentEngine()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.zip");
        CreateZip(archive, ("Data/a.txt", "alpha"), ("Data/nested/b.txt", "beta"));
        var game = tree.PathOf("game");
        var engine = new ContentDeploymentEngine(
            tree.PathOf("state/deployment"),
            new ContentDeploymentLayout(
                [new ContentRoot("game", game)],
                [],
                CaseInsensitive: false,
                ContentDeploymentMethods.Copy));
        var installer = new ContentArchiveInstaller(
            "eco:archive", engine, tree.PathOf("staging"));

        var plan = await installer.PlanAsync(
            "main",
            archive,
            [new ContentArchiveMapping("Data", "mods", "game")],
            new ContentInstallChoices());

        plan.CanApply.Should().BeTrue();
        plan.Files.Should().HaveCount(2);
        plan.Files.Select(file => file.Target.RelativePath)
            .Should().Equal("mods/a.txt", "mods/nested/b.txt");

        var result = await installer.ApplyAsync(new ContentArchiveInstallRequest(
            "eco:archive",
            "main",
            archive,
            [new ContentArchiveMapping("Data", "mods", "game")],
            new ContentInstallChoices(),
            Confirmed: true,
            ExpectedPlanHash: plan.PlanHash));

        result.Installed.Should().Be(2);
        result.Deployment.Should().NotBeNull();
        (await File.ReadAllTextAsync(Path.Combine(game, "mods/a.txt"))).Should().Be("alpha");
        (await File.ReadAllTextAsync(Path.Combine(game, "mods/nested/b.txt"))).Should().Be("beta");
        (await engine.InspectAsync("main")).Files.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("/tmp/state")]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData(".")]
    [InlineData(" ")]
    public async Task AnUnsafeInstanceIdIsRefusedBeforeItBecomesAStateDirectory(string instance)
    {
        using var tree = new TempTree();
        var installer = new ContentArchiveInstaller(
            "eco:archive",
            new ContentDeploymentEngine(
                tree.PathOf("state"),
                new ContentDeploymentLayout(
                    [new ContentRoot("game", tree.PathOf("game"))], [], CaseInsensitive: false)),
            tree.PathOf("staging"));

        var act = () => installer.PlanAsync(
            instance,
            tree.PathOf("missing.zip"),
            [new ContentArchiveMapping(string.Empty, string.Empty, "game")],
            new ContentInstallChoices());

        (await act.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentInstallErrorCodes.PathEscape);
    }

    [Fact]
    public async Task ARequiredChoiceBlocksThePlanAndAnExplicitChoiceAllowsIt()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.zip");
        CreateZip(archive, ("Data/a.txt", "alpha"));
        var game = tree.PathOf("game");
        var installer = new ContentArchiveInstaller(
            "eco:archive",
            new ContentDeploymentEngine(
                tree.PathOf("state"),
                new ContentDeploymentLayout(
                    [new ContentRoot("game", game)], [], CaseInsensitive: false)),
            tree.PathOf("staging"));
        var mapping = new ContentArchiveMapping(
            "Data", string.Empty, "game", ChoiceKey: "variant", ChoiceValue: "a");

        var blocked = await installer.PlanAsync(
            "main", archive, [mapping], new ContentInstallChoices());

        blocked.CanApply.Should().BeFalse();
        blocked.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentInstallErrorCodes.ChoiceRequired);

        var ready = await installer.PlanAsync(
            "main",
            archive,
            [mapping],
            new ContentInstallChoices(new Dictionary<string, string> { ["variant"] = "a" }));

        ready.CanApply.Should().BeTrue();
        ready.Choices["variant"].Should().Be("a");
    }

    [Fact]
    public async Task SevenZipInstallsThroughTheSameEngine()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.7z");
        await File.WriteAllBytesAsync(archive, Convert.FromBase64String(
            "N3q8ryccAAQxllSNcQAAAAAAAAAgAAAAAAAAAD15xhYBAAhhbHBoYWJldGEAAACBMweuD86xsaEJKq7TqoUmKBP7lbRiE/l82CHq649EKsW+CIBUYI0NAWNbBQBiSo7r5yJLLfsD9FQr1mHYWe0H2jdwr+51OYxDPdp7T1H3wf/XWx+iGDtPIFFDZvOWsQAAABcGDQEJZAAHCwEAASMDAQEFXQAQAAAMdgoBeHG1ZgAA"));
        var game = tree.PathOf("game");
        var engine = new ContentDeploymentEngine(
            tree.PathOf("state"),
            new ContentDeploymentLayout(
                [new ContentRoot("game", game)], [], CaseInsensitive: false));
        var installer = new ContentArchiveInstaller(
            "eco:archive", engine, tree.PathOf("staging"));

        var plan = await installer.PlanAsync(
            "main", archive, [new ContentArchiveMapping(string.Empty, string.Empty, "game")],
            new ContentInstallChoices());

        plan.CanApply.Should().BeTrue();
        plan.Files.Select(file => file.Target.RelativePath)
            .Should().BeEquivalentTo(["a.txt", "sub/b.txt"]);
        var result = await installer.ApplyAsync(new ContentArchiveInstallRequest(
            "eco:archive", "main", archive,
            [new ContentArchiveMapping(string.Empty, string.Empty, "game")],
            new ContentInstallChoices(),
            Confirmed: true,
            ExpectedPlanHash: plan.PlanHash));
        result.Installed.Should().Be(2);
        (await File.ReadAllTextAsync(Path.Combine(game, "a.txt"))).Should().Be("alpha");
    }

    [Fact]
    public async Task ApplyWithoutAPlanHashIsRefusedBeforeWriting()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.zip");
        CreateZip(archive, ("Data/a.txt", "alpha"));
        var game = tree.PathOf("game");
        var installer = new ContentArchiveInstaller(
            "eco:archive",
            new ContentDeploymentEngine(
                tree.PathOf("state"),
                new ContentDeploymentLayout(
                    [new ContentRoot("game", game)], [], CaseInsensitive: false)),
            tree.PathOf("staging"));

        var act = () => installer.ApplyAsync(new ContentArchiveInstallRequest(
            "eco:archive",
            "main",
            archive,
            [new ContentArchiveMapping("Data", "mods", "game")],
            new ContentInstallChoices(),
            Confirmed: true));

        (await act.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentInstallErrorCodes.PlanMismatch);
        Directory.Exists(game).Should().BeFalse();
    }

    private static void CreateZip(string path, params (string Name, string Content)[] entries)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }
}
