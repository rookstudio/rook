using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Creates portable tar.gz snapshots from one plan: the launcher's durable tree plus the
/// content each game declares. A game never chooses an archive path; it only classifies its own
/// files, and the platform keeps preview, manifest and archive on the same facts.</summary>
internal sealed class BackupProductPlugin(
    ProductPaths paths,
    IGameStatusRegistry games) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.backup");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new ProductBackupService(paths, games));
        builder.AddCommand<BackupCreateCommand, BackupCreateInput, ProductCommandResult>();
        builder.AddCommand<BackupListCommand, BackupListInput, ProductCommandResult>();
        builder.AddCommand<BackupRestoreCommand, BackupRestoreInput, ProductCommandResult>();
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
    IReadOnlyList<string> Roots,
    string Mode,
    bool Complete,
    IReadOnlyList<BackupGameSummary> Games,
    int OmissionCount);

internal sealed record BackupListEntry(
    string Archive,
    long Bytes,
    DateTimeOffset CreatedAt);

/// <summary>Typed machine payload of <c>backup list</c>.</summary>
internal sealed record BackupListPayload(IReadOnlyList<BackupListEntry> Backups);

internal sealed class ProductBackupService(ProductPaths paths, IGameStatusRegistry games)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly BackupPlanBuilder _planner = new(paths, games);
    private readonly BackupRestoreService _restore = new(paths, games);

    internal string DefaultDirectory => paths.ProfileRoot is { } profile
        ? Path.Combine(profile, "backups")
        : paths.PortableRoot is { } portable
            ? Path.Combine(portable, "backups")
            : Path.Combine(Path.GetDirectoryName(paths.Data) ?? paths.Data, "rook-backups");

    internal string ResolveDirectory(string? output) =>
        Path.GetFullPath(string.IsNullOrWhiteSpace(output)
            ? DefaultDirectory
            : ExpandPath(output));

    internal async Task<BackupCreateView> PreviewAsync(
        string? output,
        string mode,
        CancellationToken ct)
    {
        var recipe = Recipe(mode);
        var directory = ResolveDirectory(output);
        var plan = await _planner.BuildAsync(recipe, ct).ConfigureAwait(false);
        ValidateOutput(directory, plan);
        return View(directory, plan);
    }

    internal async Task<BackupCreateView> CreateAsync(
        string? output,
        string mode,
        CancellationToken ct)
    {
        var recipe = Recipe(mode);
        var directory = ResolveDirectory(output);
        var plan = await _planner.BuildAsync(recipe, ct).ConfigureAwait(false);
        ValidateOutput(directory, plan);

        var created = !Directory.Exists(directory);
        Directory.CreateDirectory(directory);
        if (created && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite
                | UnixFileMode.UserExecute);

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var archive = UniqueArchive(directory, stamp, recipe);
        var temporary = archive + ".tmp";
        var files = 0;
        long bytes = 0;
        try
        {
            using (var file = File.Create(temporary))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
            {
                AddManifest(tar, plan);
                foreach (var entry in plan.Entries.Where(entry => entry.Bundle))
                    AddFile(tar, entry, ref files, ref bytes, ct);
                AddProductDatabase(tar, ref files, ref bytes, ct);
            }

            var digest = Hash(temporary);
            File.Move(temporary, archive);
            File.WriteAllText(
                archive + ".sha256",
                $"{digest}  {Path.GetFileName(archive)}{Environment.NewLine}");
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(archive, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.SetUnixFileMode(
                    archive + ".sha256", UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            return new BackupCreateView(
                archive,
                new FileInfo(archive).Length,
                files,
                plan.Roots,
                plan.Recipe ? "recipe" : "files",
                plan.Complete,
                plan.Games,
                plan.OmissionCount);
        }
        catch
        {
            TryDelete(temporary);
            TryDelete(archive);
            TryDelete(archive + ".sha256");
            throw;
        }
    }

    internal Task<BackupRestoreView> PreviewRestoreAsync(
        string archive,
        string? sha256,
        bool includeLauncher,
        CancellationToken ct) =>
        _restore.PreviewAsync(archive, sha256, includeLauncher, ct);

    internal Task<BackupRestoreOutcome> RestoreAsync(
        string archive,
        string? sha256,
        bool includeLauncher,
        bool allowNetwork,
        CancellationToken ct) =>
        _restore.RestoreAsync(archive, sha256, includeLauncher, allowNetwork, ct);

    internal IReadOnlyList<BackupListEntry> List(string? output)
    {
        var directory = ResolveDirectory(output);
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateFiles(directory, "rook-*.tar.gz")
            .Select(path => new BackupListEntry(
                path,
                new FileInfo(path).Length,
                new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)))
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Archive, StringComparer.Ordinal)
            .ToArray();
    }

    private BackupCreateView View(string directory, BackupPlan plan)
    {
        var recipe = plan.Recipe;
        var database = File.Exists(paths.Store) ? new FileInfo(paths.Store).Length : 0;
        return new BackupCreateView(
            Path.Combine(
                directory,
                (recipe ? "rook-recipe-" : "rook-backup-") + "<timestamp>.tar.gz"),
            plan.BundledBytes + database,
            plan.BundledFiles + (database > 0 ? 1 : 0),
            plan.Roots,
            recipe ? "recipe" : "files",
            plan.Complete,
            plan.Games,
            plan.OmissionCount);
    }

    private static void ValidateOutput(string directory, BackupPlan plan)
    {
        if (IsWithin(directory, plan.DataRoot))
            throw new ProductUpdateException(
                "backup.output",
                "The backup output must not be inside the live product data root.");
        foreach (var root in plan.Roots)
        {
            if (IsWithin(directory, root))
            {
                throw new ProductUpdateException(
                    "backup.output",
                    $"The backup output must not be inside a backed-up root: '{root}'.");
            }
        }
    }

    private void AddManifest(TarWriter tar, BackupPlan plan)
    {
        var document = JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = "rook-backup-3",
            mode = plan.Recipe ? "recipe" : "files",
            createdUtc = DateTimeOffset.UtcNow,
            data = plan.DataRoot,
            complete = plan.Complete,
            productDatabase = File.Exists(paths.Store) ? "rook/product.db" : null,
            roots = plan.Roots,
            games = plan.Games,
            sets = plan.Sets,
            entries = plan.Entries.Select(entry => new
            {
                archive = entry.ArchivePath,
                source = entry.SourcePath,
                @class = entry.Class.ToString().ToLowerInvariant(),
                bundled = entry.Bundle,
                bytes = entry.Bytes,
                sha256 = entry.Sha256,
                remote = entry.Remote,
                reason = entry.Reason,
                game = entry.GameId,
                set = entry.SetId,
                restoreHint = entry.RestoreHint,
            }),
            omissions = plan.Omissions,
        }, Json);
        WriteBytes(tar, "backup-manifest.json", document);
    }

    private void AddProductDatabase(
        TarWriter tar,
        ref int files,
        ref long bytes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(paths.Store))
            return;

        var snapshot = Path.Combine(
            Path.GetTempPath(), "rook-backup-" + Guid.NewGuid().ToString("n") + ".db");
        try
        {
            ProductStoreBackup.CreateSnapshot(paths.Store, snapshot);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(snapshot, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            AddFile(tar, snapshot, "rook/product.db", ref files, ref bytes, ct);
        }
        finally
        {
            TryDelete(snapshot);
        }
    }

    private static void AddFile(
        TarWriter tar,
        BackupPlanEntry entry,
        ref int files,
        ref long bytes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(entry.SourcePath))
        {
            throw new ProductUpdateException(
                "backup.changed",
                $"Backup item '{entry.SourcePath}' disappeared after the plan was built.");
        }
        var current = new FileInfo(entry.SourcePath).Length;
        if (current != entry.Bytes)
        {
            throw new ProductUpdateException(
                "backup.changed",
                $"Backup item '{entry.SourcePath}' changed size after the plan was built "
                + $"({entry.Bytes} -> {current} bytes).");
        }
        AddFile(tar, entry.SourcePath, entry.ArchivePath, ref files, ref bytes, ct);
    }

    private static void AddFile(
        TarWriter tar,
        string path,
        string archivePath,
        ref int files,
        ref long bytes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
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

    private static bool Recipe(string mode) => mode.Trim().ToLowerInvariant() switch
    {
        "files" or "full" => false,
        "recipe" or "metadata" => true,
        _ => throw new ProductUpdateException(
            "backup.mode", "Backup mode must be 'recipe' or 'files'."),
    };

    private static string ExpandPath(string value) =>
        value == "~" || value.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                value.TrimStart('~', '/'))
            : value;

    private static string UniqueArchive(string directory, string stamp, bool recipe)
    {
        var stem = recipe ? "rook-recipe" : "rook-backup";
        var path = Path.Combine(directory, $"{stem}-{stamp}.tar.gz");
        for (var suffix = 2; File.Exists(path) || File.Exists(path + ".sha256"); suffix++)
            path = Path.Combine(directory, $"{stem}-{stamp}-{suffix}.tar.gz");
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

    private static string Hash(string path)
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

[Payload(typeof(BackupCreateView))]
[Command("re.platform/backup.create", Summary = "Create a launcher data backup",
    Execution = CommandExecution.Standard,
    Description =
        "Archives the launcher data root plus every game's declared backup sets. A recipe "
        + "(the default) bundles metadata and content that cannot be re-fetched, and records "
        + "verified remote artifacts by locator and digest instead of copying their bytes. "
        + "--mode files bundles remote content too. Previous cli/app copies, disposable runtime "
        + "trees and the live database are not copied; product.db is captured with SQLite's backup "
        + "API and a .sha256 sidecar is written. The output must be outside every backed-up root.",
    Examples = new[]
    {
        "rl backup create",
        "rl backup create --out ~/rook-backups --yes",
        "rl backup create --mode files --out ~/rook-backups --yes",
    })]
internal sealed class BackupCreateCommand(ProductBackupService service)
    : ICommand<BackupCreateInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        BackupCreateInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            if (!input.Yes)
            {
                var preview = await service.PreviewAsync(input.Out, input.Mode, ct)
                    .ConfigureAwait(false);
                return Result(
                    preview,
                    new ResultField("Consent", "Re-run with --yes to write the archive."));
            }

            var result = await service.CreateAsync(input.Out, input.Mode, ct)
                .ConfigureAwait(false);
            return Result(
                result,
                new ResultField("Checksum", result.Archive + ".sha256"),
                new ResultField("Next", "Stop the launcher before restoring this archive."));
        }
        catch (ProductUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (SqliteException exception)
        {
            return ProductCommandResult.Refusal(
                "backup.database", $"Could not snapshot the product database: {exception.Message}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ProductCommandResult.Refusal(
                "backup.write", $"Could not create the backup: {exception.Message}");
        }
    }

    private static ProductCommandResult Result(
        BackupCreateView view,
        params ResultField[] extra)
    {
        var fields = new List<ResultField>
        {
            new("Archive", view.Archive),
            new("Mode", view.Mode),
            new("Files", view.Files.ToString(CultureInfo.InvariantCulture)),
            new("Bytes", view.Bytes.ToString(CultureInfo.InvariantCulture)),
            new("Roots", string.Join(", ", view.Roots)),
            new("Complete", view.Complete ? "yes" : "no"),
        };
        fields.AddRange(view.Games.Select(game => new ResultField(
            "Game " + game.GameId,
            $"{game.Sets} set(s) · {game.BundledFiles} packaged · "
            + $"{game.RemoteFiles} remote · {game.OmittedFiles} excluded")));
        if (view.OmissionCount > 0)
            fields.Add(new ResultField(
                "Omissions",
                view.OmissionCount.ToString(CultureInfo.InvariantCulture)));
        fields.AddRange(extra);
        var overview = new FieldsSection([
            PresentedField.Of("Archive", view.Archive, Emphasis.Accent),
            PresentedField.Of("Mode", view.Mode),
            PresentedField.Of("Files", view.Files.ToString(CultureInfo.InvariantCulture)),
            PresentedField.Of("Size", StorageText.Bytes(view.Bytes)),
            PresentedField.Of("Roots", string.Join(", ", view.Roots)),
            PresentedField.Of("Complete", view.Complete ? "yes" : "no",
                view.Complete ? Emphasis.Positive : Emphasis.Warning),
        ]) { Title = extra.Any(field => field.Label == "Consent") ? "Backup preview" : "Backup created" };
        var sections = new List<PresentationSection> { overview };
        if (view.Games.Any())
            sections.Add(new TableSection(["Game", "Sets", "Packaged", "Remote", "Excluded"],
                view.Games.Select(game => (IReadOnlyList<PresentedValue>)[
                    new(game.GameId), new(game.Sets.ToString()), new(game.BundledFiles.ToString()),
                    new(game.RemoteFiles.ToString()), new(game.OmittedFiles.ToString(),
                        game.OmittedFiles > 0 ? Emphasis.Warning : Emphasis.Muted),
                ]).ToArray()) { Title = "Game data" });
        var notes = extra.Select(field => PresentedField.Of(field.Label, field.Value)).ToList();
        if (view.OmissionCount > 0)
            notes.Insert(0, PresentedField.Of("Omissions", view.OmissionCount.ToString(), Emphasis.Warning));
        if (notes.Count > 0)
            sections.Add(new FieldsSection(notes));
        return new RichProductResult(true, fields, new PresentationView(sections), view);
    }
}

