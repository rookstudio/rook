using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Creates portable tar.gz snapshots of the current launcher tree and product data,
/// excluding previous/rollback trees and disposable runtime state. Extra paths (for example a game
/// mod source directory) are included under <c>external/</c>.</summary>
internal sealed class BackupProductPlugin(ProductPaths paths) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.backup");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new ProductBackupService(paths));
        builder.AddCommand<BackupCreateCommand, BackupCreateInput, ProductCommandResult>();
        builder.AddCommand<BackupListCommand, BackupListInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The backup archive view used by both preview and completion.</summary>
internal sealed record BackupCreateView(
    string Archive,
    long Bytes,
    int Files,
    IReadOnlyList<string> Roots);

internal sealed record BackupListEntry(
    string Archive,
    long Bytes,
    DateTimeOffset CreatedAt);

internal sealed class ProductBackupService(ProductPaths paths)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    internal string DefaultDirectory => paths.PortableRoot is { } portable
        ? Path.Combine(portable, "backups")
        : Path.Combine(Path.GetDirectoryName(paths.Data) ?? paths.Data, "rook-backups");

    internal string ResolveDirectory(string? output) =>
        Path.GetFullPath(string.IsNullOrWhiteSpace(output)
            ? DefaultDirectory
            : ExpandPath(output));

    internal BackupCreateView Preview(string? output, string? extraPaths)
    {
        var directory = ResolveDirectory(output);
        var extras = ParseExtras(extraPaths);
        var (files, bytes) = CountData(directory, extras);
        return new BackupCreateView(
            Path.Combine(directory, "rook-backup-<timestamp>.tar.gz"),
            bytes,
            files,
            Roots(extras));
    }

    internal BackupCreateView Create(
        string? output,
        string? extraPaths,
        CancellationToken ct)
    {
        var directory = ResolveDirectory(output);
        if (IsWithin(directory, paths.Data))
            throw new ProductUpdateException(
                "backup.output",
                "The backup output must not be inside the live product data root.");

        var extras = ParseExtras(extraPaths);
        Directory.CreateDirectory(directory);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var archive = UniqueArchive(directory, stamp);
        var temporary = archive + ".tmp";
        var files = 0;
        long bytes = 0;
        try
        {
            using (var file = File.Create(temporary))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
            {
                AddManifest(tar, extras);
                AddData(tar, extras, ref files, ref bytes, ct);
            }

            var digest = Hash(temporary, ct);
            File.Move(temporary, archive);
            File.WriteAllText(
                archive + ".sha256",
                $"{digest}  {Path.GetFileName(archive)}{Environment.NewLine}");
            return new BackupCreateView(
                archive,
                new FileInfo(archive).Length,
                files,
                Roots(extras));
        }
        catch
        {
            TryDelete(temporary);
            TryDelete(archive);
            TryDelete(archive + ".sha256");
            throw;
        }
    }

    internal IReadOnlyList<BackupListEntry> List(string? output)
    {
        var directory = ResolveDirectory(output);
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateFiles(directory, "rook-backup-*.tar.gz")
            .Select(path => new BackupListEntry(
                path,
                new FileInfo(path).Length,
                new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)))
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Archive, StringComparer.Ordinal)
            .ToArray();
    }

    private void AddManifest(TarWriter tar, IReadOnlyList<string> extras)
    {
        var document = JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = "rook-backup-1",
            createdUtc = DateTimeOffset.UtcNow,
            data = paths.Data,
            extras,
        }, Json);
        WriteBytes(tar, "backup-manifest.json", document);
    }

    private void AddData(
        TarWriter tar,
        IReadOnlyList<string> extras,
        ref int files,
        ref long bytes,
        CancellationToken ct)
    {
        AddTree(tar, paths.Data, "rook", ref files, ref bytes, ct);
        if (File.Exists(paths.Store))
        {
            var snapshot = Path.Combine(
                Path.GetTempPath(), "rook-backup-" + Guid.NewGuid().ToString("n") + ".db");
            try
            {
                ProductStoreBackup.CreateSnapshot(paths.Store, snapshot);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    File.SetUnixFileMode(
                        snapshot, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                AddFile(tar, snapshot, "rook/product.db", ref files, ref bytes, ct);
            }
            finally
            {
                TryDelete(snapshot);
            }
        }
        var used = new HashSet<string>(StringComparer.Ordinal) { "rook" };
        foreach (var extra in extras)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(extra));
            if (string.IsNullOrWhiteSpace(name))
                name = "path";
            var prefix = "external/" + name;
            var suffix = 2;
            while (!used.Add(prefix))
                prefix = "external/" + name + "-" + suffix++;
            AddTree(tar, extra, prefix, ref files, ref bytes, ct);
        }
    }

    private void AddTree(
        TarWriter tar,
        string root,
        string prefix,
        ref int files,
        ref long bytes,
        CancellationToken ct)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!File.Exists(fullRoot) && !Directory.Exists(fullRoot))
            throw new ProductUpdateException(
                "backup.path",
                $"Backup path '{root}' does not exist.");

        if (File.Exists(fullRoot))
        {
            AddFile(tar, fullRoot, prefix, ref files, ref bytes, ct);
            return;
        }

        var stack = new Stack<(string Path, string Relative)>();
        stack.Push((fullRoot, string.Empty));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (directory, relative) = stack.Pop();
            var archiveDirectory = string.IsNullOrEmpty(relative)
                ? prefix
                : prefix + "/" + relative;
            WriteDirectory(tar, archiveDirectory);
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(entry);
                var childRelative = string.IsNullOrEmpty(relative)
                    ? name
                    : relative + "/" + name;
                if (Excluded(childRelative))
                    continue;

                var info = new FileInfo(entry);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    WriteLink(tar, entry, prefix + "/" + childRelative);
                }
                else if (Directory.Exists(entry))
                {
                    stack.Push((entry, childRelative));
                }
                else if (File.Exists(entry))
                {
                    AddFile(tar, entry, prefix + "/" + childRelative, ref files, ref bytes, ct);
                }
            }
        }
    }

    private void AddFile(
        TarWriter tar,
        string path,
        string archivePath,
        ref int files,
        ref long bytes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            WriteLink(tar, path, archivePath);
            return;
        }
        files++;
        bytes += info.Length;
        var entry = new PaxTarEntry(TarEntryType.RegularFile, Slash(archivePath))
        {
            DataStream = File.OpenRead(path),
        };
        try
        {
            SetMode(entry, path);
            tar.WriteEntry(entry);
        }
        finally
        {
            entry.DataStream?.Dispose();
        }
    }

    private static void WriteDirectory(TarWriter tar, string archivePath)
    {
        var entry = new PaxTarEntry(TarEntryType.Directory, Slash(archivePath) + "/");
        tar.WriteEntry(entry);
    }

    private static void WriteLink(TarWriter tar, string path, string archivePath)
    {
        var target = File.ResolveLinkTarget(path, returnFinalTarget: false)?.FullName;
        if (string.IsNullOrWhiteSpace(target))
            return;
        var entry = new PaxTarEntry(TarEntryType.SymbolicLink, Slash(archivePath))
        {
            LinkName = target,
        };
        tar.WriteEntry(entry);
    }

    private static void WriteBytes(TarWriter tar, string archivePath, byte[] content)
    {
        var entry = new PaxTarEntry(TarEntryType.RegularFile, Slash(archivePath))
        {
            DataStream = new MemoryStream(content, writable: false),
        };
        try
        {
            tar.WriteEntry(entry);
        }
        finally
        {
            entry.DataStream?.Dispose();
        }
    }

    private static void SetMode(PaxTarEntry entry, string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            entry.Mode = File.GetUnixFileMode(path);
    }

    private static bool Excluded(string relative)
    {
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        if (segments.Any(segment => segment is ".transactions" or ".updater"))
            return true;
        var first = segments[0];
        if (first is "run")
            return true;
        if (first.StartsWith("cli.", StringComparison.Ordinal)
            || first.StartsWith("app.", StringComparison.Ordinal))
            return true;
        if (first is "product.db" or "product.db-wal" or "product.db-shm")
            return true;
        return false;
    }

    private (int Files, long Bytes) CountData(
        string outputDirectory,
        IReadOnlyList<string> extras)
    {
        var files = 0;
        long bytes = 0;
        CountTree(paths.Data, ref files, ref bytes);
        foreach (var extra in extras)
            CountTree(extra, ref files, ref bytes);
        return (files, bytes);
    }

    private static void CountTree(string root, ref int files, ref long bytes)
    {
        var full = Path.GetFullPath(root);
        if (File.Exists(full))
        {
            files++;
            bytes += new FileInfo(full).Length;
            return;
        }
        if (!Directory.Exists(full))
            return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(full))
        {
            var name = Path.GetFileName(entry);
            if (Excluded(name))
                continue;
            var info = new FileInfo(entry);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;
            if (Directory.Exists(entry))
                CountTree(entry, ref files, ref bytes);
            else if (File.Exists(entry))
            {
                files++;
                bytes += info.Length;
            }
        }
    }

    private static string ExpandPath(string value) =>
        value == "~" || value.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                value.TrimStart('~', '/'))
            : value;

    private IReadOnlyList<string> Roots(IReadOnlyList<string> extras) =>
        [paths.Data, .. extras];

    private static IReadOnlyList<string> ParseExtras(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries
                                              | StringSplitOptions.TrimEntries))
        {
            var full = Path.GetFullPath(ExpandPath(part));
            if (seen.Add(full))
                result.Add(full);
        }
        return result;
    }

    private static string UniqueArchive(string directory, string stamp)
    {
        var path = Path.Combine(directory, $"rook-backup-{stamp}.tar.gz");
        for (var suffix = 2; File.Exists(path) || File.Exists(path + ".sha256"); suffix++)
            path = Path.Combine(directory, $"rook-backup-{stamp}-{suffix}.tar.gz");
        return path;
    }

    private static bool IsWithin(string path, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
            + Path.DirectorySeparatorChar;
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }

    private static string Hash(string path, CancellationToken ct)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string Slash(string path) => path.Replace('\\', '/');

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // The next backup uses a new timestamp; a partial file is never published.
        }
    }
}

