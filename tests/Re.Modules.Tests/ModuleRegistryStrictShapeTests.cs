using System.Text.Json;
using FluentAssertions;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class ModuleRegistryStrictShapeTests
{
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
            {"schemaVersion":2,"schemaVersion":2,"kind":"re.module-registry","name":"Empty","issuedAt":"2026-01-01T00:00:00Z","expiresAt":"2026-02-01T00:00:00Z","signatureAlgorithm":"ecdsa-p256-sha256","modules":[]}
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
