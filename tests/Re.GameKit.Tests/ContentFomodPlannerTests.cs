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

        var unresolved = await ContentFomodPlanner.PlanAsync(
            archive, "1.0", new ContentInstallChoices());
        unresolved.Files.Should().ContainSingle().Which.Destination.Should().Be("base.esp");
        unresolved.Warnings.Should().Contain(warning =>
            warning.Contains("installed-file inventory"));

        var present = await ContentFomodPlanner.PlanAsync(
            archive,
            "1.0",
            new ContentInstallChoices(),
            new InstalledFileInventory(["missing.esp"]));
        present.Files.Select(file => file.Destination)
            .Should().BeEquivalentTo(["base.esp", "never.esp"]);
        present.Warnings.Should().NotContain(warning =>
            warning.Contains("file dependency"));

        var absent = await ContentFomodPlanner.PlanAsync(
            archive,
            "1.0",
            new ContentInstallChoices(),
            new InstalledFileInventory([]));
        absent.Files.Should().ContainSingle().Which.Destination.Should().Be("base.esp");
        absent.Warnings.Should().NotContain(warning =>
            warning.Contains("file dependency"));

        var current = await ContentFomodPlanner.PlanAsync(
            archive, "2.1", new ContentInstallChoices());
        current.Files.Select(file => file.Destination)
            .Should().BeEquivalentTo(["base.esp", "new.esp"]);
    }

    [Fact]
    public void FileDependencyStatesFollowTheObservedInventory()
    {
        var bytes = ZipBytes(
            ("fomod/ModuleConfig.xml", """
                <config>
                  <moduleName>File states</moduleName>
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
                        <dependencies><fileDependency file="active.esp" /></dependencies>
                        <files><file source="active.esp" destination="from-active.esp" /></files>
                      </pattern>
                      <pattern>
                        <dependencies><fileDependency file="inactive.esp" state="Inactive" /></dependencies>
                        <files><file source="inactive.esp" destination="from-inactive.esp" /></files>
                      </pattern>
                      <pattern>
                        <dependencies><fileDependency file="inactive.esp" state="Missing" /></dependencies>
                        <files><file source="not-missing.esp" destination="not-missing.esp" /></files>
                      </pattern>
                      <pattern>
                        <dependencies><fileDependency file="absent.esp" state="Missing" /></dependencies>
                        <files><file source="missing.esp" destination="from-missing.esp" /></files>
                      </pattern>
                    </patterns>
                  </conditionalFileInstalls>
                </config>
                """));

        var inventory = new InstalledFileInventory(["active.esp"], ["inactive.esp"]);
        var plan = ContentFomodPlanner.Plan(
            bytes, "1.0", new ContentInstallChoices(), inventory);

        plan.Files.Select(file => file.Destination).Should().BeEquivalentTo(
            ["base.esp", "from-active.esp", "from-inactive.esp", "from-missing.esp"]);
        plan.Warnings.Should().BeEmpty();

        var unresolved = ContentFomodPlanner.Plan(bytes, "1.0", new ContentInstallChoices());
        unresolved.Files.Should().ContainSingle().Which.Destination.Should().Be("base.esp");
        unresolved.Warnings.Should().Contain(warning =>
            warning.Contains("installed-file inventory"));
    }

    [Fact]
    public void AnIncompleteInventoryLeavesFileDependenciesExplicitlyUnresolved()
    {
        var bytes = ZipBytes(
            ("fomod/ModuleConfig.xml", """
                <config>
                  <moduleName>Incomplete</moduleName>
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
                        <dependencies><fileDependency file="unobserved.esp" /></dependencies>
                        <files><file source="extra.esp" destination="extra.esp" /></files>
                      </pattern>
                    </patterns>
                  </conditionalFileInstalls>
                </config>
                """));

        var plan = ContentFomodPlanner.Plan(
            bytes, "1.0", new ContentInstallChoices(), new UnknownInventory());

        plan.Files.Should().ContainSingle().Which.Destination.Should().Be("base.esp");
        plan.Warnings.Should().Contain(warning =>
            warning.Contains("cannot be resolved"));
    }

    [Fact]
    public async Task InMemoryAndFilePlanningAgreeWithTheSameFileInventory()
    {
        var bytes = ZipBytes(
            ("fomod/ModuleConfig.xml", """
                <config>
                  <moduleName>Inventory</moduleName>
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
                        <dependencies><fileDependency file="installed.esp" /></dependencies>
                        <files><file source="extra.esp" destination="extra.esp" /></files>
                      </pattern>
                    </patterns>
                  </conditionalFileInstalls>
                </config>
                """));
        var inventory = new InstalledFileInventory(["installed.esp"]);
        var inMemory = ContentFomodPlanner.Plan(
            bytes, "1.0", new ContentInstallChoices(), inventory);
        using var tree = new TempTree();
        var archive = tree.PathOf("inventory.zip");
        File.WriteAllBytes(archive, bytes);

        var fromFile = await ContentFomodPlanner.PlanAsync(
            archive, "1.0", new ContentInstallChoices(), inventory);

        inMemory.Files.Select(file => file.Destination)
            .Should().BeEquivalentTo(["base.esp", "extra.esp"]);
        fromFile.PlanHash.Should().Be(inMemory.PlanHash);
        fromFile.Files.Should().Equal(inMemory.Files);
    }

    [Fact]
    public void AnInMemoryPlanListsEveryChoiceGroupAndMatchesTheFilePlan()
    {
        var bytes = ZipBytes(
            ("fomod/ModuleConfig.xml", """
                <config>
                  <moduleName>In memory</moduleName>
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
                        <dependencies><flagDependency flag="A" value="true" /></dependencies>
                        <files><file source="A/extra.esp" destination="extra.esp" /></files>
                      </pattern>
                    </patterns>
                  </conditionalFileInstalls>
                </config>
                """),
            ("A/a.esp", "a"),
            ("B/b.esp", "b"),
            ("A/extra.esp", "extra"));

        var blocked = ContentFomodPlanner.Plan(
            bytes, "1.0", new ContentInstallChoices());

        blocked.CanApply.Should().BeFalse();
        var group = blocked.ChoiceGroups.Should().ContainSingle().Which;
        group.Id.Should().Be("Variant");
        group.Label.Should().Be("Variant");
        group.Multiple.Should().BeFalse();
        group.Options.Select(option => option.Id).Should().Equal("A", "B");

        var choices = new ContentInstallChoices(
            new Dictionary<string, string> { ["Variant"] = "A" });
        var chosen = ContentFomodPlanner.Plan(bytes, "1.0", choices);
        chosen.CanApply.Should().BeTrue();
        chosen.ChoiceGroups.Should().ContainSingle();
        chosen.Files.Select(file => file.Destination)
            .Should().BeEquivalentTo(["a.esp", "extra.esp"]);

        using var tree = new TempTree();
        var archive = tree.PathOf("memory.zip");
        File.WriteAllBytes(archive, bytes);
        var fromFile = ContentFomodPlanner.PlanAsync(archive, "1.0", choices)
            .GetAwaiter().GetResult();
        fromFile.PlanHash.Should().Be(chosen.PlanHash);
        fromFile.Files.Should().Equal(chosen.Files);
    }

    [Fact]
    public void ThePositionalPlanConstructorKeepsChoiceGroupsEmpty()
    {
        var plan = new ContentFomodPlan(
            "Module",
            "archive.zip",
            "sha",
            "plan",
            true,
            [],
            [],
            [],
            [],
            [],
            new Dictionary<string, string>());

        plan.ChoiceGroups.Should().BeEmpty();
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

    private static void CreateZip(string path, params (string Name, string Content)[] entries) =>
        File.WriteAllBytes(path, ZipBytes(entries));

    private static byte[] ZipBytes(params (string Name, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(content);
            }
        }
        return buffer.ToArray();
    }

    private sealed class UnknownInventory : IInstalledFileInventory
    {
        public InstalledFileState State(string relativePath) => InstalledFileState.Unknown;
    }
}
