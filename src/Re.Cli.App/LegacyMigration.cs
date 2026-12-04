using Microsoft.Data.Sqlite;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Imports the durable component rows of a pre-Rook `relauncher` data root. The old tree is
/// left untouched; the import is additive and never overwrites a row the new launcher already has.
/// Legacy startup modules are deliberately not copied because they were built against contract 1.</summary>
internal sealed class LegacyMigrationService(ProductPaths paths)
{
    internal const string SourceMissing = "legacy.source-missing";
    internal const string SourceInvalid = "legacy.source-invalid";
    internal const string BackupFailed = "legacy.backup-failed";

    private readonly ProductPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));

    internal string DefaultSource
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("RL_LEGACY_ROOT");
            if (!string.IsNullOrWhiteSpace(configured))
                return Path.GetFullPath(configured);

            var dataRoot = Path.GetDirectoryName(_paths.Data);
            return dataRoot is null
                ? string.Empty
                : Path.Combine(dataRoot, "relauncher");
        }
    }

    internal async Task<LegacyMigrationView> RunAsync(
        string? source,
        bool apply,
        CancellationToken ct)
    {
        var root = string.IsNullOrWhiteSpace(source)
            ? DefaultSource
            : Path.GetFullPath(source);
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return LegacyMigrationView.Refused(
                SourceMissing,
                root.Length == 0
                    ? "No legacy relauncher root is available."
                    : $"No legacy relauncher root exists at '{root}'.",
                root);
        }

        var sourceDb = Path.Combine(root, "product.db");
        if (!File.Exists(sourceDb))
        {
            return LegacyMigrationView.Refused(
                SourceMissing,
                $"The legacy root '{root}' has no product.db.",
                root);
        }

        var target = _paths.Store;
        var rows = await ReadAsync(sourceDb, ct).ConfigureAwait(false);
        if (rows is null)
        {
            return LegacyMigrationView.Refused(
                SourceInvalid,
                $"The legacy database '{sourceDb}' has no compatible components table.",
                root);
        }

        if (!apply)
        {
            return new LegacyMigrationView(
                root,
                target,
                Succeeded: true,
                Applied: false,
                Found: rows.Count,
                Imported: 0,
                Skipped: 0,
                Kinds: CountKinds(rows),
                Modules: Path.Combine(root, "user-modules"),
                Backup: null,
                Error: null);
        }

        string? backup = null;
        if (File.Exists(target))
        {
            backup = $"{target}.legacy-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            try
            {
                File.Copy(target, backup, overwrite: false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return LegacyMigrationView.Refused(
                    BackupFailed,
                    $"Could not back up the current product database to '{backup}': {exception.Message}",
                    root);
            }
        }

        var imported = await CopyAsync(target, rows, ct).ConfigureAwait(false);
        return new LegacyMigrationView(
            root,
            target,
            Succeeded: true,
            Applied: true,
            Found: rows.Count,
            Imported: imported,
            Skipped: rows.Count - imported,
            Kinds: CountKinds(rows),
            Modules: Path.Combine(root, "user-modules"),
            Backup: backup,
            Error: null);
    }

    /// <summary>Reads every row before the target is touched, so a malformed source fails closed
    /// without leaving a half-imported database behind.</summary>
    private static async Task<IReadOnlyList<LegacyRow>?> ReadAsync(
        string path, CancellationToken ct)
    {
        try
        {
            await using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var check = connection.CreateCommand();
            check.CommandText =
                "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'components'";
            if (Convert.ToInt64(await check.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 0)
                return null;

            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT kind, id, type, json, revision FROM components ORDER BY kind, id";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var rows = new List<LegacyRow>();
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(new LegacyRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt32(4)));
            }
            return rows;
        }
        catch (Exception exception) when (exception is SqliteException or IOException)
        {
            return null;
        }
    }

    private static async Task<int> CopyAsync(
        string target, IReadOnlyList<LegacyRow> rows, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = target,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using (var schema = connection.CreateCommand())
        {
            schema.CommandText =
                """
                CREATE TABLE IF NOT EXISTS components(
                    kind TEXT NOT NULL,
                    id TEXT NOT NULL,
                    type TEXT NOT NULL,
                    json TEXT NOT NULL,
                    revision INTEGER NOT NULL CHECK(revision > 0),
                    PRIMARY KEY(kind, id))
                WITHOUT ROWID
                """;
            await schema.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        var imported = 0;
        foreach (var row in rows)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                """
                INSERT OR IGNORE INTO components(kind, id, type, json, revision)
                VALUES($kind, $id, $type, $json, $revision)
                """;
            insert.Parameters.AddWithValue("$kind", row.Kind);
            insert.Parameters.AddWithValue("$id", row.Id);
            insert.Parameters.AddWithValue("$type", row.Type);
            insert.Parameters.AddWithValue("$json", row.Json);
            insert.Parameters.AddWithValue("$revision", row.Revision);
            imported += await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return imported;
    }

    private static IReadOnlyList<LegacyKindCount> CountKinds(IReadOnlyList<LegacyRow> rows) =>
        rows.GroupBy(row => row.Kind, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new LegacyKindCount(group.Key, group.Count()))
            .ToArray();

    internal sealed record LegacyRow(string Kind, string Id, string Type, string Json, int Revision);
}