[Command("re.platform/backup.create", Summary = "Create a launcher data backup",
    Execution = CommandExecution.Standard,
    Description =
        "Archives the current cli/app trees, product data, user modules, game data below the "
        + "launcher data root, and any semicolon-separated extra paths under external/. Previous "
        + "cli/app copies, disposable runtime trees and the live database are not copied; product.db "
        + "is captured with SQLite's backup API and a .sha256 sidecar is written. The output must be "
        + "outside the live data root.",
    Examples = new[]
    {
        "rl backup create",
        "rl backup create --out ~/rook-backups --yes",
        "rl backup create --out ~/rook-backups --path /path/to/mods --yes",
    })]
internal sealed class BackupCreateCommand(ProductBackupService service)
    : ICommand<BackupCreateInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        BackupCreateInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            if (!input.Yes)
            {
                var preview = service.Preview(input.Out, input.Path);
                return Task.FromResult(new ProductCommandResult(
                    true,
                    [
                        new ResultField("Archive", preview.Archive),
                        new ResultField("Files", preview.Files.ToString(CultureInfo.InvariantCulture)),
                        new ResultField("Bytes", preview.Bytes.ToString(CultureInfo.InvariantCulture)),
                        new ResultField("Roots", string.Join(", ", preview.Roots)),
                        new ResultField("Consent", "Re-run with --yes to write the archive."),
                    ]));
            }

            var result = service.Create(input.Out, input.Path, ct);
            return Task.FromResult(new ProductCommandResult(
                true,
                [
                    new ResultField("Archive", result.Archive),
                    new ResultField("Bytes", result.Bytes.ToString(CultureInfo.InvariantCulture)),
                    new ResultField("Files", result.Files.ToString(CultureInfo.InvariantCulture)),
                    new ResultField("Checksum", result.Archive + ".sha256"),
                    new ResultField("Next", "Stop the launcher before restoring this archive."),
                ]));
        }
        catch (ProductUpdateException exception)
        {
            return Task.FromResult(ProductCommandResult.Refusal(exception.Code, exception.Message));
        }
        catch (SqliteException exception)
        {
            return Task.FromResult(ProductCommandResult.Refusal(
                "backup.database", $"Could not snapshot the product database: {exception.Message}"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(ProductCommandResult.Refusal(
                "backup.write", $"Could not create the backup: {exception.Message}"));
        }
    }
}

