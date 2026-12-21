using System.IO.Compression;
using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

public sealed class ContentFomodInstallerTests
{
    [Fact]
    public async Task ApplyRequiresTheApprovedPlanHash()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("mod.zip");
        CreateFomod(archive, "alpha");
        var game = tree.PathOf("game");
        var installer = Installer(tree, game);
        var plan = await ContentFomodPlanner.PlanAsync(
            archive,
            "1.0",
            new ContentInstallChoices(new Dictionary<string, string> { ["Variant"] = "A" }));
        plan.CanApply.Should().BeTrue();

        var act = () => installer.ApplyAsync("main", plan, confirmed: true);

        (await act.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentInstallErrorCodes.PlanMismatch);
        Directory.Exists(game).Should().BeFalse();
    }

    [Fact]
    public async Task ReplacingTheArchiveAfterPlanningIsRefusedBeforeAnyWrite()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("mod.zip");
        CreateFomod(archive, "alpha");
        var game = tree.PathOf("game");
        var installer = Installer(tree, game);
        var plan = await ContentFomodPlanner.PlanAsync(
            archive,
            "1.0",
            new ContentInstallChoices(new Dictionary<string, string> { ["Variant"] = "A" }));
        CreateFomod(archive, "betamodified");

        var act = () => installer.ApplyAsync(
            "main",
            plan,
            confirmed: true,
            expectedPlanHash: plan.PlanHash);

        (await act.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentInstallErrorCodes.PlanMismatch);
        Directory.Exists(game).Should().BeFalse();
    }

    private static ContentFomodInstaller Installer(TempTree tree, string game) =>
        new(
            "eco:fomod",
            new ContentDeploymentEngine(
                tree.PathOf("state"),
                new ContentDeploymentLayout(
                    [new ContentRoot("game", game)], [], CaseInsensitive: false)),
            tree.PathOf("staging"));

    private static void CreateFomod(string path, string payload)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        Write(zip, "fomod/ModuleConfig.xml", """
            <config>
              <moduleName>Example</moduleName>
              <installSteps><installStep name="Main"><optionalFileGroups>
                <group name="Variant" type="SelectExactlyOne"><plugins>
                  <plugin name="A"><files>
                    <file source="files/a.esp" destination="mods/a.esp" />
                  </files></plugin>
                </plugins></group>
              </optionalFileGroups></installStep></installSteps>
            </config>
            """);
        Write(zip, "files/a.esp", payload);
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}