/// <summary>The result of inspecting or importing a legacy root.</summary>
internal sealed record LegacyMigrationView(
    string Source,
    string Target,
    bool Succeeded,
    bool Applied,
    int Found,
    int Imported,
    int Skipped,
    IReadOnlyList<LegacyKindCount> Kinds,
    string Modules,
    string? Backup,
    ProductError? Error)
{
    internal static LegacyMigrationView Refused(string code, string message, string source) =>
        new(
            source,
            string.Empty,
            Succeeded: false,
            Applied: false,
            0,
            0,
            0,
            [],
            string.Empty,
            null,
            new ProductError(code, message));
}

/// <summary>One component kind and how many legacy rows it holds.</summary>
internal sealed record LegacyKindCount(string Kind, int Count);

/// <summary>Imports the old `relauncher` component database into the current product store.</summary>
internal sealed class LegacyMigrationPlugin(LegacyMigrationService migration) : IPlugin
{
    internal static readonly PluginId Id = new("re.migrate");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<LegacyMigrationService>(_ => migration);
        builder.AddCommand<LegacyMigrateCommand, LegacyMigrateInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Input for inspecting or applying the legacy import.</summary>
public sealed record LegacyMigrateInput(
    [property: Option("--source", help: "The legacy relauncher root; defaults to RL_LEGACY_ROOT or the sibling relauncher data root.")]
    string? Source = null,
    [property: Flag("--yes", help: "Write the import; without it only a preview is produced.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Reads a legacy root, previews its components and optionally imports them.</summary>
[Command("re.platform/migrate.relauncher",
    Summary = "Import accounts and instance state from the old relauncher root",
    Description =
        "Reads the legacy components table and copies missing rows into the current product store. "
        + "The legacy tree and its contract-1 startup modules are left untouched. The command is a "
        + "preview unless --yes is passed.",
    Examples = new[] { "rl migrate relauncher", "rl migrate relauncher --yes" })]
internal sealed class LegacyMigrateCommand(LegacyMigrationService migration)
    : ICommand<LegacyMigrateInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        LegacyMigrateInput input, IExecutionContext context, CancellationToken ct)
    {
        var view = await migration.RunAsync(input.Source, input.Yes, ct).ConfigureAwait(false);
        if (!view.Succeeded)
            return ProductCommandResult.Failed(view.Error!);

        var fields = new List<ResultField>
        {
            new("Source", view.Source),
            new("Target", view.Target),
            new("Found", view.Found.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Imported", view.Imported.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Skipped", view.Skipped.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Kinds", string.Join(", ", view.Kinds.Select(kind => $"{kind.Kind}={kind.Count}"))),
            new("Modules", view.Modules),
        };
        if (view.Backup is not null)
            fields.Add(new ResultField("Backup", view.Backup));
        fields.Add(view.Applied
            ? new ResultField("Next", "rl status")
            : new ResultField("Consent", "Re-run with --yes to write these rows."));
        return new ProductCommandResult(true, fields, view);
    }
}
