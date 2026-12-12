using System.IO.Compression;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Cli.App;
using Re.GameKit;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class ContentArchiveCommandTests
{
    [Fact]
    public async Task PlansAndAppliesAMappedArchive()
    {
        var directory = Directory.CreateTempSubdirectory("rl-archive-cli-");
        try
        {
            var archive = Path.Combine(directory.FullName, "mod.zip");
            CreateZip(archive, ("Data/a.txt", "alpha"));
            var root = Path.Combine(directory.FullName, "game");
            var operations = new ContentArchiveOperations(Paths(directory.FullName));

            var planned = await operations.ExecuteAsync(
                "content.archive.plan",
                new ContentArchivePlanInput(archive, root, Instance: "main", Map: "Data=mods"),
                new NoContext(),
                CancellationToken.None);
            planned.Succeeded.Should().BeTrue(planned.Error?.Message);
            var plan = planned.Payload.Should().BeOfType<ContentArchiveInstallPlan>().Subject;
            plan.CanApply.Should().BeTrue();
            plan.Files.Should().ContainSingle()
                .Which.Target.RelativePath.Should().Be("mods/a.txt");

            var applied = await operations.ExecuteAsync(
                "content.archive.apply",
                new ContentArchiveApplyInput(
                    archive, root, Instance: "main", Map: "Data=mods",
                    PlanHash: plan.PlanHash, Yes: true),
                new NoContext(),
                CancellationToken.None);

            applied.Succeeded.Should().BeTrue(applied.Error?.Message);
            applied.Payload.Should().BeOfType<ContentDeploymentResult>()
                .Which.Linked.Should().Be(1);
            (await File.ReadAllTextAsync(Path.Combine(root, "mods/a.txt"))).Should().Be("alpha");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task FomodPlansAHeadlessChoice()
    {
        var directory = Directory.CreateTempSubdirectory("rl-fomod-cli-");
        try
        {
            var archive = Path.Combine(directory.FullName, "mod.zip");
            CreateZip(
                archive,
                ("fomod/ModuleConfig.xml", """
                    <config>
                      <moduleName>Example</moduleName>
                      <installSteps><installStep name="Main"><optionalFileGroups>
                        <group name="Variant" type="SelectExactlyOne"><plugins>
                          <plugin name="A"><files>
                            <file source="a.esp" destination="a.esp" />
                          </files></plugin>
                        </plugins></group>
                      </optionalFileGroups></installStep></installSteps>
                    </config>
                    """));
            var operations = new ContentArchiveOperations(Paths(directory.FullName));

            var result = await operations.ExecuteAsync(
                "content.archive.fomod",
                new ContentFomodPlanInput(archive, Choice: "Variant=A"),
                new NoContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            var plan = result.Payload.Should().BeOfType<ContentFomodPlan>().Subject;
            plan.CanApply.Should().BeTrue();
            plan.Files.Should().ContainSingle()
                .Which.Destination.Should().Be("a.esp");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task FomodApplyMaterializesTheSelectedSource()
    {
        var directory = Directory.CreateTempSubdirectory("rl-fomod-apply-");
        try
        {
            var archive = Path.Combine(directory.FullName, "mod.zip");
            CreateZip(
                archive,
                ("fomod/ModuleConfig.xml", """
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
                    """),
                ("files/a.esp", "alpha"));
            var root = Path.Combine(directory.FullName, "game");
            var operations = new ContentArchiveOperations(Paths(directory.FullName));
            var planned = await operations.ExecuteAsync(
                "content.archive.fomod",
                new ContentFomodPlanInput(archive, Choice: "Variant=A"),
                new NoContext(),
                CancellationToken.None);
            var plan = planned.Payload.Should().BeOfType<ContentFomodPlan>().Subject;

            var applied = await operations.ExecuteAsync(
                "content.archive.fomod-apply",
                new ContentFomodApplyInput(
                    archive,
                    root,
                    Instance: "main",
                    Choice: "Variant=A",
                    PlanHash: plan.PlanHash,
                    Yes: true),
                new NoContext(),
                CancellationToken.None);

            applied.Succeeded.Should().BeTrue(applied.Error?.Message);
            applied.Payload.Should().BeOfType<ContentDeploymentResult>()
                .Which.Linked.Should().Be(1);
            (await File.ReadAllTextAsync(Path.Combine(root, "mods/a.esp"))).Should().Be("alpha");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ApplyWithoutYesIsRefusedBeforeExtracting()
    {
        var directory = Directory.CreateTempSubdirectory("rl-archive-cli-");
        try
        {
            var operations = new ContentArchiveOperations(Paths(directory.FullName));
            var result = await operations.ExecuteAsync(
                "content.archive.apply",
                new ContentArchiveApplyInput(
                    Path.Combine(directory.FullName, "missing.zip"),
                    Path.Combine(directory.FullName, "game")),
                new NoContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Should().Be(ContentInstallErrorCodes.ConsentRequired);
            Directory.Exists(Path.Combine(directory.FullName, "game")).Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static ProductPaths Paths(string root) => new(
        Path.Combine(root, "data"),
        Path.Combine(root, "config"),
        Path.Combine(root, "cache"));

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

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");

        public ILogger Log => NullLogger.Instance;

        public IJobs Jobs { get; } = new InMemoryJobs();

        public IPrompt Prompt => throw new NotSupportedException();

        public IServiceProvider Services { get; } = new Empty();

        private sealed class Empty : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
