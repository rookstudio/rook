using FluentAssertions;
using Microsoft.Data.Sqlite;
using Re.Platform.Local;

namespace Re.Platform.Local.Tests;

/// <summary>Restore staging is a data-integrity boundary: the staged file must be a complete store
/// (including committed WAL rows), not merely a file whose user_version says 1.</summary>
public sealed class ProductStoreRestoreTests
{
    [Fact]
    public void AVersionOneFileWithoutTheComponentsTableIsRefused()
    {
        var root = NewRoot();
        var decoy = Path.Combine(root, "decoy.db");
        using (var connection = new SqliteConnection($"Data Source={decoy};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE decoy(x); PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }

        var target = Path.Combine(root, "product.db");
        var stage = () => ProductStoreRestore.Stage(decoy, target);

        stage.Should().Throw<InvalidOperationException>().WithMessage("*components*");
        File.Exists(target + ProductStoreRestore.PendingSuffix).Should().BeFalse();
    }

    [Fact]
    public void StagingCapturesCommittedWalRows()
    {
        var root = NewRoot();
        var source = Path.Combine(root, "source.db");
        _ = new SqliteAppStore(source);

        using var writer = new SqliteConnection(
            $"Data Source={source};Mode=ReadWrite;Pooling=False");
        writer.Open();
        using (var command = writer.CreateCommand())
        {
            command.CommandText =
                "PRAGMA journal_mode=WAL;" +
                "INSERT INTO components(kind, id, type, json, revision) " +
                "VALUES('test.profile', 'first', 'first-row', '{}', 1);" +
                "INSERT INTO components(kind, id, type, json, revision) " +
                "VALUES('test.profile', 'second', 'wal-row', '{}', 1);";
            command.ExecuteNonQuery();
        }

        var target = Path.Combine(root, "product.db");
        ProductStoreRestore.Stage(source, target);
        ProductStoreRestore.AdoptPending(target);

        using var check = new SqliteConnection(
            $"Data Source={target};Mode=ReadOnly;Pooling=False");
        check.Open();
        using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM components;";
        Convert.ToInt64(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)
            .Should().Be(2, "a copy of the main database alone would lose the WAL row");
    }

    private static string NewRoot()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "re-restore-" + Guid.NewGuid().ToString("n"));
        System.IO.Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void APendingSymlinkIsRefusedRatherThanAdopted()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = NewRoot();
        var database = Path.Combine(root, "product.db");
        var outside = Path.Combine(root, "outside.db");
        var pending = database + ProductStoreRestore.PendingSuffix;
        using (var connection = new SqliteConnection($"Data Source={outside}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }
        File.CreateSymbolicLink(pending, outside);

        var adopt = () => ProductStoreRestore.AdoptPending(database);

        adopt.Should().Throw<InvalidOperationException>();
        new FileInfo(pending).LinkTarget.Should().NotBeNull();
        File.Exists(database).Should().BeFalse();
    }
}
