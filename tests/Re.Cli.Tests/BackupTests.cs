using System.Formats.Tar;
using System.IO.Compression;
using FluentAssertions;
using Re.Cli.App;
using Re.Platform.Local;

namespace Re.Cli.Tests;

/// <summary>The backup command owns the difference between durable user data and reinstallable
/// launcher trees; these tests keep that boundary and the extra-path escape hatch explicit.</summary>
public sealed class BackupTests
{
    [Fact]
    public async Task CreatesAnArchiveOfDurableDataAndExtraPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            Directory.CreateDirectory(Path.Combine(paths.Data, "game-data", "library"));
            Directory.CreateDirectory(Path.Combine(paths.Data, "user-modules", "game-data"));
            Directory.CreateDirectory(Path.Combine(paths.Data, "cli"));
            File.WriteAllText(Path.Combine(paths.Data, "game-data", "library", "mod.pak"), "pak");
            File.WriteAllText(
                Path.Combine(paths.Data, "user-modules", "game-data", "module.json"), "{}");
            File.WriteAllText(Path.Combine(paths.Data, "cli", "rl"), "binary");
            Directory.CreateDirectory(Path.Combine(paths.Data, "cli.previous"));
            File.WriteAllText(Path.Combine(paths.Data, "cli.previous", "rl"), "old");
            _ = new SqliteAppStore(paths.Store);

            var extra = Path.Combine(root, "game-mods");
            Directory.CreateDirectory(extra);
            File.WriteAllText(Path.Combine(extra, "source.zip"), "zip");

            var service = new ProductBackupService(paths);
            var result = service.Create(
                Path.Combine(root, "backups"), extra, CancellationToken.None);

            File.Exists(result.Archive).Should().BeTrue();
            File.Exists(result.Archive + ".sha256").Should().BeTrue();
            var names = await EntriesAsync(result.Archive);
            names.Should().Contain("rook/game-data/library/mod.pak");
            names.Should().Contain("rook/user-modules/game-data/module.json");
            names.Should().Contain("rook/product.db");
            names.Should().Contain("rook/cli/rl");
            names.Should().Contain("external/game-mods/source.zip");
            names.Should().NotContain("rook/cli.previous/rl");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PreviewDoesNotWriteTheArchive()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            Directory.CreateDirectory(paths.Data);
            File.WriteAllText(Path.Combine(paths.Data, "state.txt"), "state");
            var output = Path.Combine(root, "backups");
            var service = new ProductBackupService(paths);

            var preview = service.Preview(output, null);

            preview.Files.Should().Be(1);
            Directory.Exists(output).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RefusesAnOutputInsideTheLiveDataRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            Directory.CreateDirectory(paths.Data);
            var service = new ProductBackupService(paths);

            var action = () => service.Create(
                Path.Combine(paths.Data, "backups"), null, CancellationToken.None);

            action.Should().Throw<ProductUpdateException>()
                .WithMessage("*must not be inside*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<IReadOnlyList<string>> EntriesAsync(string archive)
    {
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        await using var tar = new TarReader(gzip);
        var names = new List<string>();
        while (await tar.GetNextEntryAsync() is { } entry)
            names.Add(entry.Name);
        return names;
    }
}
