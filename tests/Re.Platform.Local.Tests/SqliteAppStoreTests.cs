using FluentAssertions;
using Microsoft.Data.Sqlite;
using Re.Abi;

namespace Re.Platform.Local.Tests;

public sealed class SqliteAppStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"re-platform-local-{Guid.NewGuid():N}");

    [Fact]
    public async Task ValueSurvivesStoreRestart()
    {
        var entity = new EntityRef("test.profile", "first");
        var first = Store();
        await first.SetAsync(entity, new Profile("alpha", 1));

        var second = Store();

        (await second.GetAsync<Profile>(entity)).Should().Be(new Profile("alpha", 1));
    }

    [Fact]
    public async Task AssemblyQualifiedRowsSurviveUpgrade()
    {
        var entity = new EntityRef("test.profile", "upgraded");
        var path = Path.Combine(_root, "product.db");
        var store = new SqliteAppStore(path);
        await store.SetAsync(entity, new Profile("kept", 7));

        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE components SET type = $type WHERE kind = $kind AND id = $id;"
                + "PRAGMA user_version=1;";
            command.Parameters.AddWithValue("$type", typeof(Profile).AssemblyQualifiedName!);
            command.Parameters.AddWithValue("$kind", entity.Kind);
            command.Parameters.AddWithValue("$id", entity.Id);
            command.ExecuteNonQuery();
        }

        var upgraded = new SqliteAppStore(path);

        (await upgraded.GetAsync<Profile>(entity)).Should().Be(new Profile("kept", 7));
        ReadVersion(path).Should().Be(2);
    }

    [Fact]
    public async Task MistypedReadReturnsNullAndReplacementChangesType()
    {
        var entity = new EntityRef("test.profile", "first");
        var store = Store();
        await store.SetAsync(entity, new Profile("alpha", 1));

        (await store.GetAsync<Other>(entity)).Should().BeNull();

        await store.SetAsync(entity, new Other("replacement"));
        (await store.GetAsync<Profile>(entity)).Should().BeNull();
        (await store.GetAsync<Other>(entity)).Should().Be(new Other("replacement"));
    }

    [Fact]
    public async Task QueryFiltersByExactTypeAndOrdersAddresses()
    {
        var store = Store();
        await store.SetAsync(new EntityRef("z", "2"), new Profile("second", 2));
        await store.SetAsync(new EntityRef("a", "1"), new Profile("first", 1));
        await store.SetAsync(new EntityRef("a", "other"), new Other("ignored"));

        var rows = await store.QueryAsync<Profile>().ToListAsync();

        rows.Select(row => row.Entity).Should().Equal(
            new EntityRef("a", "1"),
            new EntityRef("z", "2"));
        rows.Select(row => row.Value).Should().Equal(
            new Profile("first", 1),
            new Profile("second", 2));
    }

    [Fact]
    public async Task DeleteReportsWhetherAnAddressExisted()
    {
        var entity = new EntityRef("test.profile", "first");
        var store = Store();
        await store.SetAsync(entity, new Profile("alpha", 1));

        (await store.DeleteAsync<Other>(entity)).Should().BeTrue();
        (await store.DeleteAsync<Profile>(entity)).Should().BeFalse();
        (await store.GetAsync<Profile>(entity)).Should().BeNull();
    }

    [Fact]
    public async Task IndependentConnectionsCanWriteWithoutLosingRows()
    {
        var first = Store();
        var second = Store();

        var writes = Enumerable.Range(0, 50).SelectMany(index => new[]
        {
            first.SetAsync(
                new EntityRef("first", index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Profile($"first-{index}", index)),
            second.SetAsync(
                new EntityRef("second", index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Profile($"second-{index}", index)),
        });
        await Task.WhenAll(writes);

        var rows = await Store().QueryAsync<Profile>().ToListAsync();
        rows.Should().HaveCount(100);
    }

    [Fact]
    public void FutureSchemaIsRefusedWithoutModification()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "product.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version=99";
            command.ExecuteNonQuery();
        }

        var act = () => new SqliteAppStore(path);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*newer than supported*");
        ReadVersion(path).Should().Be(99);
    }

    [Fact]
    public void CorruptVersionedSchemaIsRefused()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "product.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE wrong(value TEXT); PRAGMA user_version=1";
            command.ExecuteNonQuery();
        }

        var act = () => new SqliteAppStore(path);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Product database schema is invalid.");
    }

    [Fact]
    public void InspectHealth_AbsentFile_IsAbsentAndCreatesNothing()
    {
        var path = Path.Combine(_root, "product.db");

        SqliteAppStore.InspectHealth(path).Should().Be(ProductStoreHealth.Absent);
        File.Exists(path).Should().BeFalse();
        Directory.Exists(_root).Should().BeFalse();
    }

    [Fact]
    public async Task InspectHealth_InitializedStore_IsOkWithoutOpeningReadWrite()
    {
        var path = Path.Combine(_root, "product.db");
        await Store().SetAsync(new EntityRef("test.profile", "first"), new Profile("alpha", 1));
        SqliteConnection.ClearAllPools();

        SqliteAppStore.InspectHealth(path).Should().Be(ProductStoreHealth.Ok);
    }

    [Fact]
    public void InspectHealth_FutureSchema_IsSchemaUnsupported()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "product.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version=99";
            command.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        SqliteAppStore.InspectHealth(path).Should().Be(ProductStoreHealth.SchemaUnsupported);
    }

    [Fact]
    public void InspectHealth_UninitializedFile_IsUnreadable()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "product.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version=0";
            command.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        SqliteAppStore.InspectHealth(path).Should().Be(ProductStoreHealth.Unreadable);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private SqliteAppStore Store() =>
        new(Path.Combine(_root, "product.db"));

    private static int ReadVersion(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(
            command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    public sealed record Profile(string Name, int Revision);

    public sealed record Other(string Value);
}
