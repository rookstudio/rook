using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Cli.App;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class LegacyRootImportTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-legacy-import-tests", Guid.NewGuid().ToString("n"));

    public LegacyRootImportTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                if (Directory.Exists(_root))
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(
                                 _root, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var info = new FileInfo(entry);
                            if (info.LinkTarget is not null)
                                File.Delete(entry);
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            TestDirectory.Delete(_root);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task PreviewWritesNothingAndReportsDetectedFilesSchemaAndPlannedBackup()
    {
        var paths = PathsFor("preview");
        var source = CreateLegacyRoot("preview-source", schemaVersion: 1);
        WriteText(Path.Combine(source, "settings.json"), "{\"theme\":\"dark\"}");
        WriteText(Path.Combine(source, "nested", "state.txt"), "state");
        // A sibling launcher tree is not part of the named source and must be ignored.
        WriteText(Path.Combine(Path.GetDirectoryName(source)!, "relauncher", "product.db"), "junk");
        var before = Snapshot(source);
        var command = new ProfileImportCommand(new LegacyRootImporter(paths));

        var result = await command.HandleAsync(
            new ProfileImportInput(From: source),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        result.Fields.Should().Contain(field => field.Label == "Files" && field.Value == "3");
        result.Fields.Should().Contain(field => field.Label == "Schema" && field.Value!.StartsWith("1"));
        result.Fields.Should().Contain(field => field.Label == "Database" && field.Value == "yes");
        result.Fields.Should().Contain(field => field.Label == "Backup");
        result.Fields.Should().Contain(field => field.Label == "Consent");
        var preview = result.Payload.Should().BeOfType<ProfileImportPayload>().Subject;
        preview.Files.Should().Be(3);
        preview.HasDatabase.Should().BeTrue();
        preview.Consent.Should().Contain("--yes");
        result.Fields.Where(field => field.Label == "File")
            .Should().NotContain(field => field.Value!.Contains("relauncher"));
        Directory.Exists(paths.Data).Should().BeFalse();
        Directory.GetFiles(_root, "legacy-root-*.tar.gz", SearchOption.AllDirectories)
            .Should().BeEmpty();
        Snapshot(source).Should().Equal(before);
    }

    [Fact]
    public async Task ImportWritesVerifiedBackupStagesRestoreAndLeavesTheOldTreeUnchanged()
    {
        var paths = PathsFor("import");
        var source = CreateLegacyRoot("import-source", schemaVersion: 1);
        WriteText(Path.Combine(source, "settings.json"), "{\"theme\":\"dark\"}");
        WriteText(Path.Combine(source, "nested", "state.txt"), "state");
        var before = Snapshot(source);
        var backupOut = Path.Combine(_root, "import-backup");
        var command = new ProfileImportCommand(new LegacyRootImporter(paths));

        var result = await command.HandleAsync(
            new ProfileImportInput(From: source, BackupOut: backupOut, Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var archive = result.Fields.Single(field => field.Label == "Backup").Value!;
        var sidecar = result.Fields.Single(field => field.Label == "Checksum").Value!;
        var hash = result.Fields.Single(field => field.Label == "Sha256").Value!;
        File.Exists(archive).Should().BeTrue();
        File.Exists(sidecar).Should().BeTrue();
        Path.GetDirectoryName(archive).Should().Be(backupOut);
        Path.GetExtension(archive).Should().Be(".gz");
        hash.Should().HaveLength(64);
        var declared = File.ReadAllText(sidecar).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        declared.Should().BeEquivalentTo(hash);
        var imported = result.Payload.Should().BeOfType<ProfileImportPayload>().Subject;
        imported.Archive.Should().Be(archive);
        imported.Sha256.Should().Be(hash);
        imported.DatabaseStaged.Should().BeTrue();

        var manifest = LegacyRootBackup.Verify(archive, sidecar);
        manifest.Format.Should().Be(LegacyRootImporter.BackupFormat);
        manifest.Database.Should().BeTrue();
        manifest.Files.Should().Contain(file => file.Path == "product.db" && file.Database);
        manifest.Files.Should().Contain(file => file.Path == "settings.json" && !file.Database);

        Snapshot(source).Should().Equal(before, "the legacy root is read-only throughout");
        File.Exists(Path.Combine(paths.Data, "product.db")).Should().BeFalse();
        File.Exists(paths.Store + ProductStoreRestore.PendingSuffix).Should().BeTrue();
        File.ReadAllText(Path.Combine(paths.Data, "settings.json")).Should().Be("{\"theme\":\"dark\"}");
        File.ReadAllText(Path.Combine(paths.Data, "nested", "state.txt")).Should().Be("state");

        // Simulate the next launcher start adopting the staged database.
        ProductStoreRestore.AdoptPending(paths.Store);
        var store = new SqliteAppStore(paths.Store);
        var value = await store.GetAsync<string>(new EntityRef("test", "one"));
        value.Should().Be("legacy-value");
    }

    [Fact]
    public async Task SchemaZeroCopyIsUpgradedOnlyInTheStagedTarget()
    {
        var paths = PathsFor("schema-zero");
        var source = CreateLegacyRoot("schema-zero-source", schemaVersion: 0);
        var before = Snapshot(source);
        WriteText(Path.Combine(source, "note.txt"), "hello");
        before = Snapshot(source);

        var result = new LegacyRootImporter(paths).Import(
            source, Path.Combine(_root, "schema-zero-backup"), CancellationToken.None);

        result.DatabaseStaged.Should().BeTrue();
        result.Schema.Should().Be("0");
        QueryUserVersion(Path.Combine(source, "product.db")).Should().Be(0);
        var pending = paths.Store + ProductStoreRestore.PendingSuffix;
        QueryUserVersion(pending).Should().Be(1);
        Snapshot(source).Should().Equal(before);
        File.Exists(Path.Combine(paths.Data, "product.db")).Should().BeFalse();

        ProductStoreRestore.AdoptPending(paths.Store);
        QueryUserVersion(paths.Store).Should().Be(1);
        var store = new SqliteAppStore(paths.Store);
        (await store.GetAsync<string>(new EntityRef("test", "one")))
            .Should().Be("legacy-value");
    }

    [Fact]
    public async Task FutureAndCorruptDatabasesAreRefusedWithoutTouchingEitherTree()
    {
        var paths = PathsFor("refusals");
        var importer = new LegacyRootImporter(paths);
        var future = CreateLegacyRoot("future-source", schemaVersion: 2);
        var futureBefore = Snapshot(future);
        var backupOut = Path.Combine(_root, "future-backup");

        var schemaError = FluentActions.Invoking(
                () => importer.Import(future, backupOut, CancellationToken.None))
            .Should().Throw<LegacyRootImportException>();
        schemaError.Which.Code.Should().Be(LegacyRootImportErrorCodes.Schema);
        Snapshot(future).Should().Equal(futureBefore);
        Directory.Exists(backupOut).Should().BeFalse();
        Directory.Exists(paths.Data).Should().BeFalse();

        var corrupt = Path.Combine(_root, "corrupt-source");
        Directory.CreateDirectory(corrupt);
        WriteText(Path.Combine(corrupt, "product.db"), "not a sqlite database");
        var corruptBefore = Snapshot(corrupt);

        var corruptError = FluentActions.Invoking(
                () => importer.Import(corrupt, Path.Combine(_root, "corrupt-backup"),
                    CancellationToken.None))
            .Should().Throw<LegacyRootImportException>();
        corruptError.Which.Code.Should().Be(LegacyRootImportErrorCodes.Corrupt);
        Snapshot(corrupt).Should().Equal(corruptBefore);
        Directory.Exists(paths.Data).Should().BeFalse();
    }

    [Fact]
    public async Task NonEmptyTargetRefusesAndLeavesTheSourceAndTargetUntouched()
    {
        var paths = PathsFor("non-empty");
        Directory.CreateDirectory(paths.Data);
        var existing = new SqliteAppStore(paths.Store);
        await existing.SetAsync(new EntityRef("test", "existing"), "already-here");
        var source = CreateLegacyRoot("non-empty-source", schemaVersion: 1);
        var before = Snapshot(source);
        var backupOut = Path.Combine(_root, "non-empty-backup");

        var error = FluentActions.Invoking(
                () => new LegacyRootImporter(paths).Import(
                    source, backupOut, CancellationToken.None))
            .Should().Throw<LegacyRootImportException>();

        error.Which.Code.Should().Be(LegacyRootImportErrorCodes.TargetNotEmpty);
        Snapshot(source).Should().Equal(before);
        Directory.Exists(backupOut).Should().BeFalse();
        (await existing.GetAsync<string>(new EntityRef("test", "existing")))
            .Should().Be("already-here");
        File.Exists(paths.Store + ProductStoreRestore.PendingSuffix).Should().BeFalse();
    }

    [Fact]
    public void TamperedBackupFailsVerificationBeforeAnyTargetWrite()
    {
        var paths = PathsFor("tampered");
        var source = CreateLegacyRoot("tampered-source", schemaVersion: 1);
        WriteText(Path.Combine(source, "settings.json"), "{}");
        var plan = new LegacyRootImporter(paths).Inspect(
            source, Path.Combine(_root, "tampered-backup"));
        var backup = LegacyRootBackup.Write(plan, paths, CancellationToken.None);

        using (var stream = new FileStream(backup.Archive, FileMode.Open, FileAccess.ReadWrite))
            stream.SetLength(Math.Max(0, stream.Length - 4));
        // Keep the sidecar honest about the tampered archive's own bytes so the archive content
        // check is what refuses it.
        File.WriteAllText(
            backup.ChecksumPath,
            $"{LegacyRootImporter.HashFile(backup.Archive)}  {Path.GetFileName(backup.Archive)}\n");

        var action = () => LegacyRootBackup.Verify(backup.Archive, backup.ChecksumPath);
        action.Should().Throw<LegacyRootImportException>()
            .Which.Code.Should().Be(LegacyRootImportErrorCodes.Verify);
        Directory.Exists(paths.Data).Should().BeFalse();
        File.Exists(paths.Store + ProductStoreRestore.PendingSuffix).Should().BeFalse();
    }

    [Fact]
    public async Task BackupOutsideTheSourceAndOverlappingRootsAreRefused()
    {
        var paths = PathsFor("overlap");
        var source = CreateLegacyRoot("overlap-source", schemaVersion: 1);
        var inside = Path.Combine(source, "backup-inside");
        var importer = new LegacyRootImporter(paths);

        var overlap = () => importer.Inspect(source, inside);
        overlap.Should().Throw<LegacyRootImportException>()
            .Which.Code.Should().Be(LegacyRootImportErrorCodes.Overlap);

        var sourceInsideActive = Path.Combine(paths.Data, "legacy");
        Directory.CreateDirectory(sourceInsideActive);
        var active = () => importer.Inspect(sourceInsideActive);
        active.Should().Throw<LegacyRootImportException>()
            .Which.Code.Should().Be(LegacyRootImportErrorCodes.Overlap);
    }

    private ProductPaths PathsFor(string name) =>
        new(
            Path.Combine(_root, name, "data"),
            Path.Combine(_root, name, "config"),
            Path.Combine(_root, name, "cache"));

    private string CreateLegacyRoot(string name, int schemaVersion)
    {
        var source = Path.Combine(_root, name);
        Directory.CreateDirectory(source);
        var database = Path.Combine(source, "product.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        connection.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                CREATE TABLE components(
                    kind TEXT NOT NULL,
                    id TEXT NOT NULL,
                    type TEXT NOT NULL,
                    json TEXT NOT NULL,
                    revision INTEGER NOT NULL CHECK(revision > 0),
                    PRIMARY KEY(kind, id)) WITHOUT ROWID;
                CREATE INDEX components_type ON components(type, kind, id);
                INSERT INTO components(kind, id, type, json, revision)
                    VALUES ('test', 'one', 'System.String', '"legacy-value"', 1);
                """;
            command.ExecuteNonQuery();
        }
        using (var version = connection.CreateCommand())
        {
            version.CommandText = $"PRAGMA user_version = {schemaVersion};";
            version.ExecuteNonQuery();
        }
        return source;
    }

    private static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static Dictionary<string, string> Snapshot(string root)
    {
        var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            using var stream = File.OpenRead(path);
            snapshot[relative] = Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        return snapshot;
    }

    private static int QueryUserVersion(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
