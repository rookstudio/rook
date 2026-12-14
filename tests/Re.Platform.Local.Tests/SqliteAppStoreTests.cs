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
    public async Task AtomicInsertAndUpdateDoNotLoseConcurrentStores()
    {
        var entity = new EntityRef("test.profile", "atomic");
        var adds = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(index => Store().TryAddAsync(
                entity,
                new Profile($"writer-{index}", 0))));

        adds.Count(result => result.Written).Should().Be(1);
        var created = await Store().GetAsync<Profile>(entity);
        created.Should().NotBeNull();

        await Task.WhenAll(
            Enumerable.Range(0, 12).Select(_ => Store().UpdateAsync<Profile>(
                entity,
                current => current with { Revision = current.Revision + 1 })));

        var final = await Store().GetAsync<Profile>(entity);
        final!.Revision.Should().Be(12);
    }

    [Fact]
    public async Task FreshDatabaseIsCreatedAtSupportedSchema()
    {
        var path = Path.Combine(_root, "product.db");

        var store = new SqliteAppStore(path);
        await store.SetAsync(new EntityRef("test.profile", "first"), new Profile("alpha", 1));

        ReadVersion(path).Should().Be(1);
        HasIndex(path, "components_type").Should().BeTrue();
        File.Exists($"{path}.bak-v0").Should().BeFalse();
        File.Exists($"{path}.bak-v1").Should().BeFalse();

        _ = new SqliteAppStore(path);
        (await Store().GetAsync<Profile>(new EntityRef("test.profile", "first")))
            .Should().Be(new Profile("alpha", 1));
    }

    [Fact]
    public async Task ReopeningCurrentSchemaCreatesOneDailySnapshot()
    {
        var path = Path.Combine(_root, "product.db");
        var store = new SqliteAppStore(path);
        await store.SetAsync(new EntityRef("test.profile", "first"), new Profile("alpha", 1));
        var backups = path + ".backups";
        Directory.Exists(backups).Should().BeFalse("a fresh database has no state to snapshot");

        var second = new SqliteAppStore(path);
        Directory.Exists(backups).Should().BeFalse(
            "opening for a read must not write a daily snapshot");

        await second.SetAsync(new EntityRef("test.profile", "second"), new Profile("beta", 2));

        var files = Directory.GetFiles(backups, "product-*.db");
        files.Should().ContainSingle();
        ReadVersion(files[0]).Should().Be(1);
        RowCount(files[0]).Should().Be(1, "the snapshot precedes the first write");

        _ = new SqliteAppStore(path);
        Directory.GetFiles(backups, "product-*.db").Should().ContainSingle();

        if (OperatingSystem.IsLinux())
        {
            File.GetUnixFileMode(files[0]).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(backups).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void DailySnapshotsRetainTheNewestSeven()
    {
        var path = Path.Combine(_root, "product.db");
        _ = new SqliteAppStore(path);
        var directory = path + ".backups";
        Directory.CreateDirectory(directory);
        for (var day = 1; day <= 8; day++)
            File.WriteAllText(Path.Combine(directory, $"product-202601{day:00}.db"), "old");

        using var source = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
        source.Open();
        ProductStoreBackup.CreateIfDue(path, source, DateTimeOffset.Parse(
            "2026-02-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

        var files = Directory.GetFiles(directory, "product-*.db")
            .Select(Path.GetFileName)
            .Order()
            .ToArray();
        files.Should().HaveCount(7);
        files.Should().NotContain("product-20260101.db");
        files.Should().Contain("product-20260201.db");
    }

    [Fact]
    public void ExistingSchemaZeroIsRefusedWithoutModification()
    {
        var path = Path.Combine(_root, "product.db");
        CreateLegacyDatabase(path);
        var before = ReadAllBytesShared(path);

        var act = () => new SqliteAppStore(path);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*does not migrate old databases*");
        ReadVersion(path).Should().Be(0);
        RowCount(path).Should().Be(1);
        ReadAllBytesShared(path).Should().Equal(before);
    }

    [Fact]
    public void ExistingEmptyFileIsRefusedWithoutModification()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "product.db");
        File.WriteAllBytes(path, []);

        var act = () => new SqliteAppStore(path);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*does not migrate old databases*");
        new FileInfo(path).Length.Should().Be(0);
        File.Exists($"{path}.bak-v0").Should().BeFalse();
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
        SqliteConnection.ClearAllPools();
        var before = ReadAllBytesShared(path);

        var act = () => new SqliteAppStore(path);

        var error = act.Should().Throw<InvalidOperationException>().Which;
        error.Message.Should()
            .Contain(path)
            .And.Contain("schema 99")
            .And.Contain("supported schema 1")
            .And.Contain("intact")
            .And.Contain("was not modified")
            .And.Contain($"mv '{path}'");
        ReadVersion(path).Should().Be(99);
        ReadAllBytesShared(path).Should().Equal(before);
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

    [Fact]
    public void Inspect_AbsentFile_ReportsAbsenceAndCreatesNothing()
    {
        var path = Path.Combine(_root, "product.db");

        var inspection = SqliteAppStore.Inspect(path);

        inspection.Exists.Should().BeFalse();
        inspection.UserVersion.Should().BeNull();
        inspection.SupportedVersion.Should().Be(1);
        inspection.Integrity.Should().Be(ProductStoreIntegrity.NotChecked);
        inspection.Message.Should().Contain("No product database").And.Contain(path);
        File.Exists(path).Should().BeFalse();
        Directory.Exists(_root).Should().BeFalse();
    }

    [Fact]
    public async Task Inspect_InitializedStore_ReportsSchemaAndIntegrity()
    {
        var path = Path.Combine(_root, "product.db");
        await Store().SetAsync(new EntityRef("test.profile", "first"), new Profile("alpha", 1));

        var inspection = SqliteAppStore.Inspect(path);

        inspection.Exists.Should().BeTrue();
        inspection.UserVersion.Should().Be(1);
        inspection.SupportedVersion.Should().Be(1);
        inspection.Integrity.Should().Be(ProductStoreIntegrity.Ok);
        inspection.Message.Should().Contain(path).And.Contain("passed an integrity check");
    }

    [Fact]
    public void Inspect_UninitializedStore_ReportsNoMigrationPath()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "product.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
        }

        var inspection = SqliteAppStore.Inspect(path);

        inspection.Exists.Should().BeTrue();
        inspection.UserVersion.Should().Be(0);
        inspection.Integrity.Should().Be(ProductStoreIntegrity.Ok);
        inspection.Message.Should().Contain("without a schema version")
            .And.Contain("does not migrate");
    }

    [Fact]
    public void Inspect_FutureSchema_ReportsRefusalDetails()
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

        var inspection = SqliteAppStore.Inspect(path);

        inspection.Exists.Should().BeTrue();
        inspection.UserVersion.Should().Be(99);
        inspection.SupportedVersion.Should().Be(1);
        inspection.Integrity.Should().Be(ProductStoreIntegrity.Ok);
        inspection.Message.Should()
            .Contain(path)
            .And.Contain("newer than supported schema 1")
            .And.Contain("intact")
            .And.Contain($"{path}.bak-v99");
    }

    [Fact]
    public void Inspect_DamagedFile_ReportsDamageWithoutModification()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "product.db");
        File.WriteAllText(path, "not a database");
        var before = ReadAllBytesShared(path);

        var inspection = SqliteAppStore.Inspect(path);

        inspection.Exists.Should().BeTrue();
        inspection.UserVersion.Should().BeNull();
        inspection.Integrity.Should().Be(ProductStoreIntegrity.Unreadable);
        inspection.Message.Should().Contain("could not be read").And.Contain(path).And.Contain("mv ");
        ReadAllBytesShared(path).Should().Equal(before);
    }

    [Fact]
    public void ASymlinkedDatabaseIsRefusedWithoutTouchingItsTarget()
    {
        if (!OperatingSystem.IsLinux())
            return;
        Directory.CreateDirectory(_root);
        var victim = Path.Combine(_root, "victim.db");
        File.WriteAllText(victim, "keep");
        var path = Path.Combine(_root, "product.db");
        File.CreateSymbolicLink(path, victim);

        var open = () => new SqliteAppStore(path);

        open.Should().Throw<InvalidOperationException>().WithMessage("*symbolic link*");
        File.ReadAllText(victim).Should().Be("keep");
    }

    [Fact]
    public void NewDatabaseAndDirectoryArePrivateOnLinux()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var directory = Path.Combine(_root, "private");
        var path = Path.Combine(directory, "product.db");

        _ = new SqliteAppStore(path);

        File.GetUnixFileMode(directory).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.GetUnixFileMode(path).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Fact]
    public async Task TryAddWinsExactlyOnceAcrossIndependentConnections()
    {
        var entity = new EntityRef("test.profile", "race");
        var writers = Enumerable.Range(0, 4).Select(_ => Store()).ToArray();

        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(index =>
            writers[index % writers.Length].TryAddAsync(
                entity,
                new Profile($"writer-{index}", index))));

        results.Count(result => result.Written).Should().Be(1);
        results.Count(result => result.Status == StoreWriteStatus.AlreadyExists).Should().Be(39);
        (await Store().GetAsync<Profile>(entity)).Should().NotBeNull();
    }

    [Fact]
    public async Task UpdateIsAtomicAcrossIndependentConnections()
    {
        var entity = new EntityRef("test.profile", "counter");
        await Store().SetAsync(entity, new Profile("counter", 0));
        var writers = Enumerable.Range(0, 4).Select(_ => Store()).ToArray();

        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(index =>
            writers[index % writers.Length].UpdateAsync<Profile>(
                entity,
                current => new Profile(current.Name, current.Revision + 1))));

        results.Should().OnlyContain(result => result.Written);
        results.Select(result => result.Revision).Should().BeEquivalentTo(
            Enumerable.Range(2, 40).Select(value => (long)value));
        (await Store().GetAsync<Profile>(entity)).Should().Be(new Profile("counter", 40));
    }

    [Fact]
    public async Task AtomicWritesReportMissingAndMistypedAddresses()
    {
        var entity = new EntityRef("test.profile", "typed");
        var store = Store();
        await store.SetAsync(entity, new Profile("alpha", 1));

        (await store.UpdateAsync<Other>(entity, value => value))
            .Status.Should().Be(StoreWriteStatus.TypeMismatch);
        (await store.TryAddAsync(entity, new Other("replacement")))
            .Status.Should().Be(StoreWriteStatus.AlreadyExists);
        (await store.UpdateAsync(
                new EntityRef("test.profile", "absent"),
                (Profile value) => value))
            .Status.Should().Be(StoreWriteStatus.Missing);
        (await store.GetAsync<Profile>(entity)).Should().Be(new Profile("alpha", 1));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
            TestDirectory.Delete(_root);
    }

    private SqliteAppStore Store() =>
        new(Path.Combine(_root, "product.db"));

    private static void CreateLegacyDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE components(
                kind     TEXT NOT NULL,
                id       TEXT NOT NULL,
                type     TEXT NOT NULL,
                json     TEXT NOT NULL,
                revision INTEGER NOT NULL CHECK(revision > 0),
                PRIMARY KEY(kind, id)) WITHOUT ROWID;
            INSERT INTO components(kind, id, type, json, revision)
            VALUES(
                'legacy.profile',
                'old',
                'Re.Platform.Local.Tests.SqliteAppStoreTests+Profile',
                '{"Name":"legacy","Revision":7}',
                3);
            PRAGMA user_version=0;
            """;
        command.ExecuteNonQuery();
    }

    private static byte[] ReadAllBytesShared(string path)
    {
        // Windows enforces the share mode of every open handle; the store keeps its SQLite
        // connection open while the test compares the bytes it did not modify.
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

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

    private static long RowCount(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM components";
        return Convert.ToInt64(
            command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool HasIndex(string path, string name)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = $name";
        command.Parameters.AddWithValue("$name", name);
        return Convert.ToInt64(
            command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    public sealed record Profile(string Name, int Revision);

    public sealed record Other(string Value);
}