[Command("re.platform/backup.restore", Summary = "Restore a launcher data backup",
    Execution = CommandExecution.LongRunning,
    Description =
        "Verifies the archive and its manifest, stages every bundled file, checks each SHA-256, "
        + "applies data and game content, hands remote references to each game, and stages "
        + "product.db for adoption by the next launcher start. Without --yes the command only "
        + "shows the plan. A recipe with remote references needs --allow-network. Launcher "
        + "binaries need --include-launcher and a restart afterwards.",
    Examples = new[]
    {
        "rl backup restore ~/rook-backups/rook-recipe-20261207-203236.tar.gz",
        "rl backup restore ~/rook-backups/rook-recipe-20261207-203236.tar.gz --yes --allow-network",
        "rl backup restore ~/rook-backups/rook-backup.tar.gz --yes --include-launcher",
    })]
internal sealed class BackupRestoreCommand(ProductBackupService service)
    : ICommand<BackupRestoreInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        BackupRestoreInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            if (!input.Yes)
            {
                var preview = await service.PreviewRestoreAsync(
                        input.Archive, input.Sha256, input.IncludeLauncher, ct)
                    .ConfigureAwait(false);
                return Preview(preview);
            }

            var result = await service.RestoreAsync(
                    input.Archive, input.Sha256, input.IncludeLauncher, input.AllowNetwork, ct)
                .ConfigureAwait(false);
            var fields = new List<ResultField>
            {
                new("Archive", result.Archive),
                new("Mode", result.Mode),
                new("Files", result.Files.ToString(CultureInfo.InvariantCulture)),
                new("Bytes", result.Bytes.ToString(CultureInfo.InvariantCulture)),
                new("Fetched", result.Fetched.ToString(CultureInfo.InvariantCulture)),
                new("Database", result.PendingDatabase
                    ? "staged as product.db.restore; adopted on the next start"
                    : "not in this archive"),
            };
            fields.AddRange(result.Warnings.Take(10)
                .Select(warning => new ResultField("Warning", warning)));
            if (result.Warnings.Count > 10)
                fields.Add(new ResultField(
                    "MoreWarnings",
                    (result.Warnings.Count - 10).ToString(CultureInfo.InvariantCulture)));
            fields.Add(new ResultField(
                "Next", "Restart the launcher to adopt the restored database and modules."));
            return new ProductCommandResult(true, fields, result);
        }
        catch (ProductUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ProductCommandResult.Refusal(
                "backup.write", $"Could not restore the backup: {exception.Message}");
        }
    }

    private static ProductCommandResult Preview(BackupRestoreView preview)
    {
        var fields = new List<ResultField>
        {
            new("Archive", preview.Archive),
            new("Mode", preview.Mode),
            new("Files", preview.Files.ToString(CultureInfo.InvariantCulture)),
            new("Bytes", preview.Bytes.ToString(CultureInfo.InvariantCulture)),
            new("Sets", preview.Sets.Count.ToString(CultureInfo.InvariantCulture)),
            new("Remote", preview.Remote.ToString(CultureInfo.InvariantCulture)),
            new("Launcher", preview.LauncherFiles.ToString(CultureInfo.InvariantCulture)),
            new("Database", preview.HasDatabase ? "yes" : "no"),
            new("Consent", "Re-run with --yes to restore."),
        };
        if (preview.Remote > 0)
            fields.Add(new ResultField(
                "Network", "Remote items need --allow-network to be re-fetched."));
        if (preview.LauncherFiles > 0)
            fields.Add(new ResultField(
                "Launcher", "Launcher binaries need --include-launcher and a restart."));
        fields.AddRange(preview.Warnings.Take(10)
            .Select(warning => new ResultField("Warning", warning)));
        if (preview.Warnings.Count > 10)
            fields.Add(new ResultField(
                "MoreWarnings",
                (preview.Warnings.Count - 10).ToString(CultureInfo.InvariantCulture)));
        return new RichProductResult(true, fields, ProductPresentation.Panel("Restore preview", fields), preview);
    }
}

