using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Application.Operations;
using Re.Cli.App;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.Tests;

/// <summary>The update path is only as good as its refusals: the manifest signature, the signed
/// checksum and the atomic swap are exercised against a real archive and a test release key.</summary>
public sealed class UpdateTests
{
    [Fact]
    public async Task A_signed_update_is_checked_and_applied_atomically()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var data = Path.Combine(root, "data");
            var paths = new ProductPaths(
                data, Path.Combine(root, "config"), Path.Combine(root, "cache"));
            var store = new SqliteAppStore(paths.Store);
            var settings = new ProductSettingsService(store);
            var archiveName = "rl-linux-x64.tar.gz";
            var archive = Path.Combine(root, archiveName);
            WriteArchive(archive);
            SeedTree(paths.CliRoot, "old");
            var digest = Convert.ToHexString(
                SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant();
            var sums = Encoding.UTF8.GetBytes($"{digest}  {archiveName}\n");
            File.WriteAllBytes(Path.Combine(root, "SHA256SUMS"), sums);
            File.WriteAllBytes(
                Path.Combine(root, "SHA256SUMS.sig"),
                key.SignData(sums, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = "1.1.0",
                channel = "stable",
                archive = archiveName,
                notes = "Test release.",
                sha256 = digest,
            });
            var manifestPath = Path.Combine(root, "update.json");
            File.WriteAllBytes(manifestPath, manifest);
            File.WriteAllBytes(
                manifestPath + ".sig",
                key.SignData(manifest, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            await settings.SetAsync(ProductSettingKeys.UpdateManifest, manifestPath, default);
            await settings.SetAsync(ProductSettingKeys.UpdateChannel, "stable", default);

            var updates = new ProductUpdateService(
                new HttpClient(),
                paths,
                settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(root, "bin"),
                releaseKeyPem: key.ExportSubjectPublicKeyInfoPem());

            var check = await updates.CheckAsync(default);
            check.Available.Should().BeTrue();
            check.Verified.Should().BeTrue();
            check.CurrentVersion.Should().Be("1.0.0");
            check.LatestVersion.Should().Be("1.1.0");
            check.Notes.Should().Be("Test release.");

            var applied = await updates.ApplyAsync(default);
            applied.Version.Should().Be("1.1.0");
            applied.RestartRequired.Should().BeTrue();
            Directory.Exists(Path.Combine(paths.CliRoot, "modules")).Should().BeTrue();
            File.Exists(Path.Combine(paths.CliRoot, "rl")).Should().BeTrue();
            File.Exists(Path.Combine(paths.CliRoot, "modules", "new")).Should().BeTrue();
            File.Exists(Path.Combine(updates.PreviousRoot, "modules", "old")).Should().BeTrue();
            File.Exists(Path.Combine(updates.PreviousRoot, "rl")).Should().BeTrue();
            File.ResolveLinkTarget(Path.Combine(root, "bin", "rl"), returnFinalTarget: true)!
                .FullName.Should().Be(Path.Combine(paths.CliRoot, "rl"));

            var rollback = updates.Rollback();

            rollback.Path.Should().Be(paths.CliRoot);
            rollback.RestoredFrom.Should().Be(updates.PreviousRoot);
            File.Exists(Path.Combine(paths.CliRoot, "modules", "old")).Should().BeTrue();
            Directory.Exists(updates.PreviousRoot).Should().BeFalse();
            Directory.EnumerateDirectories(
                    Path.GetDirectoryName(paths.CliRoot)!, "cli.failed-*")
                .Should().ContainSingle();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Repair_reinstalls_the_same_signed_version_only()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var archiveName = "rl-linux-x64.tar.gz";
            var archive = Path.Combine(root, archiveName);
            WriteArchive(archive, "1.0.0");
            SeedTree(paths.CliRoot, "old");
            var digest = Convert.ToHexString(
                SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant();
            var sums = Encoding.UTF8.GetBytes($"{digest}  {archiveName}\n");
            File.WriteAllBytes(Path.Combine(root, "SHA256SUMS"), sums);
            File.WriteAllBytes(
                Path.Combine(root, "SHA256SUMS.sig"),
                key.SignData(sums, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = "1.0.0",
                channel = "stable",
                archive = archiveName,
                sha256 = digest,
            });
            var manifestPath = Path.Combine(root, "update.json");
            File.WriteAllBytes(manifestPath, manifest);
            File.WriteAllBytes(
                manifestPath + ".sig",
                key.SignData(manifest, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            await settings.SetAsync(ProductSettingKeys.UpdateManifest, manifestPath, default);
            await settings.SetAsync(ProductSettingKeys.UpdateChannel, "stable", default);
            var updates = new ProductUpdateService(
                new HttpClient(), paths, settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(root, "bin"),
                releaseKeyPem: key.ExportSubjectPublicKeyInfoPem());

            var refused = await Assert.ThrowsAsync<ProductUpdateException>(
                () => updates.ApplyAsync(default));
            refused.Code.Should().Be("UPDATE_UNAVAILABLE");
            File.Exists(Path.Combine(paths.CliRoot, "modules", "old")).Should().BeTrue();

            var repaired = await updates.ApplyAsync(default, allowSameVersion: true);

            repaired.Version.Should().Be("1.0.0");
            File.Exists(Path.Combine(paths.CliRoot, "modules", "new")).Should().BeTrue();
            File.Exists(Path.Combine(updates.PreviousRoot, "modules", "old")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_signed_desktop_update_is_applied_and_rolled_back()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var cliName = "rl-linux-x64.tar.gz";
            var desktopName = "rook-desktop-linux-x64.tar.gz";
            var cliArchive = Path.Combine(root, cliName);
            var desktopArchive = Path.Combine(root, desktopName);
            WriteArchive(cliArchive);
            WriteDesktopArchive(desktopArchive, "1.1.0");
            SeedTree(paths.CliRoot, "old");
            SeedDesktop(paths.DesktopRoot, "1.0.0");
            var cliDigest = Convert.ToHexString(
                SHA256.HashData(File.ReadAllBytes(cliArchive))).ToLowerInvariant();
            var desktopDigest = Convert.ToHexString(
                SHA256.HashData(File.ReadAllBytes(desktopArchive))).ToLowerInvariant();
            var sums = Encoding.UTF8.GetBytes(
                $"{cliDigest}  {cliName}\n{desktopDigest}  {desktopName}\n");
            File.WriteAllBytes(Path.Combine(root, "SHA256SUMS"), sums);
            File.WriteAllBytes(
                Path.Combine(root, "SHA256SUMS.sig"),
                key.SignData(sums, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = "1.1.0",
                channel = "stable",
                archive = cliName,
                notes = "Desktop release.",
                sha256 = cliDigest,
                desktop = new { archive = desktopName, sha256 = desktopDigest },
            });
            var manifestPath = Path.Combine(root, "update.json");
            File.WriteAllBytes(manifestPath, manifest);
            File.WriteAllBytes(
                manifestPath + ".sig",
                key.SignData(manifest, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            await settings.SetAsync(ProductSettingKeys.UpdateManifest, manifestPath, default);
            await settings.SetAsync(ProductSettingKeys.UpdateChannel, "stable", default);

            var updates = new ProductUpdateService(
                new HttpClient(),
                paths,
                settings,
                currentVersion: "1.0.0",
                releaseKeyPem: key.ExportSubjectPublicKeyInfoPem());

            var check = await updates.CheckDesktopAsync(default);
            check.Available.Should().BeTrue();
            check.CurrentVersion.Should().Be("1.0.0");
            check.LatestVersion.Should().Be("1.1.0");

            var applied = await updates.ApplyDesktopAsync(default);

            applied.Version.Should().Be("1.1.0");
            File.Exists(Path.Combine(paths.DesktopRoot, "marker")).Should().BeTrue();
            File.ReadAllText(Path.Combine(paths.DesktopRoot, "VERSION")).Trim()
                .Should().Be("1.1.0");
            File.ReadAllText(Path.Combine(updates.DesktopPreviousRoot, "VERSION")).Trim()
                .Should().Be("1.0.0");
            File.Exists(Path.Combine(paths.CliRoot, "modules", "old")).Should().BeTrue(
                "a desktop update must not touch the CLI tree");

            var rollback = updates.RollbackDesktop();

            rollback.Version.Should().Be("1.0.0");
            File.ReadAllText(Path.Combine(paths.DesktopRoot, "VERSION")).Trim()
                .Should().Be("1.0.0");
            File.ReadAllText(Path.Combine(paths.DesktopRoot, "marker")).Trim()
                .Should().Be("old");

            var staged = await updates.ApplyDesktopAsync(default, stage: true);

            staged.Staged.Should().BeTrue();
            File.ReadAllText(Path.Combine(paths.DesktopRoot, "VERSION")).Trim()
                .Should().Be("1.0.0");
            File.ReadAllText(Path.Combine(paths.DesktopRoot + ".pending", "VERSION")).Trim()
                .Should().Be("1.1.0");
            Directory.Move(paths.DesktopRoot, paths.DesktopRoot + ".previous");
            Directory.Move(paths.DesktopRoot + ".pending", paths.DesktopRoot);
            var stagedRollback = updates.RollbackDesktop();
            stagedRollback.Version.Should().Be("1.0.0");
            File.ReadAllText(Path.Combine(paths.DesktopRoot, "VERSION")).Trim()
                .Should().Be("1.0.0");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_desktop_update_refuses_whenNoDesktopBundleIsInstalled()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var archiveName = "rl-linux-x64.tar.gz";
            var archive = Path.Combine(root, archiveName);
            WriteArchive(archive);
            var digest = Convert.ToHexString(
                SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant();
            var sums = Encoding.UTF8.GetBytes($"{digest}  {archiveName}\n");
            File.WriteAllBytes(Path.Combine(root, "SHA256SUMS"), sums);
            File.WriteAllBytes(
                Path.Combine(root, "SHA256SUMS.sig"),
                key.SignData(sums, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = "1.1.0",
                channel = "stable",
                archive = archiveName,
                sha256 = digest,
                desktop = new { archive = "rook-desktop-linux-x64.tar.gz", sha256 = digest },
            });
            var manifestPath = Path.Combine(root, "update.json");
            File.WriteAllBytes(manifestPath, manifest);
            File.WriteAllBytes(
                manifestPath + ".sig",
                key.SignData(manifest, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            await settings.SetAsync(ProductSettingKeys.UpdateManifest, manifestPath, default);
            var updates = new ProductUpdateService(
                new HttpClient(), paths, settings,
                currentVersion: "1.0.0",
                releaseKeyPem: key.ExportSubjectPublicKeyInfoPem());

            var refused = await Assert.ThrowsAsync<ProductUpdateException>(
                () => updates.ApplyDesktopAsync(default));

            refused.Code.Should().Be("UPDATE_DESKTOP_NOT_INSTALLED");
            Directory.Exists(paths.DesktopRoot).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_signed_manifest_digest_mismatch_does_not_touch_the_tree()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var archiveName = "rl-linux-x64.tar.gz";
            var archive = Path.Combine(root, archiveName);
            WriteArchive(archive);
            SeedTree(paths.CliRoot, "old");
            var digest = Convert.ToHexString(
                SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant();
            var sums = Encoding.UTF8.GetBytes($"{digest}  {archiveName}\n");
            File.WriteAllBytes(Path.Combine(root, "SHA256SUMS"), sums);
            File.WriteAllBytes(
                Path.Combine(root, "SHA256SUMS.sig"),
                key.SignData(sums, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = "1.1.0",
                channel = "stable",
                archive = archiveName,
                notes = "Wrong archive.",
                sha256 = new string('0', 64),
            });
            var manifestPath = Path.Combine(root, "update.json");
            File.WriteAllBytes(manifestPath, manifest);
            File.WriteAllBytes(
                manifestPath + ".sig",
                key.SignData(manifest, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            await settings.SetAsync(ProductSettingKeys.UpdateManifest, manifestPath, default);
            await settings.SetAsync(ProductSettingKeys.UpdateChannel, "stable", default);
            var updates = new ProductUpdateService(
                new HttpClient(),
                paths,
                settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(root, "bin"),
                releaseKeyPem: key.ExportSubjectPublicKeyInfoPem());

            var refused = await Assert.ThrowsAsync<ProductUpdateException>(
                () => updates.ApplyAsync(default));

            refused.Code.Should().Be("UPDATE_ARCHIVE_DIGEST_MISMATCH");
            File.Exists(Path.Combine(paths.CliRoot, "modules", "old")).Should().BeTrue();
            File.Exists(Path.Combine(paths.CliRoot, "modules", "new")).Should().BeFalse();
            Directory.Exists(updates.PreviousRoot).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_unsigned_manifest_is_refused_before_its_fields_are_trusted()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var manifestPath = Path.Combine(root, "update.json");
            var manifest = Encoding.UTF8.GetBytes(
                "{\"version\":\"9.9.9\",\"channel\":\"stable\",\"archive\":\"x.tar.gz\"}");
            File.WriteAllBytes(manifestPath, manifest);
            File.WriteAllBytes(
                manifestPath + ".sig",
                key.SignData(manifest, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            await settings.SetAsync(ProductSettingKeys.UpdateManifest, manifestPath, default);

            // The service verifies with a different public key than the signer used.
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var updates = new ProductUpdateService(
                new HttpClient(), paths, settings,
                currentVersion: "1.0.0",
                releaseKeyPem: other.ExportSubjectPublicKeyInfoPem());

            var refused = await Assert.ThrowsAsync<ProductUpdateException>(
                () => updates.CheckAsync(default));
            refused.Code.Should().Be("UPDATE_SIGNATURE_INVALID");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_missing_public_manifest_is_reported_as_not_configured()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var updates = new ProductUpdateService(
                new HttpClient(new NotFoundHandler()),
                paths,
                settings,
                currentVersion: "1.0.0");

            var check = await updates.CheckAsync(default);

            check.Available.Should().BeFalse();
            check.Verified.Should().BeFalse();
            check.CurrentVersion.Should().Be("1.0.0");
            check.Source.Should().Be(OfficialTrust.UpdateManifestUrl);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_idle_daemon_is_restarted_after_an_update()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var restarted = false;
            var updates = new ProductUpdateService(
                new HttpClient(),
                paths,
                settings,
                currentVersion: "1.0.0",
                daemonStatus: _ => Task.FromResult(new DaemonStatus(
                    Listening: true,
                    Pid: 1,
                    PidAlive: true,
                    SocketPath: "test.sock")
                {
                    DaemonVersion = "1.0.0",
                    ProtocolVersion = DaemonProtocol.CurrentVersion,
                    ProtocolCompatible = true,
                }),
                activeOperations: _ => Task.FromResult<int?>(0),
                restartDaemon: _ =>
                {
                    restarted = true;
                    return Task.CompletedTask;
                });

            var state = await updates.RestartDaemonIfIdleAsync(CancellationToken.None);

            state.Should().Be("restarted");
            restarted.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_busy_daemon_is_not_stopped_by_an_update()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var restarted = false;
            var updates = new ProductUpdateService(
                new HttpClient(),
                paths,
                settings,
                currentVersion: "1.0.0",
                daemonStatus: _ => Task.FromResult(new DaemonStatus(
                    Listening: true,
                    Pid: 1,
                    PidAlive: true,
                    SocketPath: "test.sock")
                {
                    DaemonVersion = "1.0.0",
                    ProtocolVersion = DaemonProtocol.CurrentVersion,
                    ProtocolCompatible = true,
                }),
                activeOperations: _ => Task.FromResult<int?>(2),
                restartDaemon: _ =>
                {
                    restarted = true;
                    return Task.CompletedTask;
                });

            var state = await updates.RestartDaemonIfIdleAsync(CancellationToken.None);

            state.Should().Contain("restart deferred").And.Contain("2 active operation(s)");
            restarted.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_running_game_session_defers_the_daemon_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            var restarted = false;
            var updates = new ProductUpdateService(
                new HttpClient(),
                paths,
                settings,
                currentVersion: "1.0.0",
                daemonStatus: _ => Task.FromResult(new DaemonStatus(
                    Listening: true,
                    Pid: 1,
                    PidAlive: true,
                    SocketPath: "test.sock")
                {
                    DaemonVersion = "1.0.0",
                    ProtocolVersion = DaemonProtocol.CurrentVersion,
                    ProtocolCompatible = true,
                }),
                activeOperations: _ => Task.FromResult<int?>(0),
                restartDaemon: _ =>
                {
                    restarted = true;
                    return Task.CompletedTask;
                },
                runningGameSessions: _ => Task.FromResult(1));

            var state = await updates.RestartDaemonIfIdleAsync(CancellationToken.None);

            state.Should().Contain("restart deferred").And.Contain("1 running game session(s)");
            restarted.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_current_release_key_verifies_when_a_previous_key_is_configured()
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var release = await WriteSignedReleaseAsync(current, current);
        try
        {
            var updates = new ProductUpdateService(
                new HttpClient(),
                release.Paths,
                release.Settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(release.Root, "bin"),
                releaseKeyPem: current.ExportSubjectPublicKeyInfoPem(),
                previousReleaseKeyPem: previous.ExportSubjectPublicKeyInfoPem());

            var check = await updates.CheckAsync(default);

            check.Verified.Should().BeTrue();
            check.Available.Should().BeTrue();
            check.LatestVersion.Should().Be("1.1.0");
        }
        finally
        {
            Directory.Delete(release.Root, recursive: true);
        }
    }

    [Fact]
    public async Task A_previous_release_key_verifies_during_a_rotation_window()
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var release = await WriteSignedReleaseAsync(previous, previous);
        try
        {
            var updates = new ProductUpdateService(
                new HttpClient(),
                release.Paths,
                release.Settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(release.Root, "bin"),
                releaseKeyPem: current.ExportSubjectPublicKeyInfoPem(),
                previousReleaseKeyPem: previous.ExportSubjectPublicKeyInfoPem());

            var applied = await updates.ApplyAsync(default);

            applied.Version.Should().Be("1.1.0");
            File.Exists(Path.Combine(release.Paths.CliRoot, "rl")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(release.Root, recursive: true);
        }
    }

    [Fact]
    public async Task A_previous_release_key_verifies_the_signed_checksums()
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // The manifest is from the new anchor; the transport checksum still comes from the old one.
        var release = await WriteSignedReleaseAsync(current, previous);
        try
        {
            var updates = new ProductUpdateService(
                new HttpClient(),
                release.Paths,
                release.Settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(release.Root, "bin"),
                releaseKeyPem: current.ExportSubjectPublicKeyInfoPem(),
                previousReleaseKeyPem: previous.ExportSubjectPublicKeyInfoPem());

            var applied = await updates.ApplyAsync(default);

            applied.Version.Should().Be("1.1.0");
            File.Exists(Path.Combine(release.Paths.CliRoot, "modules", "new")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(release.Root, recursive: true);
        }
    }

    [Fact]
    public async Task An_unconfigured_release_key_is_refused_when_two_anchors_are_configured()
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var third = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var release = await WriteSignedReleaseAsync(third, third);
        try
        {
            var updates = new ProductUpdateService(
                new HttpClient(),
                release.Paths,
                release.Settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(release.Root, "bin"),
                releaseKeyPem: current.ExportSubjectPublicKeyInfoPem(),
                previousReleaseKeyPem: previous.ExportSubjectPublicKeyInfoPem());

            var refused = await Assert.ThrowsAsync<ProductUpdateException>(
                () => updates.CheckAsync(default));

            refused.Code.Should().Be("UPDATE_SIGNATURE_INVALID");
        }
        finally
        {
            Directory.Delete(release.Root, recursive: true);
        }
    }

    [Fact]
    public async Task A_malformed_previous_release_key_is_refused_before_the_manifest_is_read()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"));
            var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
            await settings.SetAsync(
                ProductSettingKeys.UpdateManifest,
                Path.Combine(root, "missing-update.json"),
                default);
            var updates = new ProductUpdateService(
                new HttpClient(),
                paths,
                settings,
                currentVersion: "1.0.0",
                releaseKeyPem: current.ExportSubjectPublicKeyInfoPem(),
                previousReleaseKeyPem: "not a public key");

            var refused = await Assert.ThrowsAsync<ProductUpdateException>(
                () => updates.CheckAsync(default));

            refused.Code.Should().Be("UPDATE_TRUST_KEY_INVALID");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_rotation_release_is_accepted_by_the_next_anchor()
    {
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var release = await WriteSignedReleaseAsync(previous, previous);
        try
        {
            // The primary signatures stay old-signed so clients with the old embedded anchor can
            // install this release; `.sig.next` is the same bytes signed by the new anchor.
            var manifest = File.ReadAllBytes(release.Manifest);
            File.WriteAllBytes(
                release.Manifest + ".sig.next",
                current.SignData(manifest, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            var sumsPath = Path.Combine(release.Root, "SHA256SUMS");
            var sums = File.ReadAllBytes(sumsPath);
            File.WriteAllBytes(
                sumsPath + ".sig.next",
                current.SignData(sums, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            var updates = new ProductUpdateService(
                new HttpClient(),
                release.Paths,
                release.Settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(release.Root, "bin"),
                releaseKeyPem: current.ExportSubjectPublicKeyInfoPem());

            var check = await updates.CheckAsync(default);
            check.Verified.Should().BeTrue();
            check.Available.Should().BeTrue();
            var applied = await updates.ApplyAsync(default);
            applied.Version.Should().Be("1.1.0");
        }
        finally
        {
            Directory.Delete(release.Root, recursive: true);
        }
    }

    [Fact]
    public async Task A_bad_signature_is_refused_when_both_release_keys_are_configured()
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var release = await WriteSignedReleaseAsync(current, current);
        try
        {
            File.WriteAllBytes(
                release.Manifest + ".sig",
                Encoding.UTF8.GetBytes("not a signature"));
            var updates = new ProductUpdateService(
                new HttpClient(),
                release.Paths,
                release.Settings,
                currentVersion: "1.0.0",
                binDirectory: Path.Combine(release.Root, "bin"),
                releaseKeyPem: current.ExportSubjectPublicKeyInfoPem(),
                previousReleaseKeyPem: previous.ExportSubjectPublicKeyInfoPem());

            var refused = await Assert.ThrowsAsync<ProductUpdateException>(
                () => updates.CheckAsync(default));

            refused.Code.Should().Be("UPDATE_SIGNATURE_INVALID");
        }
        finally
        {
            Directory.Delete(release.Root, recursive: true);
        }
    }

    private static async Task<SignedRelease> WriteSignedReleaseAsync(
        ECDsa manifestSigner,
        ECDsa checksumSigner)
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"));
        var settings = new ProductSettingsService(new SqliteAppStore(paths.Store));
        var archiveName = "rl-linux-x64.tar.gz";
        var archive = Path.Combine(root, archiveName);
        WriteArchive(archive);
        SeedTree(paths.CliRoot, "old");
        var digest = Convert.ToHexString(
            SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant();
        var sums = Encoding.UTF8.GetBytes($"{digest}  {archiveName}\n");
        File.WriteAllBytes(Path.Combine(root, "SHA256SUMS"), sums);
        File.WriteAllBytes(
            Path.Combine(root, "SHA256SUMS.sig"),
            checksumSigner.SignData(sums, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = "1.1.0",
            channel = "stable",
            archive = archiveName,
            notes = "Test release.",
            sha256 = digest,
        });
        var manifestPath = Path.Combine(root, "update.json");
        File.WriteAllBytes(manifestPath, manifest);
        File.WriteAllBytes(
            manifestPath + ".sig",
            manifestSigner.SignData(manifest, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        await settings.SetAsync(ProductSettingKeys.UpdateManifest, manifestPath, default);
        await settings.SetAsync(ProductSettingKeys.UpdateChannel, "stable", default);
        return new SignedRelease(root, paths, settings, manifestPath);
    }

    private sealed record SignedRelease(
        string Root,
        ProductPaths Paths,
        ProductSettingsService Settings,
        string Manifest);

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static void WriteArchive(string path, string version = "1.1.0")
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        Write(tar, "rl", $"#!/bin/sh\nprintf 'rl {version}\\n'\n");
        Write(tar, "modules/accounts/module.json", "{\"id\":\"accounts\"}\n");
        Write(tar, "modules/new", "new\n");
    }

    private static void WriteDesktopArchive(string path, string version)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        Write(tar, "rook-desktop-linux-x64/VERSION", version + "\n");
        Write(tar, "rook-desktop-linux-x64/run.sh", "#!/bin/sh\nexit 0\n");
        Write(tar, "rook-desktop-linux-x64/rook_desktop", "desktop\n");
        Write(tar, "rook-desktop-linux-x64/marker", "new\n");
    }

    private static void SeedDesktop(string root, string version)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "VERSION"), version + "\n");
        File.WriteAllText(Path.Combine(root, "run.sh"), "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(root, "rook_desktop"), "desktop\n");
        File.WriteAllText(Path.Combine(root, "marker"), "old\n");
    }

    private static void SeedTree(string cliRoot, string marker)
    {
        Directory.CreateDirectory(Path.Combine(cliRoot, "modules"));
        var executable = Path.Combine(cliRoot, "rl");
        File.WriteAllText(executable, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                executable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        File.WriteAllText(Path.Combine(cliRoot, "modules", marker), marker);
    }

    private static void Write(TarWriter tar, string name, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
        {
            DataStream = new MemoryStream(bytes),
        });
    }
}
