using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Cli.App;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.Tests;

/// <summary>The backup command owns the difference between durable user data and reinstallable
/// launcher trees. A game classifies its own content; these tests pin the platform boundary,
/// automatic local/remote handling, and fail-closed provider behavior.</summary>
public sealed class BackupTests
{
    [Fact]
    public async Task CreatesAnArchiveOfDurableDataInFilesMode()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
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

            var result = await Service(paths).CreateAsync(
                Path.Combine(root, "backups"), "files", CancellationToken.None);

            File.Exists(result.Archive).Should().BeTrue();
            File.Exists(result.Archive + ".sha256").Should().BeTrue();
            var names = await EntriesAsync(result.Archive);
            names.Should().Contain("rook/game-data/library/mod.pak");
            names.Should().Contain("rook/user-modules/game-data/module.json");
            names.Should().Contain("rook/product.db");
            names.Should().Contain("rook/cli/rl");
            names.Should().NotContain("rook/cli.previous/rl");
            names.Should().Contain("backup-manifest.json");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task PreviewDoesNotWriteTheArchive()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            Directory.CreateDirectory(paths.Data);
            File.WriteAllText(Path.Combine(paths.Data, "state.txt"), "state");
            var output = Path.Combine(root, "backups");
            var preview = await Service(paths).PreviewAsync(output, "files", CancellationToken.None);

            preview.Files.Should().Be(1);
            Directory.Exists(output).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RecipeKeepsMetadataAndDropsUnclaimedContent()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            var profile = Path.Combine(paths.Data, "game-data", "profiles", "default");
            var library = Path.Combine(paths.Data, "game-data", "library");
            var modules = Path.Combine(paths.Data, "user-modules", "game-data");
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(library);
            Directory.CreateDirectory(modules);
            File.WriteAllText(
                Path.Combine(profile, "profile.json"),
                """{"mods":[{"name":"Mod","modIoModId":1}]}""");
            File.WriteAllText(Path.Combine(library, "mod.pak"), "large");
            File.WriteAllText(Path.Combine(modules, "Re.Module.GameData.dll"), "binary");
            File.WriteAllText(Path.Combine(modules, "module.json"), "{}");

