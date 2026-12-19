using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Modules.Tests;

public sealed class ModuleRegistryStrictShapeTests
{
    [Fact]
    public void RegistrySchemaThreeSignsAndRoundTripsSortedTriggers()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var document = new ModuleRegistryDocument(
            Name: "Trigger registry",
            IssuedAt: now,
            ExpiresAt: now.AddDays(30),
            Modules:
            [
                new ModuleRegistryEntry(
                    "test.mod",
                    "1.0.0",
                    "extension",
                    "Test module",
                    "A test module.",
                    new ModuleRegistryPackage(
                        "packages/test.mod-1.0.0.tar.gz", new string('a', 64)),
                    Platforms: ["linux"],
                    Triggers:
                    [
                        ApplicationTriggerIds.AppInstalledDiscord,
                        ApplicationTriggerIds.AppInstalledSteam,
                    ]),
            ]);
        var canonical = document.Canonical();
        canonical.Split('\n')
            .Single(line => line.StartsWith("test.mod\t", StringComparison.Ordinal))
            .Should().EndWith("\tlinux\tapp-installed:discord,app-installed:steam");
        var signed = document with
        {
            Signature = Convert.ToBase64String(key.SignData(
                document.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        var json = JsonSerializer.Serialize(signed);

        var loaded = ModuleRegistry.Load(
            json,
            "trigger-registry.json",
            key,
            allowUnsigned: false,
            offlineGraceDays: 0,
            now,
            out var error);
        error.Should().BeNull();
        loaded.Should().NotBeNull();
        loaded!.Document.SchemaVersion.Should().Be(3);
        loaded.Document.Modules!.Single().Triggers.Should().Equal(
            ApplicationTriggerIds.AppInstalledDiscord,
            ApplicationTriggerIds.AppInstalledSteam);

        var tampered = ModuleRegistry.Load(
            json.Replace(
                "app-installed:steam",
                "app-installed:epic",
                StringComparison.Ordinal),
            "trigger-registry.json",
            key,
            allowUnsigned: false,
            offlineGraceDays: 0,
            now,
            out var tamperedError);
        tampered.Should().BeNull();
        tamperedError.Should().Contain("signature is invalid");
    }

    [Fact]
    public void RegistryCanonicalSortsTriggersDeterministically()
    {
        var document = new ModuleRegistryDocument(
            Name: "Trigger registry",
            IssuedAt: DateTimeOffset.UnixEpoch,
            ExpiresAt: DateTimeOffset.UnixEpoch.AddDays(1),
            Modules:
            [
                new ModuleRegistryEntry(
                    "test.mod",
                    "1.0.0",
                    "extension",
                    "Test module",
                    "A test module.",
                    new ModuleRegistryPackage(
                        "packages/test.mod-1.0.0.tar.gz", new string('a', 64)),
                    Triggers:
                    [
                        ApplicationTriggerIds.AppInstalledSteam,
                        ApplicationTriggerIds.AppInstalledDiscord,
                    ]),
            ]);

        document.Canonical().Split('\n')
            .Single(line => line.StartsWith("test.mod\t", StringComparison.Ordinal))
            .Should().EndWith("\t\tapp-installed:discord,app-installed:steam");
    }

    [Theory]
    [InlineData("""["app-installed:uplay"]""", "unknown trigger")]
    [InlineData("""["App-Installed:steam"]""", "invalid trigger")]
    [InlineData("""["app-installed:steam","app-installed:steam"]""", "twice")]
    [InlineData("""["app-installed:steam","app-installed:discord"]""", "sorted ordinally")]
    [InlineData("""["app-installed:steam","app-installed:steam","app-installed:steam","app-installed:steam","app-installed:steam","app-installed:steam","app-installed:steam","app-installed:steam","app-installed:steam"]""", "more than 8 triggers")]
    public void RegistryRejectsMalformedDuplicateOverBoundOrUnsortedTriggers(
        string triggersJson,
        string expectedError)
    {
        var json = $$"""
            {"schemaVersion":3,"kind":"re.module-registry","name":"Trigger registry","issuedAt":"2026-01-01T00:00:00Z","expiresAt":"2026-02-01T00:00:00Z","signatureAlgorithm":"ecdsa-p256-sha256","modules":[{"id":"test.mod","version":"1.0.0","kind":"extension","displayName":"Test module","summary":"A test module.","package":{"url":"packages/test.mod-1.0.0.tar.gz","sha256":"{{new string('a', 64)}}"},"minHostApi":1,"triggers":{{triggersJson}}}]}
            """;

        var registry = ModuleRegistry.Load(
            json,
            "trigger-registry.json",
            keys: null,
            allowUnsigned: true,
            offlineGraceDays: 0,
            DateTimeOffset.UtcNow,
            out var error);

        registry.Should().BeNull();
        error.Should().Contain(expectedError);
    }

    [Fact]
    public void RegistryRejectsMissingAndDuplicateSchemaVersion()
    {
        var missing = """
            {"kind":"re.module-registry","name":"Empty","issuedAt":"2026-01-01T00:00:00Z","expiresAt":"2026-02-01T00:00:00Z","signatureAlgorithm":"ecdsa-p256-sha256","modules":[]}
            """;
        ModuleRegistry.Load(
                missing,
                "missing.json",
                keys: null,
                allowUnsigned: true,
                offlineGraceDays: 0,
                DateTimeOffset.UtcNow,
                out var missingError)
            .Should().BeNull();
        missingError.Should().Contain("missing schemaVersion");

        var duplicate = """
            {"schemaVersion":3,"schemaVersion":3,"kind":"re.module-registry","name":"Empty","issuedAt":"2026-01-01T00:00:00Z","expiresAt":"2026-02-01T00:00:00Z","signatureAlgorithm":"ecdsa-p256-sha256","modules":[]}
            """;
        ModuleRegistry.Load(
                duplicate,
                "duplicate.json",
                keys: null,
                allowUnsigned: true,
                offlineGraceDays: 0,
                DateTimeOffset.UtcNow,
                out var duplicateError)
            .Should().BeNull();
        duplicateError.Should().Contain("duplicate JSON property 'schemaVersion'");
    }

    [Fact]
    public void RegistryIndexRejectsMissingAndDuplicateSchemaVersion()
    {
        var missing = """
            {"kind":"re.module-registry-index","name":"Empty","issuedAt":"2026-01-01T00:00:00Z","expiresAt":"2026-02-01T00:00:00Z","signatureAlgorithm":"ecdsa-p256-sha256","registries":[]}
            """;
        ModuleRegistryIndex.Load(
                missing,
                "missing-index.json",
                keys: null,
                allowUnsigned: true,
                offlineGraceDays: 0,
                DateTimeOffset.UtcNow,
                out var missingError)
            .Should().BeNull();
        missingError.Should().Contain("missing schemaVersion");

        var duplicate = """
            {"schemaVersion":2,"schemaVersion":2,"kind":"re.module-registry-index","name":"Empty","issuedAt":"2026-01-01T00:00:00Z","expiresAt":"2026-02-01T00:00:00Z","signatureAlgorithm":"ecdsa-p256-sha256","registries":[]}
            """;
        ModuleRegistryIndex.Load(
                duplicate,
                "duplicate-index.json",
                keys: null,
                allowUnsigned: true,
                offlineGraceDays: 0,
                DateTimeOffset.UtcNow,
                out var duplicateError)
            .Should().BeNull();
        duplicateError.Should().Contain("duplicate JSON property 'schemaVersion'");
    }
}
