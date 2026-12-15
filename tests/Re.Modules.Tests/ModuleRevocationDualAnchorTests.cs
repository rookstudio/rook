using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Modules.Tests;

/// <summary>The revocation feed verifies against the current anchor and, during a rotation window,
/// the one configured previous anchor. A third key never verifies, and a malformed configured
/// anchor refuses the document before any of its entries are trusted.</summary>
public sealed class ModuleRevocationDualAnchorTests
{
    [Fact]
    public void CurrentAnchorVerifiesTheDocument()
    {
        using var tree = new TempTree();
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = WriteKey(tree, "current", current);
        var documentPath = WriteRevocation(tree, current);

        var policy = new ModuleTrustPolicy()
        {
            RevocationPublicKeyPath = currentPath,
        };
        using var keys = ModuleTrustVerifier.LoadRevocationKeys(policy, out var keyError);
        var list = ModuleRevocationList.LoadWithKeys(
            documentPath,
            keys.Keys,
            keyError,
            TimeSpan.FromDays(30),
            DateTimeOffset.UtcNow,
            out var error);

        keyError.Should().BeNull();
        error.Should().BeNull();
        list.Should().NotBeNull();
        list!.Match("external-sample", "1.0.0", null).Should().Contain("withdrawn");
    }

    [Fact]
    public void PreviousAnchorVerifiesDuringTheRotationWindow()
    {
        using var tree = new TempTree();
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = WriteKey(tree, "current", current);
        var previousPath = WriteKey(tree, "previous", previous);
        // The document still carries the old anchor's signature while consumers switch over.
        var documentPath = WriteRevocation(tree, previous);

        var policy = new ModuleTrustPolicy()
        {
            RevocationPublicKeyPath = currentPath,
            RevocationPreviousPublicKeyPath = previousPath,
        };
        policy.HasSeparateRevocationAnchor.Should().BeTrue();
        using var keys = ModuleTrustVerifier.LoadRevocationKeys(policy, out var keyError);
        var list = ModuleRevocationList.LoadWithKeys(
            documentPath,
            keys.Keys,
            keyError,
            TimeSpan.FromDays(30),
            DateTimeOffset.UtcNow,
            out var error);

        keyError.Should().BeNull();
        keys.Keys.Select(key => key.Id).Should().Equal("revocation", "revocation-previous");
        error.Should().BeNull();
        list.Should().NotBeNull();
        list!.Match("external-sample", "1.0.0", null).Should().Contain("withdrawn");
    }

    [Fact]
    public void CurrentAnchorStillVerifiesWhileThePreviousAnchorIsConfigured()
    {
        using var tree = new TempTree();
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = WriteKey(tree, "current", current);
        var previousPath = WriteKey(tree, "previous", previous);
        var documentPath = WriteRevocation(tree, current);

        var policy = new ModuleTrustPolicy()
        {
            RevocationPublicKeyPath = currentPath,
            RevocationPreviousPublicKeyPath = previousPath,
        };
        using var keys = ModuleTrustVerifier.LoadRevocationKeys(policy, out var keyError);
        var list = ModuleRevocationList.LoadWithKeys(
            documentPath,
            keys.Keys,
            keyError,
            TimeSpan.FromDays(30),
            DateTimeOffset.UtcNow,
            out var error);

        error.Should().BeNull();
        list.Should().NotBeNull();
    }

    [Fact]
    public void AThirdUnconfiguredKeyIsRefused()
    {
        using var tree = new TempTree();
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = WriteKey(tree, "current", current);
        var previousPath = WriteKey(tree, "previous", previous);
        var documentPath = WriteRevocation(tree, foreign);

        var policy = new ModuleTrustPolicy()
        {
            RevocationPublicKeyPath = currentPath,
            RevocationPreviousPublicKeyPath = previousPath,
        };
        using var keys = ModuleTrustVerifier.LoadRevocationKeys(policy, out var keyError);
        var list = ModuleRevocationList.LoadWithKeys(
            documentPath,
            keys.Keys,
            keyError,
            TimeSpan.FromDays(30),
            DateTimeOffset.UtcNow,
            out var error);

        list.Should().BeNull();
        error.Should().NotBeNull()
            .And.Contain("signature")
            .And.Contain("does not match any of the 2");
    }

