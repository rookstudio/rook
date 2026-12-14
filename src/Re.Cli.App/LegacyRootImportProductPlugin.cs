using System.Globalization;
using Microsoft.Data.Sqlite;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The explicit legacy-root import surface. No startup path scans for an old root; a
/// person names it with <c>--from</c>. Without <c>--yes</c> the command only inspects, reporting the
/// detected files, database schema and planned backup. With <c>--yes</c> it writes and verifies a
/// deterministic backup before changing the active target.</summary>
[Command("re.platform/profile.import", Summary = "Import an older launcher root explicitly",
    Description =
        "Inspects one older launcher root and, only with --yes, takes a deterministic tar.gz backup "
        + "with a SHA-256 sidecar, verifies it, then stages the data for this profile. A legacy "
        + "database must use schema 1 or a compatible schema 0; newer, corrupt or unknown shapes "
        + "are refused. The active target must not already hold user state; the old tree is never "
        + "modified. The database is staged as product.db.restore for the next launcher start.",
    Examples = new[]
    {
        "rl profile import --from ~/.local/share/rook-legacy",
        "rl profile import --from /backup/old-rook --backup-out /backup/rook-import --yes",
    })]
internal sealed class ProfileImportCommand(LegacyRootImporter importer)
    : ICommand<ProfileImportInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        ProfileImportInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            if (!input.Yes)
            {
                var plan = importer.Inspect(input.From, input.BackupOut);
                var fields = new List<ResultField>
                {
                    new("Source", plan.Source),
                    new("Files", plan.Files.ToString(CultureInfo.InvariantCulture)),
                    new("Bytes", plan.Bytes.ToString(CultureInfo.InvariantCulture)),
                    new("Database", plan.HasDatabase ? "yes" : "no"),
                    new("Schema", plan.SchemaVersion is { } schema
                        ? schema.ToString(CultureInfo.InvariantCulture)
                            + (plan.DatabaseNeedsUpgrade ? " (upgraded in staging)" : string.Empty)
                        : "none"),
                    new("Backup", plan.BackupDirectory),
                    new("Archive", plan.ArchivePattern),
                    new("Consent", "Re-run with --yes to write the backup and import."),
                };
                foreach (var file in plan.FileList.Take(100))
                {
                    fields.Add(new ResultField(
                        "File",
                        $"{file.RelativePath} — {file.Bytes.ToString(CultureInfo.InvariantCulture)} bytes"));
                }
                if (plan.FileList.Count > 100)
                {
                    fields.Add(new ResultField(
                        "MoreFiles",
                        (plan.FileList.Count - 100).ToString(CultureInfo.InvariantCulture)));
                }
                return new ProductCommandResult(true, fields);
            }

            var result = await Task.Run(
                    () => importer.Import(input.From, input.BackupOut, ct), ct)
                .ConfigureAwait(false);
            var outcome = new List<ResultField>
            {
                new("Source", result.Source),
                new("Backup", result.Archive),
                new("Checksum", result.ChecksumPath),
                new("Sha256", result.ArchiveSha256),
                new("Files", result.Files.ToString(CultureInfo.InvariantCulture)),
                new("Bytes", result.Bytes.ToString(CultureInfo.InvariantCulture)),
                new("Schema", result.Schema ?? "none"),
                new("Database", result.DatabaseStaged
                    ? "staged as product.db.restore; adopted on the next start"
                    : "not in this root"),
            };
            if (result.PendingDatabase is not null)
                outcome.Add(new ResultField("Pending", result.PendingDatabase));
            foreach (var warning in result.Warnings.Take(10))
                outcome.Add(new ResultField("Warning", warning));
            outcome.Add(new ResultField(
                "Next", "Restart the launcher to adopt the imported database."));
            return new ProductCommandResult(true, outcome);
        }
        catch (LegacyRootImportException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or SqliteException)
        {
            return ProductCommandResult.Refusal(
                LegacyRootImportErrorCodes.Import,
                $"The legacy root could not be imported: {exception.Message}");
        }
    }
}

internal sealed record ProfileImportInput(
    [property: Option("--from", help: "Existing legacy root directory to inspect or import.",
        required: true, Control = ParamControl.Directory)]
    string From = "",
    [property: Option("--backup-out",
        help: "Directory for the deterministic backup; defaults beside the legacy root.",
        Control = ParamControl.Directory)]
    string? BackupOut = null,
    [property: Flag("--yes", help: "Write the verified backup and import into this profile.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

internal sealed class LegacyRootImportProductPlugin(ProductPaths paths) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.profile");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new LegacyRootImporter(paths));
        builder.AddCommand<ProfileImportCommand, ProfileImportInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
