using FluentAssertions;
using Microsoft.Data.Sqlite;
using Re.Cli.App;
using Re.Platform.Local;

namespace Re.Cli.Tests;

public sealed class LegacyMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-legacy-migration", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ImportsOnlyMissingComponentRowsAndKeepsTheSource()
    {
        var legacy = Path.Combine(_root, "relauncher");
        Directory.CreateDirectory(legacy);
        var source = Path.Combine(legacy, "product.db");
        await CreateAsync(source,
            ("account", "offline:player", "Re.Accounts.Account", "{\"Username\":\"player\"}"),
            ("eco:minecraft/instance", "one", "Re.Host.StoredComponent", "{\"Name\":\"One\"}"));
        var paths = new ProductPaths(
            Path.Combine(_root, "data"),
            Path.Combine(_root, "config"),
            Path.Combine(_root, "cache"));
        var migration = new LegacyMigrationService(paths);

        var preview = await migration.RunAsync(legacy, apply: false, default);

        preview.Succeeded.Should().BeTrue();
        preview.Applied.Should().BeFalse();
        preview.Found.Should().Be(2);
        preview.Imported.Should().Be(0);
        File.Exists(paths.Store).Should().BeFalse();

        var applied = await migration.RunAsync(legacy, apply: true, default);

        applied.Succeeded.Should().BeTrue();
        applied.Applied.Should().BeTrue();
        applied.Imported.Should().Be(2);
        applied.Backup.Should().BeNull("a fresh target has no durable state to preserve");
        applied.Kinds.Select(kind => kind.Kind).Should()
            .BeEquivalentTo("account", "eco:minecraft/instance");
        (await CountAsync(source)).Should().Be(2, "the legacy tree is never modified");
        (await CountAsync(paths.Store)).Should().Be(2);

        var again = await migration.RunAsync(legacy, apply: true, default);

        again.Imported.Should().Be(0);
        again.Skipped.Should().Be(2);
        again.Backup.Should().NotBeNull("the existing target is backed up before a merge");
        (await CountAsync(paths.Store)).Should().Be(2);
    }

    [Fact]
    public async Task RefusesAMissingLegacyRootWithoutCreatingTheTarget()
    {
        var paths = new ProductPaths(
            Path.Combine(_root, "data"),
            Path.Combine(_root, "config"),
            Path.Combine(_root, "cache"));
        var result = await new LegacyMigrationService(paths).RunAsync(
            Path.Combine(_root, "absent"), apply: true, default);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(LegacyMigrationService.SourceMissing);
        File.Exists(paths.Store).Should().BeFalse();
    }

    private static async Task CreateAsync(
        string path, params (string Kind, string Id, string Type, string Json)[] rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString());
        await connection.OpenAsync();
        await using (var schema = connection.CreateCommand())
        {
            schema.CommandText =
                """
                CREATE TABLE components(
                    kind TEXT NOT NULL,
                    id TEXT NOT NULL,
                    type TEXT NOT NULL,
                    json TEXT NOT NULL,
                    revision INTEGER NOT NULL CHECK(revision > 0),
                    PRIMARY KEY(kind, id))
                WITHOUT ROWID
                """;
            await schema.ExecuteNonQueryAsync();
        }
        foreach (var row in rows)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText =
                "INSERT INTO components(kind, id, type, json, revision) VALUES($kind, $id, $type, $json, 1)";
            insert.Parameters.AddWithValue("$kind", row.Kind);
            insert.Parameters.AddWithValue("$id", row.Id);
            insert.Parameters.AddWithValue("$type", row.Type);
            insert.Parameters.AddWithValue("$json", row.Json);
            await insert.ExecuteNonQueryAsync();
        }
    }

    private static async Task<long> CountAsync(string path)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM components";
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
