using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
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

            var applied = await updates.ApplyAsync(default);
            applied.Version.Should().Be("1.1.0");
            applied.RestartRequired.Should().BeTrue();
            Directory.Exists(Path.Combine(paths.CliRoot, "modules")).Should().BeTrue();
            File.Exists(Path.Combine(paths.CliRoot, "rl")).Should().BeTrue();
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

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static void WriteArchive(string path)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        Write(tar, "rl", "#!/bin/sh\nexit 0\n");
        Write(tar, "modules/accounts/module.json", "{\"id\":\"accounts\"}\n");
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
