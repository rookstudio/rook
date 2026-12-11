using System.IO.Compression;
using System.Security.Cryptography;
using FluentAssertions;
using Re.Module.Testing;
using Re.Product;

namespace Re.Module.Testing.Tests;

public sealed class PinnedArchiveHarnessTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "pinned-archive-" + Guid.NewGuid().ToString("n"));

    public PinnedArchiveHarnessTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task VerifyAcceptsThePinnedBytesAndRefusesASubstitution()
    {
        var archive = WriteZip("mod.zip", ("readme.txt", "hello"));
        var pinned = new PinnedArchive(archive, await Sha256Async(archive));

        await pinned.VerifyAsync();

        var wrong = pinned with { Sha256 = new string('0', 64) };
        var act = () => wrong.VerifyAsync();
        (await act.Should().ThrowAsync<PinnedArchiveException>())
            .Which.Code.Should().Be(PinnedArchiveErrorCodes.DigestMismatch);
    }

    [Fact]
    public async Task PlanRunsOnlyAfterThePinMatches()
    {
        var archive = WriteZip("mod.zip", ("readme.txt", "hello"));
        var installer = new RecordingInstaller();
        var pinned = new PinnedArchive(archive, await Sha256Async(archive));

        var plan = await PinnedArchiveHarness.PlanAsync(
            installer,
            pinned,
            "instance",
            [new ContentArchiveMapping(string.Empty, "mods/")],
            new ContentInstallChoices());

        plan.GameId.Should().Be("test.game");
        installer.Planned.Should().Be(archive);

        var wrong = pinned with { Sha256 = new string('0', 64) };
        var act = () => PinnedArchiveHarness.PlanAsync(
            installer, wrong, "instance", [], new ContentInstallChoices());
        await act.Should().ThrowAsync<PinnedArchiveException>();
        installer.Planned.Should().Be(archive, "the installer must not see unpinned bytes");
    }

    [Fact]
    public async Task ApplyRefusesARequestForAnotherArchive()
    {
        var archive = WriteZip("mod.zip", ("readme.txt", "hello"));
        var other = WriteZip("other.zip", ("readme.txt", "other"));
        var installer = new RecordingInstaller();
        var pinned = new PinnedArchive(archive, await Sha256Async(archive));
        var request = new ContentArchiveInstallRequest(
            "test.game",
            "instance",
            other,
            [],
            new ContentInstallChoices(),
            Confirmed: true);

        var act = () => PinnedArchiveHarness.ApplyAsync(installer, pinned, request);

        (await act.Should().ThrowAsync<PinnedArchiveException>())
            .Which.Code.Should().Be(PinnedArchiveErrorCodes.ArchiveMismatch);
        installer.Applied.Should().BeFalse();
    }

    [Fact]
    public async Task FomodPlannerRunsAgainstAPinnedArchive()
    {
        var archive = WriteZip(
            "fomod.zip",
            ("fomod/ModuleConfig.xml", """
                <config>
                  <moduleName>Pinned FOMOD</moduleName>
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
                </config>
                """));
        var pinned = new PinnedArchive(archive, await Sha256Async(archive));

        var plan = await PinnedArchiveHarness.PlanFomodAsync(
            pinned, "1.0", new ContentInstallChoices());

        plan.CanApply.Should().BeTrue();
        plan.Files.Should().ContainSingle().Which.Destination.Should().Be("base.esp");
        plan.ArchiveSha256.Should().Be(pinned.Sha256);
    }

    private string WriteZip(string name, params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(_root, name);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = zip.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return path;
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
    }

    private sealed class RecordingInstaller : IContentInstaller
    {
        public string GameId => "test.game";
        public string? Planned { get; private set; }
        public bool Applied { get; private set; }

        public Task<ContentArchiveInstallPlan> PlanAsync(
            string instanceId,
            string archivePath,
            IReadOnlyList<ContentArchiveMapping> mappings,
            ContentInstallChoices choices,
            CancellationToken ct = default)
        {
            Planned = archivePath;
            return Task.FromResult(new ContentArchiveInstallPlan(
                GameId,
                instanceId,
                archivePath,
                "digest",
                "plan",
                CanApply: true,
                Files: [],
                Conflicts: [],
                Warnings: [],
                Choices: new Dictionary<string, string>()));
        }

        public Task<ContentArchiveInstallResult> ApplyAsync(
            ContentArchiveInstallRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default)
        {
            Applied = true;
            return Task.FromResult(new ContentArchiveInstallResult(
                GameId,
                request.InstanceId,
                "plan",
                0,
                null,
                []));
        }
    }
}