    [Fact]
    public void AMalformedPreviousAnchorFailsClosedBeforeTheDocumentIsAccepted()
    {
        using var tree = new TempTree();
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = WriteKey(tree, "current", current);
        var malformedPath = tree.PathFor("keys/previous.pem");
        Directory.CreateDirectory(Path.GetDirectoryName(malformedPath)!);
        File.WriteAllText(malformedPath, "not a public key");
        // Signed by the valid current anchor, which must not rescue a broken rotation config.
        var documentPath = WriteRevocation(tree, current);

        var policy = new ModuleTrustPolicy()
        {
            RevocationPublicKeyPath = currentPath,
            RevocationPreviousPublicKeyPath = malformedPath,
        };
        using var keys = ModuleTrustVerifier.LoadRevocationKeys(policy, out var keyError);

        keyError.Should().NotBeNull().And.Contain("revocation-previous");
        keys.Keys.Should().BeEmpty();

        var list = ModuleRevocationList.LoadWithKeys(
            documentPath,
            keys.Keys,
            keyError,
            TimeSpan.FromDays(30),
            DateTimeOffset.UtcNow,
            out var error);

        list.Should().BeNull();
        error.Should().NotBeNull().And.Contain("cannot be verified");
    }

    [Fact]
    public void PinnedLoadRefusesWhenThePreviousAnchorIsMalformed()
    {
        using var tree = new TempTree();
        var modulesRoot = tree.PathFor("modules");
        var moduleDirectory = Path.Combine(modulesRoot, "external-sample");
        using var moduleKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CopySampleAssembly(moduleDirectory);
        WriteSignedManifest(moduleDirectory, moduleKey);
        var moduleKeyPath = WriteKey(tree, "module", moduleKey);

        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = WriteKey(tree, "current", current);
        var malformedPath = tree.PathFor("keys/previous.pem");
        Directory.CreateDirectory(Path.GetDirectoryName(malformedPath)!);
        File.WriteAllText(malformedPath, "not a public key");
        var documentPath = WriteRevocation(tree, current);

        var policy = new ModuleTrustPolicy(ModuleTrustMode.Pinned, moduleKeyPath)
        {
            RevocationPath = documentPath,
            RevocationPublicKeyPath = currentPath,
            RevocationPreviousPublicKeyPath = malformedPath,
        };

        var loaded = LauncherModuleLoader.Load(modulesRoot, new ModuleServices(), policy);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error => error.Contains("revocation-previous"));
    }

    [Fact]
    public void LoaderUsesThePreviousAnchorDuringTheRotationWindow()
    {
        using var tree = new TempTree();
        var modulesRoot = tree.PathFor("modules");
        var moduleDirectory = Path.Combine(modulesRoot, "external-sample");
        using var moduleKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CopySampleAssembly(moduleDirectory);
        WriteSignedManifest(moduleDirectory, moduleKey);
        var moduleKeyPath = WriteKey(tree, "module", moduleKey);

        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var previous = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = WriteKey(tree, "current", current);
        var previousPath = WriteKey(tree, "previous", previous);
        var documentPath = WriteRevocation(tree, previous);

        var policy = new ModuleTrustPolicy(ModuleTrustMode.Pinned, moduleKeyPath)
        {
            RevocationPath = documentPath,
            RevocationPublicKeyPath = currentPath,
            RevocationPreviousPublicKeyPath = previousPath,
        };

        var loaded = LauncherModuleLoader.Load(modulesRoot, new ModuleServices(), policy);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error => error.Contains("is revoked"));
    }

    [Fact]
    public void NoSeparateAnchorKeepsTheModuleKeyFallback()
    {
        using var tree = new TempTree();
        using var moduleKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var moduleKeyPath = WriteKey(tree, "module", moduleKey);
        var documentPath = WriteRevocation(tree, moduleKey);

        var policy = new ModuleTrustPolicy(ModuleTrustMode.Pinned, moduleKeyPath);
        policy.HasSeparateRevocationAnchor.Should().BeFalse();
        policy.EffectiveRevocationKeys().Should().BeEmpty();
        using var revocationKeys = ModuleTrustVerifier.LoadRevocationKeys(policy, out var anchorError);
        anchorError.Should().BeNull();
        revocationKeys.Keys.Should().BeEmpty();

        using var moduleKeys = ModuleTrustVerifier.LoadPolicyKeys(policy, out var moduleKeyError);
        var list = ModuleRevocationList.LoadWithKeys(
            documentPath,
            moduleKeys.Keys,
            moduleKeyError,
            TimeSpan.FromDays(30),
            DateTimeOffset.UtcNow,
            out var error);

        error.Should().BeNull();
        list.Should().NotBeNull();
    }

    [Fact]
    public void RequiredRevocationWithAConfiguredLocalList_UsesThatList()
    {
        using var tree = new TempTree();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = WriteKey(tree, "module", key);
        var revocationPath = WriteRevocation(tree, key);
        var root = tree.PathFor("modules");
        var module = Path.Combine(root, "sample");
        Directory.CreateDirectory(module);
        File.WriteAllText(
            Path.Combine(module, "module.json"),
            """{"schemaVersion":1,"id":"sample","version":"1.0.0","assembly":"sample.dll","entry":"Sample","minHostApi":2}""");
        File.WriteAllBytes(Path.Combine(module, "sample.dll"), [0x4d, 0x5a]);
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)
        {
            RevocationPath = revocationPath,
            RequireRevocation = true,
        };

        var audit = ModuleTrustAudit.Inspect(root, policy);

        audit.Healthy.Should().BeTrue(string.Join("; ", audit.Errors));
        audit.Revocation.Should().Be("fresh");
        var package = ModuleTrustAudit.VerifyPackage(module, policy);
        package.Valid.Should().BeTrue(package.Error);
    }

    [Fact]
    public void FromEnvironmentReadsThePreviousRevocationAnchor()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_REVOCATION_TRUST_KEY" => "/keys/current.pem",
            "RL_REVOCATION_PREVIOUS_TRUST_KEY" => "/keys/previous.pem",
            _ => null,
        });

        policy.RevocationPublicKeyPath.Should().Be("/keys/current.pem");
        policy.RevocationPreviousPublicKeyPath.Should().Be("/keys/previous.pem");
        policy.HasSeparateRevocationAnchor.Should().BeTrue();
        policy.EffectiveRevocationKeys().Select(key => key.Id)
            .Should().Equal("revocation", "revocation-previous");
    }

    private static void CopySampleAssembly(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
        File.Copy(source, Path.Combine(directory, Path.GetFileName(source)), overwrite: true);
    }

    private static void WriteSignedManifest(string directory, ECDsa key)
    {
        const string assembly = "Re.Sample.ExternalModule.dll";
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, assembly));
        var files = Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
            .Where(path => !string.Equals(path, "module.json", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new ModuleSignedFile(
                path,
                ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, path))))
            .ToArray();
        var payload = new ModuleSignaturePayload(
            "external-sample",
            "1.0.0",
            digest,
            ModuleContract.Version,
            [])
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = files,
            Declarations = new ModuleSignatureDeclarations(
                1,
                Kind: null,
                Distribution: null,
                assembly,
                "Re.Sample.ExternalModule.ExternalModule",
                Execution: null,
                ContractVersion: null,
                After: [],
                AfterOptional: [],
                Settings: [],
                Capabilities: []),
        };
        var signature = Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                id = "external-sample",
                version = "1.0.0",
                assembly,
                entry = "Re.Sample.ExternalModule.ExternalModule",
                minHostApi = ModuleContract.Version,
                permissions = Array.Empty<string>(),
                sha256 = digest,
                signature,
                signatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
                signatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
                files,
            }));
    }

    private static string WriteKey(TempTree tree, string name, ECDsa key)
    {
        var path = tree.PathFor($"keys/{name}.pem");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, key.ExportSubjectPublicKeyInfoPem());
        return path;
    }

    private static string WriteRevocation(TempTree tree, ECDsa signer)
    {
        var now = DateTimeOffset.UtcNow;
        var document = new ModuleRevocationDocument(
            IssuedAt: now.AddHours(-1),
            ExpiresAt: now.AddDays(30),
            Revoked: [new ModuleRevocationEntry("external-sample", Reason: "withdrawn")]);
        var signed = document with
        {
            Signature = Convert.ToBase64String(signer.SignData(
                document.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        var path = tree.PathFor("revocations.json");
        File.WriteAllText(path, JsonSerializer.Serialize(signed));
        return path;
    }
}
