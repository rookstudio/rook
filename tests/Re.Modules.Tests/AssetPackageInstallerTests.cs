using System.IO.Compression;
using System.Security.Cryptography;
using FluentAssertions;
using Re.Modules.Assets;

namespace Re.Modules.Tests;

public sealed class AssetPackageInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "asset-package-" + Guid.NewGuid().ToString("n"));

    public AssetPackageInstallerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ThemeInstallsListsAppliesAndRemoves()
    {
        var archive = WriteZip(
            "night.zip",
            ("assets.json", """
                {"schemaVersion":1,"id":"theme.night","version":"1.0.0","kind":"theme",
                 "displayName":"Night","entry":"theme.json"}
                """),
            ("theme.json", """
                {"colors":{"primary":"#7CE7A0","surface":"#090C0A"}}
                """));
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));

        var installed = await installer.InstallAsync(archive, await Sha256Async(archive));

        installed.Id.Should().Be("theme.night");
        installed.Kind.Should().Be(AssetPackageKinds.Theme);
        installer.List().Should().ContainSingle().Which.Id.Should().Be("theme.night");

        var applied = installer.Apply("theme.night");
        applied.Id.Should().Be("theme.night");
        installer.Current()!.Version.Should().Be("1.0.0");

        installer.Remove("theme.night").Should().BeTrue();
        installer.List().Should().BeEmpty();
        installer.Current().Should().BeNull();
    }

    [Fact]
    public async Task LocalePayloadIsValidatedAndInstalled()
    {
        var archive = WriteZip(
            "de.zip",
            ("assets.json", """
                {"schemaVersion":1,"id":"locale.de","version":"1.0.0","kind":"locale",
                 "displayName":"Deutsch","entry":"locale.json"}
                """),
            ("locale.json", """{"locale":"de-DE","strings":{"Back":"Zurück"}}"""));
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));

        var installed = await installer.InstallAsync(archive, await Sha256Async(archive));

        installed.Kind.Should().Be(AssetPackageKinds.Locale);
        installed.PayloadJson.Should().Contain("Zurück");
    }

    [Fact]
    public async Task DigestMismatchAndCodeFilesAreRefused()
    {
        var archive = WriteZip(
            "code.zip",
            ("assets.json", """
                {"schemaVersion":1,"id":"theme.bad","version":"1.0.0","kind":"theme",
                 "displayName":"Bad","entry":"theme.json"}
                """),
            ("theme.json", """{"colors":{"primary":"#FFFFFF"}}"""),
            ("payload.dll", "not really a dll"));
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));

        var wrong = () => installer.InstallAsync(archive, new string('0', 64));
        (await wrong.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.DigestMismatch);

        var digest = await Sha256Async(archive);
        var code = () => installer.InstallAsync(archive, digest);
        (await code.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.CodeFile);
    }

    [Fact]
    public async Task InvalidThemeTokenIsRefused()
    {
        var archive = WriteZip(
            "typo.zip",
            ("assets.json", """
                {"schemaVersion":1,"id":"theme.typo","version":"1.0.0","kind":"theme",
                 "displayName":"Typo","entry":"theme.json"}
                """),
            ("theme.json", """{"colors":{"primry":"#FFFFFF"}}"""));
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));

        var digest = await Sha256Async(archive);
        var act = () => installer.InstallAsync(archive, digest);

        (await act.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.InvalidPayload);
    }

    [Fact]
    public async Task RemoveRefusesTraversalIdsAndManifestEntriesCannotEscape()
    {
        var assetsRoot = Path.Combine(_root, "assets");
        var sentinel = Path.Combine(_root, "sentinel");
        Directory.CreateDirectory(sentinel);
        var installer = new AssetPackageInstaller(assetsRoot);

        var remove = () => installer.Remove("../sentinel");
        remove.Should().Throw<AssetPackageException>()
            .Which.Code.Should().Be(AssetPackageErrorCodes.UnsafePath);
        Directory.Exists(sentinel).Should().BeTrue();

        var escape = WriteZip(
            "escape.zip",
            ("assets.json", """
                {"schemaVersion":1,"id":"theme.escape","version":"1.0.0","kind":"theme",
                 "displayName":"Escape","entry":".. \\outside.json"}
                """),
            ("theme.json", """{"colors":{"primary":"#FFFFFF"}}"""));
        var digest = await Sha256Async(escape);
        var install = () => installer.InstallAsync(escape, digest);
        (await install.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.UnsafePath);
    }

    [Fact]
    public async Task PackageLocksAreReleasedAfterInstallRefusalAndRemove()
    {
        var assetsRoot = Path.Combine(_root, "assets");
        var archive = WriteZip(
            "lock-release.zip",
            ("assets.json", """
                {"schemaVersion":1,"id":"theme.release","version":"1.0.0","kind":"theme",
                 "displayName":"Release","entry":"theme.json"}
                """),
            ("theme.json", """{"colors":{"primary":"#FFFFFF"}}"""));
        var installer = new AssetPackageInstaller(assetsRoot);
        var digest = await Sha256Async(archive);

        await installer.InstallAsync(archive, digest);
        var duplicate = () => installer.InstallAsync(archive, digest);
        (await duplicate.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.AlreadyInstalled);
        installer.Remove("theme.release").Should().BeTrue();

        var locks = (System.Collections.IDictionary)typeof(AssetPackageInstaller)
            .GetField(
                "AssetLocks",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        locks.Keys.Cast<string>().Should().NotContain(key =>
            key.StartsWith(installer.Root + "\0", StringComparison.Ordinal));
    }

    private string WriteZip(string name, params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(_root, name);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = zip.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return path;
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
    }
}