[Payload(typeof(BackupListPayload))]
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
        var view = entries.Count == 0
            ? PresentationView.Detail("Backups", [
                PresentedField.Of("", "No backup archives found in this directory."),
                PresentedField.Of("Advice", "Preview the files and size before writing an archive."),
                PresentedField.Of("Next", "rl backup create"),
            ])
            : ProductPresentation.Table($"Backups ({entries.Count})", ["Archive", "Size", "Created (UTC)"],
                entries.Select(entry => new PresentedValue[]
                {
                    new(Path.GetFileName(entry.Archive), Emphasis.Accent),
                    new(StorageText.Bytes(entry.Bytes)),
                    new($"{entry.CreatedAt:u}", Emphasis.Muted),
                }));
        return Task.FromResult<ProductCommandResult>(
            new RichProductResult(true, fields, view, new BackupListPayload(entries)));
    }
}

internal sealed record BackupCreateInput(
    [property: Option("--out", help: "Directory for the archive; defaults beside the data root.",
        Control = ParamControl.Directory)]
    string? Out = null,
    [property: Option("--mode", help:
        "recipe (default) keeps local content and records remote artifacts; files copies every "
        + "byte.")]
    string Mode = "recipe",
    [property: Flag("--yes", help: "Write the archive; without it only the plan is shown.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

internal sealed record BackupListInput(
    [property: Option("--out", help: "Directory to inspect; defaults beside the data root.",
        Control = ParamControl.Directory)]
    string? Out = null);

internal sealed record BackupRestoreInput(
    [property: Argument("archive", help: "Path to the tar.gz backup and its .sha256 sidecar.")]
    string Archive,
    [property: Option("--sha256", help: "Expected archive SHA-256; defaults to the sidecar.")]
    string? Sha256 = null,
    [property: Flag("--include-launcher", help:
        "Also replace the cli/app trees in the archive; restart afterwards.",
        Effect = ParamEffect.Write)]
    bool IncludeLauncher = false,
    [property: Flag("--allow-network", help:
        "Re-fetch remote artifacts recorded in the manifest.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--yes", help: "Apply the restore; without it only the plan is shown.",
        Effect = ParamEffect.Write)]
    bool Yes = false);
