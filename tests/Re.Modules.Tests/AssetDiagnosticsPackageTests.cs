using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Modules.Assets;

namespace Re.Modules.Tests;

public sealed class AssetDiagnosticsPackageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "asset-diagnostics-" + Guid.NewGuid().ToString("n"));

    public AssetDiagnosticsPackageTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task ValidDiagnosticsPackInstallsWithReceiptAndRefusesApply()
    {
        var archive = WritePack("valid.zip", "library.diagnostics", "1.0.0");
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));
        var sha = await Sha256Async(archive);

        var installed = await installer.InstallAsync(archive, sha);

        installed.Id.Should().Be("library.diagnostics");
        installed.Kind.Should().Be(AssetPackageKinds.Diagnostics);
        installed.PayloadJson.Should().Contain("log.boom");
        installer.List().Should().ContainSingle()
            .Which.Kind.Should().Be(AssetPackageKinds.Diagnostics);
        installer.Current().Should().BeNull();
        File.Exists(Path.Combine(installer.Root, "current.json")).Should().BeFalse();

        var receiptPath = Path.Combine(
            installer.Root, ".receipts", "library.diagnostics.json");
        File.Exists(receiptPath).Should().BeTrue();
        using (var document = JsonDocument.Parse(File.ReadAllText(receiptPath)))
        {
            var receipt = document.RootElement;
            receipt.GetProperty("id").GetString().Should().Be("library.diagnostics");
            receipt.GetProperty("version").GetString().Should().Be("1.0.0");
            receipt.GetProperty("kind").GetString().Should().Be("diagnostics");
            receipt.GetProperty("sha256").GetString().Should().Be(sha);
            receipt.GetProperty("origin").GetString().Should().Be("local");
            receipt.GetProperty("entry").GetString().Should().Be("rules.json");
        }

        Action apply = () => installer.Apply("library.diagnostics");
        apply.Should().Throw<AssetPackageException>()
            .Which.Code.Should().Be(AssetPackageErrorCodes.NotApplicable);
        File.Exists(Path.Combine(installer.Root, "current.json")).Should().BeFalse();

        installer.Remove("library.diagnostics").Should().BeTrue();
        File.Exists(receiptPath).Should().BeFalse();
        installer.List().Should().BeEmpty();
    }

    [Fact]
    public async Task DiagnosticsArchiveWithSingleTopLevelDirectoryInstalls()
    {
        var archive = WriteZip(
            "wrapped.zip",
            ("pack/assets.json", DiagnosticsManifest("library.wrapped", "1.0.0")),
            ("pack/rules.json", ValidRules("library.wrapped")));
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));

        var installed = await installer.InstallAsync(archive, await Sha256Async(archive));

        installed.Id.Should().Be("library.wrapped");
        installed.Kind.Should().Be(AssetPackageKinds.Diagnostics);
    }

    [Fact]
    public async Task DiagnosticsArchiveRefusesExtraFilesDirectoriesAndCode()
    {
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));

        var extra = WriteZip(
            "extra.zip",
            ("assets.json", DiagnosticsManifest("library.extra", "1.0.0")),
            ("rules.json", ValidRules("library.extra")),
            ("notes.txt", "extra"));
        var extraAct = () => installer.InstallAsync(extra, Sha256(extra));
        (await extraAct.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.InvalidLayout);

        var nested = WriteZip(
            "nested.zip",
            ("assets.json", DiagnosticsManifest("library.nested", "1.0.0")),
            ("rules.json", ValidRules("library.nested")),
            ("sub/extra.txt", "extra"));
        var nestedAct = () => installer.InstallAsync(nested, Sha256(nested));
        (await nestedAct.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.InvalidLayout);

        var code = WriteZip(
            "code.zip",
            ("assets.json", DiagnosticsManifest("library.code", "1.0.0")),
            ("rules.json", ValidRules("library.code")),
            ("payload.dll", "not really a dll"));
        var codeAct = () => installer.InstallAsync(code, Sha256(code));
        (await codeAct.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.CodeFile);

        installer.List().Should().BeEmpty();
    }

    [Fact]
    public async Task InvalidSchemaAndOversizedPayloadAreRefused()
    {
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));
        var invalid = WriteZip(
            "invalid.zip",
            ("assets.json", DiagnosticsManifest("library.invalid", "1.0.0")),
            ("rules.json", """{"schemaVersion":1,"kind":"diagnostics-rule-pack","unknown":true}"""));
        var invalidAct = () => installer.InstallAsync(invalid, Sha256(invalid));
        (await invalidAct.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.InvalidPayload);

        var oversized = WriteZip(
            "oversized.zip",
            ("assets.json", DiagnosticsManifest("library.oversized", "1.0.0")),
            ("rules.json", ValidRules("library.oversized") + new string(' ', 300 * 1024)));
        var oversizedAct = () => installer.InstallAsync(oversized, Sha256(oversized));
        var error = await oversizedAct.Should().ThrowAsync<AssetPackageException>();
        error.Which.Code.Should().Be(AssetPackageErrorCodes.InvalidPayload);
        error.Which.Message.Should().Contain("larger");
    }

    [Fact]
    public async Task RegistryInstallBindsManifestIdentityAndRecordsOrigin()
    {
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));
        var archive = WritePack("registry.zip", "library.registry", "1.0.0");
        var sha = await Sha256Async(archive);

        var wrongId = () => installer.InstallAsync(
            archive,
            sha,
            replace: false,
            "registry",
            registrySigned: true,
            expectedId: "library.other",
            expectedVersion: "1.0.0",
            CancellationToken.None);
        (await wrongId.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.IdentityMismatch);

        var wrongVersion = () => installer.InstallAsync(
            archive,
            sha,
            replace: false,
            "registry",
            registrySigned: true,
            expectedId: "library.registry",
            expectedVersion: "2.0.0",
            CancellationToken.None);
        (await wrongVersion.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.IdentityMismatch);
        Directory.Exists(Path.Combine(installer.Root, "library.registry")).Should().BeFalse();

        var installed = await installer.InstallAsync(
            archive,
            sha,
            replace: false,
            "registry",
            registrySigned: true,
            expectedId: "library.registry",
            expectedVersion: "1.0.0",
            CancellationToken.None);

        installed.Id.Should().Be("library.registry");
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            installer.Root, ".receipts", "library.registry.json")));
        document.RootElement.GetProperty("origin").GetString().Should().Be("registry");
        document.RootElement.GetProperty("registrySigned").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("sha256").GetString().Should().Be(sha);
    }

    [Fact]
    public async Task LocalInstallCannotShadowRegistryPackageWithSameId()
    {
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets"));
        var registryArchive = WritePack("registry-v1.zip", "library.shadow", "1.0.0");
        await installer.InstallAsync(
            registryArchive,
            await Sha256Async(registryArchive),
            replace: false,
            "registry",
            registrySigned: true,
            expectedId: "library.shadow",
            expectedVersion: "1.0.0",
            CancellationToken.None);
        var localArchive = WritePack("local-v2.zip", "library.shadow", "1.0.1");

        var local = () => installer.InstallAsync(
            localArchive,
            Sha256(localArchive));

        (await local.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.Collision);
        Directory.Exists(Path.Combine(installer.Root, "library.shadow", "1.0.1")).Should().BeFalse();
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            installer.Root, ".receipts", "library.shadow.json")));
        document.RootElement.GetProperty("origin").GetString().Should().Be("registry");
        document.RootElement.GetProperty("version").GetString().Should().Be("1.0.0");
    }

    [Fact]
    public async Task PayloadIdentityMustMatchManifestIncludingVersion()
    {
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets-identity"));
        var wrongId = WriteZip(
            "wrong-id.zip",
            ("assets.json", DiagnosticsManifest("library.identity", "1.0.0")),
            ("rules.json", ValidRules("library.other", "1.0.0")));
        var idAct = () => installer.InstallAsync(wrongId, Sha256(wrongId));
        (await idAct.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.InvalidPayload);

        var wrongVersion = WriteZip(
            "wrong-version.zip",
            ("assets.json", DiagnosticsManifest("library.version", "1.0.0")),
            ("rules.json", ValidRules("library.version", "2.0.0")));
        var versionAct = () => installer.InstallAsync(wrongVersion, Sha256(wrongVersion));
        (await versionAct.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.InvalidPayload);

        Directory.Exists(Path.Combine(installer.Root, "library.identity")).Should().BeFalse();
        Directory.Exists(Path.Combine(installer.Root, "library.version")).Should().BeFalse();
        Directory.Exists(Path.Combine(installer.Root, ".receipts")).Should().BeFalse();
    }

    [Fact]
    public async Task InvalidUtf8DiagnosticsPayloadIsRefusedAtInstall()
    {
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets-utf8"));
        var archive = WriteZipBytes(
            "utf8.zip",
            ("assets.json", System.Text.Encoding.UTF8.GetBytes(
                DiagnosticsManifest("library.utf8", "1.0.0"))),
            ("rules.json", [0xFF, 0xFE, 0xFD, 0x00]));
        var act = () => installer.InstallAsync(archive, Sha256(archive));

        (await act.Should().ThrowAsync<AssetPackageException>())
            .Which.Code.Should().Be(AssetPackageErrorCodes.InvalidPayload);
        Directory.Exists(Path.Combine(installer.Root, "library.utf8")).Should().BeFalse();
    }

    [Fact]
    public async Task CompressedBombIsRefusedBeforeExtraction()
    {
        var installer = new AssetPackageInstaller(Path.Combine(_root, "assets-bomb"));
        var bomb = WriteZip(
            "bomb.zip",
            ("assets.json", DiagnosticsManifest("library.bomb", "1.0.0")),
            ("rules.json", new string('a', 3 * 1024 * 1024)));
        var act = () => installer.InstallAsync(bomb, Sha256(bomb));

        await act.Should().ThrowAsync<AssetPackageException>();
        Directory.Exists(installer.Root).Should().BeFalse();
        Directory.Exists(Path.Combine(installer.Root, ".staging")).Should().BeFalse();
    }

    [Fact]
    public async Task ReceiptWriteFailureRollsBackInstallAndPreservesPriorState()
    {
        var root = Path.Combine(_root, "assets-receipt-failure");
        var normal = new AssetPackageInstaller(root);
        var firstArchive = WriteZip(
            "first.zip",
            ("assets.json", DiagnosticsManifest("library.rollback", "1.0.0")),
            ("rules.json", ValidRules("library.rollback", title: "First", literal: "FIRST")));
        var firstSha = Sha256(firstArchive);
        await normal.InstallAsync(firstArchive, firstSha);

        var replacement = WriteZip(
            "replacement.zip",
            ("assets.json", DiagnosticsManifest("library.rollback", "1.0.0")),
            ("rules.json", ValidRules("library.rollback", title: "Second", literal: "SECOND")));
        var failing = new AssetPackageInstaller(
            root,
            () => throw new IOException("injected receipt failure"));
        var replaceAct = () => failing.InstallAsync(replacement, Sha256(replacement), replace: true);

        await replaceAct.Should().ThrowAsync<IOException>();
        var installedDir = Path.Combine(root, "library.rollback", "1.0.0");
        File.ReadAllText(Path.Combine(installedDir, "rules.json")).Should().Contain("FIRST");
        using (var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root, ".receipts", "library.rollback.json"))))
        {
            receipt.RootElement.GetProperty("sha256").GetString().Should().Be(firstSha);
        }
        Directory.EnumerateDirectories(Path.Combine(root, "library.rollback"))
            .Should().OnlyContain(path => path.EndsWith("1.0.0", StringComparison.Ordinal));

        var newArchive = WriteZip(
            "new-failure.zip",
            ("assets.json", DiagnosticsManifest("library.newfail", "1.0.0")),
            ("rules.json", ValidRules("library.newfail")));
        var newAct = () => failing.InstallAsync(newArchive, Sha256(newArchive));
        await newAct.Should().ThrowAsync<IOException>();
        Directory.Exists(Path.Combine(root, "library.newfail")).Should().BeFalse();
        File.Exists(Path.Combine(root, ".receipts", "library.newfail.json")).Should().BeFalse();
    }

    [Fact]
    public async Task ConcurrentSameIdReplacesKeepPayloadAndReceiptConsistent()
    {
        var root = Path.Combine(_root, "assets-concurrent");
        var installerA = new AssetPackageInstaller(root);
        var installerB = new AssetPackageInstaller(root);
        var initial = WriteZip(
            "initial.zip",
            ("assets.json", DiagnosticsManifest("library.concurrent", "1.0.0")),
            ("rules.json", ValidRules("library.concurrent", title: "Initial", literal: "INITIAL")));
        await installerA.InstallAsync(initial, Sha256(initial));

        for (var index = 0; index < 6; index++)
        {
            var markerA = $"AAAA-{index}";
            var markerB = $"BBBB-{index}";
            var archiveA = WriteZip(
                $"a-{index}.zip",
                ("assets.json", DiagnosticsManifest("library.concurrent", "1.0.0")),
                ("rules.json", ValidRules("library.concurrent", title: markerA, literal: "BOOM")));
            var archiveB = WriteZip(
                $"b-{index}.zip",
                ("assets.json", DiagnosticsManifest("library.concurrent", "1.0.0")),
                ("rules.json", ValidRules("library.concurrent", title: markerB, literal: "BOOM")));
            var shaA = Sha256(archiveA);
            var shaB = Sha256(archiveB);
            var installs = new[]
            {
                installerA.InstallAsync(archiveA, shaA, replace: true),
                installerB.InstallAsync(archiveB, shaB, replace: true),
            };

            await Task.WhenAll(installs);

            var payload = File.ReadAllText(Path.Combine(
                root, "library.concurrent", "1.0.0", "rules.json"));
            using var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(
                root, ".receipts", "library.concurrent.json")));
            var recorded = receipt.RootElement.GetProperty("sha256").GetString();
            if (payload.Contains(markerA, StringComparison.Ordinal))
            {
                recorded.Should().Be(shaA);
                payload.Should().NotContain(markerB);
            }
            else
            {
                payload.Should().Contain(markerB);
                recorded.Should().Be(shaB);
            }
        }
    }

    private string WritePack(string name, string id, string version) =>
        WriteZip(
            name,
            ("assets.json", DiagnosticsManifest(id, version)),
            ("rules.json", ValidRules(id, version)));

    private static string DiagnosticsManifest(string id, string version) =>
        $$"""
        {"schemaVersion":1,"id":"{{id}}","version":"{{version}}","kind":"diagnostics",
         "displayName":"Library rules","entry":"rules.json"}
        """;

    private static string ValidRules(
        string id,
        string version = "1.0.0",
        string title = "Boom",
        string literal = "BOOM") =>
        $$"""
        {
          "schemaVersion": 1,
          "kind": "diagnostics-rule-pack",
          "id": "{{id}}",
          "version": "{{version}}",
          "displayName": "Library rules",
          "namespace": "library",
          "gameIds": ["eco:example"],
          "rules": [{
            "id": "log.boom",
            "severity": "error",
            "title": "{{title}}",
            "detail": "Boom detail",
            "match": [{ "all": [{ "literal": "{{literal}}" }] }]
          }]
        }
        """;

    private string WriteZip(string name, params (string Name, string Content)[] entries) =>
        WriteZipBytes(
            name,
            entries.Select(item => (
                item.Name,
                System.Text.Encoding.UTF8.GetBytes(item.Content))).ToArray());

    private string WriteZipBytes(string name, params (string Name, byte[] Content)[] entries)
    {
        var path = Path.Combine(_root, name);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = zip.CreateEntry(entryName);
            using var output = entry.Open();
            output.Write(content);
        }
        return path;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
    }
}