            var result = await Service(paths).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            result.Mode.Should().Be("recipe");
            result.Archive.Should().Contain("rook-recipe-");
            result.OmissionCount.Should().Be(2);
            var names = await EntriesAsync(result.Archive);
            names.Should().Contain("rook/game-data/profiles/default/profile.json");
            names.Should().Contain("rook/user-modules/game-data/module.json");
            names.Should().NotContain("rook/game-data/library/mod.pak");
            names.Should().NotContain("rook/user-modules/game-data/Re.Module.GameData.dll");
            names.Should().NotContain("rook/cli/");
            names.Should().NotContain("rook/app/");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RecipeBundlesLocalContentAndRecordsVerifiedRemoteContent()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            var game = Path.Combine(paths.Data, "game");
            Directory.CreateDirectory(Path.Combine(game, "library"));
            var local = Path.Combine(game, "library", "local.pak");
            var remote = Path.Combine(game, "library", "remote.pak");
            File.WriteAllText(local, "local-bytes");
            File.WriteAllText(remote, "remote-bytes");
            var remoteHash = Sha256(remote);
            var status = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", game,
                [
                    new BackupItem(local, BackupContentClass.LocalContent, "local source"),
                    new BackupItem(
                        remote,
                        BackupContentClass.RemoteContent,
                        Remote: new BackupRemoteArtifact("https://example.invalid/remote.pak", remoteHash)),
                ]));

            var result = await Service(paths, status).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            var names = await EntriesAsync(result.Archive);
            names.Should().Contain("rook/game/library/local.pak");
            names.Should().NotContain("rook/game/library/remote.pak");
            var manifest = await ManifestAsync(result.Archive);
            var entries = manifest.RootElement.GetProperty("entries");
            entries.EnumerateArray().Should().Contain(entry =>
                entry.GetProperty("archive").GetString() == "rook/game/library/remote.pak"
                && entry.GetProperty("class").GetString() == "remotecontent"
                && entry.GetProperty("bundled").GetBoolean() == false
                && entry.GetProperty("remote").GetProperty("sha256").GetString() == remoteHash);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RecipeBundlesATamperedRemoteFileAsLocalContent()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            var game = Path.Combine(paths.Data, "game");
            Directory.CreateDirectory(game);
            var remote = Path.Combine(game, "remote.pak");
            File.WriteAllText(remote, "edited");
            File.WriteAllText(Path.Combine(game, "other"), "expected");
            var expected = Sha256(Path.Combine(game, "other"));
            var status = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", game,
                [
                    new BackupItem(
                        remote,
                        BackupContentClass.RemoteContent,
                        Remote: new BackupRemoteArtifact("https://example.invalid/remote.pak", expected)),
                ]));

            var result = await Service(paths, status).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            var names = await EntriesAsync(result.Archive);
            names.Should().Contain("rook/game/remote.pak");
            var manifest = await ManifestAsync(result.Archive);
            var entry = manifest.RootElement.GetProperty("entries").EnumerateArray()
                .Single(item => item.GetProperty("archive").GetString() == "rook/game/remote.pak");
            entry.GetProperty("class").GetString().Should().Be("localcontent");
            entry.GetProperty("bundled").GetBoolean().Should().BeTrue();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task FilesModeBundlesRemoteContent()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            var game = Path.Combine(paths.Data, "game");
            Directory.CreateDirectory(game);
            var remote = Path.Combine(game, "remote.pak");
            File.WriteAllText(remote, "remote-bytes");
            var status = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", game,
                [
                    new BackupItem(
                        remote,
                        BackupContentClass.RemoteContent,
                        Remote: new BackupRemoteArtifact(
                            "https://example.invalid/remote.pak", Sha256(remote))),
                ]));

            var result = await Service(paths, status).CreateAsync(
                Path.Combine(root, "backups"), "files", CancellationToken.None);

            (await EntriesAsync(result.Archive)).Should().Contain("rook/game/remote.pak");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task OffRootContentLandsUnderGamesAndExclusionsBeatMetadata()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            Directory.CreateDirectory(paths.Data);
            var external = Path.Combine(root, "prism", "instance");
            Directory.CreateDirectory(Path.Combine(external, "config"));
            File.WriteAllText(Path.Combine(external, "instance.cfg"), "cfg");
            File.WriteAllText(Path.Combine(external, "config", "secret.json"), "{}");
            File.WriteAllText(Path.Combine(external, "local.jar"), "jar");
            var status = new FakeBackupGame(
                "eco:test",
                new BackupSet("instance-a", "Instance", external,
                [
                    new BackupItem(Path.Combine(external, "instance.cfg"), BackupContentClass.Metadata),
                    new BackupItem(
                        Path.Combine(external, "config"),
                        BackupContentClass.Excluded,
                        "contains account tokens"),
                    new BackupItem(Path.Combine(external, "local.jar"), BackupContentClass.LocalContent),
                ]));

            var result = await Service(paths, status).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            var names = await EntriesAsync(result.Archive);
            names.Should().Contain("games/eco-test/instance-a/instance.cfg");
            names.Should().Contain("games/eco-test/instance-a/local.jar");
            names.Should().NotContain("games/eco-test/instance-a/config/secret.json");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ExternalStoreCardsAreOmittedWithoutMakingTheArchiveIncomplete()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            Directory.CreateDirectory(paths.Data);
            File.WriteAllText(Path.Combine(paths.Data, "state.json"), "{}");
            var registry = new GameStatusRegistry();
            registry.Add(new FakeExternalStoreStatus("steam:1"));

            var result = await new ProductBackupService(paths, registry).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            result.Complete.Should().BeTrue();
            result.OmissionCount.Should().Be(1);
            var manifest = await ManifestAsync(result.Archive);
            manifest.RootElement.GetProperty("complete").GetBoolean().Should().BeTrue();
            manifest.RootElement.GetProperty("omissions").EnumerateArray().Should().Contain(
                omission => omission.GetProperty("gameId").GetString() == "steam:1"
                    && omission.GetProperty("reason").GetString()!.Contains("steam")
                    && omission.GetProperty("reason").GetString()!.Contains("hoyoplay"));
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task StoreOwnedBackupGameKeepsLauncherSetsAndRecordsStoreOmission()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(Path.Combine(root, "source"));
            Directory.CreateDirectory(paths.Data);
            File.WriteAllText(Path.Combine(paths.Data, "state.json"), "{}");
            var launcher = Path.Combine(root, "launcher");
            Directory.CreateDirectory(launcher);
            File.WriteAllText(Path.Combine(launcher, "profile.json"), "{}");
            File.WriteAllText(Path.Combine(launcher, "local.pak"), "local");
            var install = Path.Combine(root, "steam-install");
            Directory.CreateDirectory(install);
            File.WriteAllText(Path.Combine(install, "game.pak"), "store-owned");
            var status = new FakeStoreBackupGame(
                "eco:store-owned",
                new BackupSet("state", "Launcher state", launcher,
                [
                    new BackupItem(
                        Path.Combine(launcher, "profile.json"),
                        BackupContentClass.Metadata),
                    new BackupItem(
                        Path.Combine(launcher, "local.pak"),
                        BackupContentClass.LocalContent,
                        "local source"),
                ]));

            var result = await Service(paths, status).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            result.Complete.Should().BeTrue();
            result.OmissionCount.Should().Be(1);
            result.Roots.Should().BeEquivalentTo([paths.Data, launcher]);
            result.Games.Should().ContainSingle(game =>
                game.GameId == "eco:store-owned"
                && game.Sets == 1
                && game.BundledFiles == 2
                && game.OmittedFiles == 1);
            var names = await EntriesAsync(result.Archive);
            names.Should().Contain("games/eco-store-owned/state/profile.json");
            names.Should().Contain("games/eco-store-owned/state/local.pak");
            names.Should().NotContain(name => name.Contains("game.pak", StringComparison.Ordinal));
            var manifest = await ManifestAsync(result.Archive);
            manifest.RootElement.GetProperty("complete").GetBoolean().Should().BeTrue();
            manifest.RootElement.GetProperty("omissions").EnumerateArray().Should().Contain(
                omission => omission.GetProperty("gameId").GetString() == "eco:store-owned"
                    && omission.GetProperty("path").GetString() == string.Empty
                    && omission.GetProperty("reason").GetString()!.Contains("steam")
                    && omission.GetProperty("reason").GetString()!.Contains("install files"));
            manifest.RootElement.GetProperty("games").EnumerateArray().Should().Contain(game =>
                game.GetProperty("gameId").GetString() == "eco:store-owned"
                && game.GetProperty("sets").GetInt32() == 1
                && game.GetProperty("bundledFiles").GetInt32() == 2
                && game.GetProperty("omittedFiles").GetInt32() == 1);
            manifest.RootElement.GetProperty("roots").EnumerateArray()
                .Select(rootEntry => rootEntry.GetString())
                .Should().BeEquivalentTo([paths.Data, launcher]);

            Directory.Delete(launcher, recursive: true);
            var restoreGame = new FakeStoreBackupGame("eco:store-owned");
            await Service(paths, restoreGame).RestoreAsync(
                result.Archive, null, includeLauncher: false, allowNetwork: false,
                CancellationToken.None);

            File.ReadAllText(Path.Combine(launcher, "profile.json")).Should().Be("{}");
            File.ReadAllText(Path.Combine(launcher, "local.pak")).Should().Be("local");
            File.ReadAllText(Path.Combine(install, "game.pak")).Should().Be("store-owned");
            restoreGame.LastRestore.Should().NotBeNull();
            restoreGame.LastRestore!.Sets.Should().ContainSingle(set => set.Id == "state");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RecordsAGameWithoutBackupCapabilityAsIncomplete()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            Directory.CreateDirectory(paths.Data);
            File.WriteAllText(Path.Combine(paths.Data, "state.json"), "{}");
            var registry = new GameStatusRegistry();
            registry.Add(new FakeStatus("eco:no-backup"));
            var output = Path.Combine(root, "backups");

            var result = await new ProductBackupService(paths, registry).CreateAsync(
                output, "recipe", CancellationToken.None);

            result.Complete.Should().BeFalse();
            result.OmissionCount.Should().Be(1);
            Directory.Exists(output).Should().BeTrue();
            var manifest = await ManifestAsync(result.Archive);
            manifest.RootElement.GetProperty("complete").GetBoolean().Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RefusesAThrowingProviderAndWritesNothing()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            Directory.CreateDirectory(paths.Data);
            var output = Path.Combine(root, "backups");
            var status = new FakeBackupGame("eco:test", throwOnDescribe: true);

            var action = () => Service(paths, status).CreateAsync(
                output, "recipe", CancellationToken.None);

            await action.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*could not describe its backup*");
            Directory.Exists(output).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RefusesAnOutputInsideABackedUpRoot()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            Directory.CreateDirectory(paths.Data);
            var external = Path.Combine(root, "prism");
            Directory.CreateDirectory(external);
            File.WriteAllText(Path.Combine(external, "file.cfg"), "cfg");
            var status = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", external,
                [
                    new BackupItem(Path.Combine(external, "file.cfg"), BackupContentClass.Metadata),
                ]));

            var action = () => Service(paths, status).CreateAsync(
                Path.Combine(external, "backups"), "recipe", CancellationToken.None);

            await action.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*must not be inside a backed-up root*");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task PreviewAndCreateAgreeOnThePlan()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            Directory.CreateDirectory(paths.Data);
            File.WriteAllText(Path.Combine(paths.Data, "state.json"), "{}");
            var output = Path.Combine(root, "backups");
            var service = Service(paths);

            var preview = await service.PreviewAsync(output, "recipe", CancellationToken.None);
            var created = await service.CreateAsync(output, "recipe", CancellationToken.None);

            created.Files.Should().Be(preview.Files);
            created.Bytes.Should().BeGreaterThan(preview.Bytes);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RefusesMissingLocalContentAndWritesNothing()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            var game = Path.Combine(paths.Data, "game");
            Directory.CreateDirectory(game);
            var missing = Path.Combine(game, "missing.pak");
            var status = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", game,
                [
                    new BackupItem(missing, BackupContentClass.LocalContent, "local source"),
                ]));
            var output = Path.Combine(root, "backups");

            var action = () => Service(paths, status).CreateAsync(
                output, "recipe", CancellationToken.None);

            await action.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*missing*");
            Directory.Exists(output).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RefusesRemoteContentWithoutADigestAndSlugCollisions()
    {
        var root = NewRoot();
        try
        {
            var paths = Paths(root);
            var game = Path.Combine(paths.Data, "game");
            Directory.CreateDirectory(game);
            var remote = Path.Combine(game, "remote.pak");
            File.WriteAllText(remote, "remote");
            var invalid = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", game,
                [
                    new BackupItem(
                        remote,
                        BackupContentClass.RemoteContent,
                        Remote: new BackupRemoteArtifact("https://example.invalid", "short")),
                ]));
            var action = () => Service(paths, invalid).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);
            await action.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*64-character SHA-256*");

            var first = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", game,
                [new BackupItem(remote, BackupContentClass.LocalContent)]));
            var second = new FakeBackupGame(
                "eco-test",
                new BackupSet("state", "Other game", game,
                [new BackupItem(remote, BackupContentClass.LocalContent)]));
            var collision = () => Service(paths, first, second).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);
            await collision.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*share the archive segment*");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RestoresBundledDataAndStagesTheProductDatabase()
    {
        var root = NewRoot();
        try
        {
            var source = Paths(Path.Combine(root, "source"));
            Directory.CreateDirectory(Path.Combine(source.Data, "game"));
            File.WriteAllText(Path.Combine(source.Data, "game", "state.json"), "{}");
            File.WriteAllText(Path.Combine(source.Data, "game", "local.pak"), "local");
            _ = new SqliteAppStore(source.Store);
            var sourceGame = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", Path.Combine(source.Data, "game"),
                [
                    new BackupItem(
                        Path.Combine(source.Data, "game", "local.pak"),
                        BackupContentClass.LocalContent,
                        "local source"),
                ]));
            var archive = await Service(source, sourceGame).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            var target = Paths(Path.Combine(root, "target"));
            Directory.CreateDirectory(target.Data);
            _ = new SqliteAppStore(target.Store);
            var service = Service(target);
            var preview = await service.PreviewRestoreAsync(
                archive.Archive, null, includeLauncher: false, CancellationToken.None);
            preview.Files.Should().BeGreaterThan(0);
            preview.HasDatabase.Should().BeTrue();

            var outcome = await service.RestoreAsync(
                archive.Archive, null, includeLauncher: false, allowNetwork: false,
                CancellationToken.None);

            File.ReadAllText(Path.Combine(target.Data, "game", "state.json")).Should().Be("{}");
            File.ReadAllText(Path.Combine(target.Data, "game", "local.pak")).Should().Be("local");
            File.Exists(target.Store + ProductStoreRestore.PendingSuffix).Should().BeTrue();
            outcome.PendingDatabase.Should().BeTrue();

            ProductStoreRestore.AdoptPending(target.Store);
            File.Exists(target.Store).Should().BeTrue();
            File.Exists(target.Store + ProductStoreRestore.PendingSuffix).Should().BeFalse();
            Directory.EnumerateFiles(target.Data, "product.db.pre-restore-*").Should().NotBeEmpty();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RestoreRequiresNetworkAndHandsRemoteItemsToTheGame()
    {
        var root = NewRoot();
        try
        {
            var source = Paths(Path.Combine(root, "source"));
            var game = Path.Combine(source.Data, "game");
            Directory.CreateDirectory(game);
            var remote = Path.Combine(game, "remote.pak");
            File.WriteAllText(remote, "remote");
            var status = new FakeBackupGame(
                "eco:test",
                new BackupSet("state", "Test game", game,
                [
                    new BackupItem(
                        remote,
                        BackupContentClass.RemoteContent,
                        Remote: new BackupRemoteArtifact(
                            "https://example.invalid/remote.pak", Sha256(remote))),
                ]));
            var archive = await Service(source, status).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);

            var target = Paths(Path.Combine(root, "target"));
            var restoreGame = new FakeBackupGame("eco:test");
            var service = Service(target, restoreGame);
            var preview = await service.PreviewRestoreAsync(
                archive.Archive, null, includeLauncher: false, CancellationToken.None);
            preview.Remote.Should().Be(1);

            var blocked = () => service.RestoreAsync(
                archive.Archive, null, includeLauncher: false, allowNetwork: false,
                CancellationToken.None);
            await blocked.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*--allow-network*");

            var outcome = await service.RestoreAsync(
                archive.Archive, null, includeLauncher: false, allowNetwork: true,
                CancellationToken.None);
            outcome.Fetched.Should().Be(1);
            restoreGame.LastRestore.Should().NotBeNull();
            restoreGame.LastRestore!.Sets.Should().ContainSingle();
            restoreGame.LastRestore.Sets[0].Items.Should().ContainSingle(item =>
                item.Class == BackupContentClass.RemoteContent
                && !item.Bundled
                && item.Remote!.Locator == "https://example.invalid/remote.pak");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RestoreRefusesLauncherBinariesWithoutExplicitConsent()
    {
        var root = NewRoot();
        try
        {
            var source = Paths(Path.Combine(root, "source"));
            Directory.CreateDirectory(Path.Combine(source.Data, "cli"));
            File.WriteAllText(Path.Combine(source.Data, "cli", "rl"), "binary");
            var archive = await Service(source).CreateAsync(
                Path.Combine(root, "backups"), "files", CancellationToken.None);
            var target = Paths(Path.Combine(root, "target"));

            var action = () => Service(target).RestoreAsync(
                archive.Archive, null, includeLauncher: false, allowNetwork: false,
                CancellationToken.None);

            await action.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*--include-launcher*");
            Directory.Exists(target.Data).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RefusesATamperedArchiveBeforeWriting()
    {
        var root = NewRoot();
        try
        {
            var source = Paths(Path.Combine(root, "source"));
            Directory.CreateDirectory(source.Data);
            File.WriteAllText(Path.Combine(source.Data, "state.json"), "{}");
            var archive = await Service(source).CreateAsync(
                Path.Combine(root, "backups"), "recipe", CancellationToken.None);
            File.AppendAllText(archive.Archive, "tampered");

            var target = Paths(Path.Combine(root, "target"));
            var action = () => Service(target).RestoreAsync(
                archive.Archive, null, includeLauncher: false, allowNetwork: false,
                CancellationToken.None);

            await action.Should().ThrowAsync<ProductUpdateException>()
                .WithMessage("*checksum mismatch*");
            Directory.Exists(target.Data).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"re-backup-{Guid.NewGuid():N}");

    private static ProductPaths Paths(string root) => new(
        Path.Combine(root, "data"),
        Path.Combine(root, "config"),
        Path.Combine(root, "cache"));

    private static ProductBackupService Service(
        ProductPaths paths,
        params IGameStatus[] statuses)
    {
        var registry = new GameStatusRegistry();
        foreach (var status in statuses)
            registry.Add(status);
        return new ProductBackupService(paths, registry);
    }

    private static string Sha256(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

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

    private static async Task<JsonDocument> ManifestAsync(string archive)
    {
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        await using var tar = new TarReader(gzip);
        while (await tar.GetNextEntryAsync() is { } entry)
        {
            if (!string.Equals(entry.Name, "backup-manifest.json", StringComparison.Ordinal))
                continue;
            using var stream = new MemoryStream();
            await entry.DataStream!.CopyToAsync(stream);
            return JsonDocument.Parse(stream.ToArray());
        }
        throw new InvalidOperationException("The archive has no backup-manifest.json.");
    }

    private sealed class FakeExternalStoreStatus(string id) : IGameStatus, IExternalStoreGame
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<string> ExternalStores => ["steam", "hoyoplay"];
        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, true, "test", []));
    }

    private sealed class FakeStoreBackupGame(
        string id,
        params BackupSet[] sets) : IGameStatus, IBackupGame, IExternalStoreGame
    {
        public string Id => id;
        public string GameId => id;
        public string DisplayName => id;
        public IReadOnlyList<string> ExternalStores => ["steam"];

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, true, "test", []));

        public BackupRestoreContext? LastRestore { get; private set; }

        public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupSet>>(sets);

        public Task<BackupRestoreResult> RestoreAsync(
            BackupRestoreContext context,
            CancellationToken ct = default)
        {
            LastRestore = context;
            return Task.FromResult(new BackupRestoreResult(
                0,
                context.Sets.SelectMany(set => set.Items).Count(item => !item.Bundled),
                [],
                []));
        }
    }

    private sealed class FakeStatus(string id) : IGameStatus
    {
        public string Id => id;
        public string DisplayName => id;
        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, true, "test", []));
    }

    private sealed class FakeBackupGame(
        string id,
        params BackupSet[] sets) : IGameStatus, IBackupGame
    {
        private readonly bool _throw = false;

        public FakeBackupGame(string id, bool throwOnDescribe)
            : this(id, [])
        {
            _throw = throwOnDescribe;
        }

        public string Id => id;
        public string GameId => id;
        public string DisplayName => id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, true, "test", []));

        public Action<BackupRestoreContext>? OnRestore { get; init; }

        public BackupRestoreContext? LastRestore { get; private set; }

        public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default) =>
            _throw
                ? throw new InvalidOperationException("profile is unreadable")
                : Task.FromResult<IReadOnlyList<BackupSet>>(sets);

        public Task<BackupRestoreResult> RestoreAsync(
            BackupRestoreContext context,
            CancellationToken ct = default)
        {
            LastRestore = context;
            OnRestore?.Invoke(context);
            return Task.FromResult(new BackupRestoreResult(
                0,
                context.Sets.SelectMany(set => set.Items).Count(item => !item.Bundled),
                [],
                []));
        }
    }
}
