using System.IO.Compression;
using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

public sealed class ContentFomodPlannerTests
{
    [Fact]
    public async Task ARequiredGroupNeedsAChoiceAndConditionalFilesFollowTheSelectedFlag()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("mod.zip");
        CreateFomod(archive, """
            <config>
              <moduleName>Example FOMOD</moduleName>
              <installSteps>
                <installStep name="Main">
                  <optionalFileGroups>
                    <group name="Variant" type="SelectExactlyOne">
                      <plugins>
                        <plugin name="A">
                          <files><file source="A/a.esp" destination="a.esp" /></files>
                          <conditionFlags><flag>A</flag></conditionFlags>
                        </plugin>
                        <plugin name="B">
                          <files><file source="B/b.esp" destination="b.esp" /></files>
                        </plugin>
                      </plugins>
                    </group>
                  </optionalFileGroups>
                </installStep>
              </installSteps>
              <conditionalFileInstalls>
                <patterns>
                  <pattern>
                    <dependencies operator="And">
                      <flagDependency flag="A" value="true" />
                    </dependencies>
                    <files><file source="A/extra.esp" destination="extra.esp" /></files>
                  </pattern>
                </patterns>
              </conditionalFileInstalls>
            </config>
            """);

        var blocked = await ContentFomodPlanner.PlanAsync(
            archive, "1.0", new ContentInstallChoices());

        blocked.CanApply.Should().BeFalse();
        blocked.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentFomodErrorCodes.ChoiceRequired);

        var chosen = await ContentFomodPlanner.PlanAsync(
            archive,
            "1.0",
            new ContentInstallChoices(new Dictionary<string, string> { ["Variant"] = "A" }));

        chosen.CanApply.Should().BeTrue();
        chosen.SelectedPlugins.Should().ContainSingle()
            .Which.Name.Should().Be("A");
        chosen.Flags.Should().Contain("A");
        chosen.Files.Select(file => file.Destination)
            .Should().BeEquivalentTo(["a.esp", "extra.esp"]);
        chosen.Files.Should().NotContain(file => file.Destination == "b.esp");
    }

    [Fact]
    public async Task GameVersionAndFileDependenciesAreHonest()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("mod.zip");
        CreateFomod(archive, """
            <config>
              <moduleName>Conditions</moduleName>
              <installSteps>
                <installStep name="Main">
                  <optionalFileGroups>
                    <group name="All" type="SelectAll">
                      <plugins>
                        <plugin name="Base">
                          <files><file source="base.esp" destination="base.esp" /></files>
                        </plugin>
                      </plugins>
                    </group>
                  </optionalFileGroups>
                </installStep>
              </installSteps>
              <conditionalFileInstalls>
                <patterns>
                  <pattern>
                    <dependencies><gameDependency version="2.0" /></dependencies>
                    <files><file source="new.esp" destination="new.esp" /></files>
                  </pattern>
                  <pattern>
                    <dependencies><fileDependency file="missing.esp" /></dependencies>
                    <files><file source="never.esp" destination="never.esp" /></files>
                  </pattern>
                </patterns>
              </conditionalFileInstalls>
            </config>
            """);

        var old = await ContentFomodPlanner.PlanAsync(
            archive, "1.0", new ContentInstallChoices());
        old.Files.Should().ContainSingle().Which.Destination.Should().Be("base.esp");
        old.Warnings.Should().Contain(warning => warning.Contains("file dependency"));

        var current = await ContentFomodPlanner.PlanAsync(
            archive, "2.1", new ContentInstallChoices());
        current.Files.Select(file => file.Destination)
            .Should().BeEquivalentTo(["base.esp", "new.esp"]);
    }

    [Fact]
    public async Task MissingConfigIsATypedRefusal()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("mod.zip");
        CreateZip(archive, ("readme.txt", "nothing here"));

        var act = () => ContentFomodPlanner.PlanAsync(
            archive, null, new ContentInstallChoices());

        (await act.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentFomodErrorCodes.MissingConfig);
    }

    private static void CreateFomod(string path, string xml) =>
        CreateZip(path, ("fomod/ModuleConfig.xml", xml));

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
