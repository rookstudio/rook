using System.Security.Cryptography;
using FluentAssertions;
using Re.GameKit;
using Re.LauncherHost;

namespace Re.Cli.Tests;

public sealed class HostSelectedFileAccessTests
{
    [Fact]
    public async Task InProcessAccess_StagesAndExportsWithoutDispatchConsent()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("data");
        var cacheRoot = temp.Dir("cache");
        var source = temp.WriteFile("selected/input.bin", "trusted input");
        var destination = temp.PathOf("exports", "output.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var access = new HostSelectedFileAccess(writableRoot, cacheRoot);

        var staged = await access.StageInputAsync(
            new SelectedFileStageRequest(source, writableRoot));

        staged.Path.Should().NotBe(writableRoot);
        Path.GetFullPath(staged.Path).Should().StartWith(
            writableRoot + Path.DirectorySeparatorChar);
        File.ReadAllText(staged.Path).Should().Be("trusted input");
        staged.Bytes.Should().Be(13);
        staged.Sha256.Should().Be(
            Convert.ToHexStringLower(SHA256.HashData("trusted input"u8)));

        var exported = await access.ExportOutputAsync(
            new SelectedFileExportRequest(staged.Path, destination));

        exported.Path.Should().Be(Path.GetFullPath(destination));
        exported.Bytes.Should().Be(13);
        File.ReadAllText(destination).Should().Be("trusted input");

        var refusal = await FluentActions.Awaiting(
                () => access.ExportOutputAsync(
                    new SelectedFileExportRequest(staged.Path, destination)))
            .Should().ThrowAsync<GuestHostRefusal>();
        refusal.Which.Code.Should().Be("host.destination-exists");
        File.ReadAllText(destination).Should().Be("trusted input");

        var replaced = await access.ExportOutputAsync(
            new SelectedFileExportRequest(staged.Path, destination, Replace: true));
        replaced.Bytes.Should().Be(13);
        Directory.EnumerateFiles(
                Path.GetDirectoryName(destination)!,
                ".selected-file-export-*")
            .Should().BeEmpty();
    }

    [Fact]
    public async Task InProcessAccess_EnforcesWritableRootsAndFileTypes()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("data");
        var cacheRoot = temp.Dir("cache");
        var outside = temp.Dir("outside");
        var source = temp.WriteFile("selected/input.bin", "data");
        var destination = temp.PathOf("exports", "output.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var access = new HostSelectedFileAccess(writableRoot, cacheRoot);

        var stageOutside = await FluentActions.Awaiting(
                () => access.StageInputAsync(
                    new SelectedFileStageRequest(source, outside)))
            .Should().ThrowAsync<GuestHostRefusal>();
        stageOutside.Which.Code.Should().Be("host.grant-denied");

        var exportOutside = await FluentActions.Awaiting(
                () => access.ExportOutputAsync(
                    new SelectedFileExportRequest(source, destination)))
            .Should().ThrowAsync<GuestHostRefusal>();
        exportOutside.Which.Code.Should().Be("host.grant-denied");
        File.Exists(destination).Should().BeFalse();

        if (!OperatingSystem.IsWindows())
        {
            var writableSource = temp.WriteFile("data/state/real.bin", "data");
            var link = temp.PathOf("data", "state", "link.bin");
            File.CreateSymbolicLink(link, writableSource);
            var symlinkSource = await FluentActions.Awaiting(
                    () => access.ExportOutputAsync(
                        new SelectedFileExportRequest(link, destination)))
                .Should().ThrowAsync<GuestHostRefusal>();
            symlinkSource.Which.Code.Should().NotBeNullOrWhiteSpace();
            File.Exists(destination).Should().BeFalse();
        }
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Directory.CreateTempSubdirectory("rook-host-selected-file-").FullName;
        }

        public string Root { get; }

        public string Dir(params string[] parts)
        {
            var path = Path.Combine([Root, .. parts]);
            Directory.CreateDirectory(path);
            return path;
        }

        public string WriteFile(string relativePath, string content)
        {
            var path = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