[Command("re.platform/backup.list", Summary = "List launcher data backups",
    Execution = CommandExecution.ReadOnly,
    Description = "Lists tar.gz backups in the default or explicit output directory, newest first.",
    Examples = new[] { "rl backup list", "rl backup list --out ~/rook-backups" })]
internal sealed class BackupListCommand(ProductBackupService service)
    : ICommand<BackupListInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        BackupListInput input, IExecutionContext context, CancellationToken ct)
    {
        var entries = service.List(input.Out);
        var fields = new List<ResultField>
        {
            new("Backups", entries.Count.ToString(CultureInfo.InvariantCulture)),
        };
        fields.AddRange(entries.Select(entry => new ResultField(
            Path.GetFileName(entry.Archive),
            $"{entry.Bytes.ToString(CultureInfo.InvariantCulture)} bytes · {entry.CreatedAt:u}")));
        return Task.FromResult(new ProductCommandResult(true, fields));
    }
}

internal sealed record BackupCreateInput(
    [property: Option("--out", help: "Directory for the archive; defaults beside the data root.",
        Control = ParamControl.Directory)]
    string? Out = null,
    [property: Option("--path", help:
        "Extra file or directory; separate several paths with ';'.")]
    string? Path = null,
    [property: Flag("--yes", help: "Write the archive; without it only the plan is shown.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

internal sealed record BackupListInput(
    [property: Option("--out", help: "Directory to inspect; defaults beside the data root.",
        Control = ParamControl.Directory)]
    string? Out = null);
