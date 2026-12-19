using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class ModuleRevocationAdmissionTests : IDisposable
{
    private const string Domain = "acme.community";
    private const string RevokedId = "acme.games/game";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Issued = Now.AddHours(-1);
    private static readonly DateTimeOffset Expires = Now.AddDays(1);
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(60);
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "rook-revocation-admission-tests",
        Guid.NewGuid().ToString("N"));

    public ModuleRevocationAdmissionTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void VerifiedRevocationsMatchWildcardVersionAndDigestEntries()
    {
        var evidence = Evidence(
            [
                new ModuleRevocationV2Entry(RevokedId, Version: "1.2.3", Reason: "withdrawn"),
            ]);
        ModuleRevocationV2AdmissionGate.TryCreate(
                [evidence],
                Skew,
                out var gate,
                out var error)
            .Should().BeTrue(error);
        var allowedId = gate!.Check(
            new ModuleManifest { Id = "acme.games/other", Version = "1.2.3" },
            packageDigest: null,
            Now);
        allowedId.Admitted.Should().BeTrue();

        var wrongVersion = gate.Check(
            new ModuleManifest { Id = RevokedId, Version = "2.0.0" },
            packageDigest: null,
            Now);
        wrongVersion.Admitted.Should().BeTrue();

        var revoked = gate.Check(
            new ModuleManifest { Id = RevokedId, Version = "1.2.3" },
            packageDigest: null,
            Now);
        revoked.Admitted.Should().BeFalse();
        revoked.Code.Should().Be(ModuleRevocationV2AdmissionGate.RevokedCode);
        revoked.Detail.Should().Contain("withdrawn");

        var wildcardEvidence = Evidence(
            [
                new ModuleRevocationV2Entry(RevokedId, Reason: "all versions"),
            ]);
        ModuleRevocationV2AdmissionGate.TryCreate(
                [wildcardEvidence],
                Skew,
                out var wildcardGate,
                out var wildcardError)
            .Should().BeTrue(wildcardError);
        var wildcard = wildcardGate!.Check(
            new ModuleManifest { Id = RevokedId, Version = "9.9.9" },
            packageDigest: null,
            Now);
        wildcard.Admitted.Should().BeFalse();
        wildcard.Code.Should().Be(ModuleRevocationV2AdmissionGate.RevokedCode);

        var digest = new string('d', 64);
        var digestEvidence = Evidence(
            [
                new ModuleRevocationV2Entry(RevokedId, Sha256: digest, Reason: "bad build"),
            ]);
        ModuleRevocationV2AdmissionGate.TryCreate(
                [digestEvidence],
                Skew,
                out var digestGate,
                out var digestError)
            .Should().BeTrue(digestError);
        var digestUnknown = digestGate!.Check(
            new ModuleManifest { Id = RevokedId, Version = "1.0.0" },
            packageDigest: null,
            Now);
        digestUnknown.Admitted.Should().BeFalse();
        digestUnknown.Code.Should().Be(ModuleRevocationV2AdmissionGate.DigestUnavailableCode);

        var digestDifferent = digestGate.Check(
            new ModuleManifest { Id = RevokedId, Version = "1.0.0" },
            packageDigest: new string('e', 64),
            Now);
        digestDifferent.Admitted.Should().BeTrue();

        var digestMatch = digestGate.Check(
            new ModuleManifest { Id = RevokedId, Version = "1.0.0" },
            packageDigest: digest,
            Now);
        digestMatch.Admitted.Should().BeFalse();
        digestMatch.Code.Should().Be(ModuleRevocationV2AdmissionGate.RevokedCode);
    }

    [Fact]
    public void GateFailsClosedForExpiredOrMalformedEvidence()
    {
        var evidence = Evidence(
            [
                new ModuleRevocationV2Entry(RevokedId, Reason: "withdrawn"),
            ],
            expiresAt: Now.AddMinutes(1));
        ModuleRevocationV2AdmissionGate.TryCreate(
                [evidence],
                Skew,
                out var gate,
                out var error)
            .Should().BeTrue(error);
        var expired = gate!.Check(
            new ModuleManifest { Id = "acme.games/other", Version = "1.0.0" },
            packageDigest: null,
            Now.AddMinutes(2));
        expired.Admitted.Should().BeFalse();
        expired.Code.Should().Be(ModuleRevocationV2AdmissionGate.ExpiredCode);

        ModuleRevocationV2AdmissionGate.TryCreate(
                [evidence with { Verification = evidence.Verification with { SignatureVerified = false } }],
                Skew,
                out var forgedGate,
                out var forgedError)
            .Should().BeFalse();
        forgedGate.Should().BeNull();
        forgedError.Should().Contain("verified");

        ModuleRevocationV2AdmissionGate.TryCreate(
                [evidence with { Verification = evidence.Verification with { Digest = new string('0', 64) } }],
                Skew,
                out var digestGate,
                out var digestError)
            .Should().BeFalse();
        digestGate.Should().BeNull();
        digestError.Should().Contain("digest");

        var conflicting = Evidence(
            [
                new ModuleRevocationV2Entry(RevokedId, Reason: "different reason"),
            ],
            sequence: 1);
        ModuleRevocationV2AdmissionGate.TryCreate(
                [evidence, conflicting],
                Skew,
                out var conflictGate,
                out var conflictError)
            .Should().BeFalse();
        conflictGate.Should().BeNull();
        conflictError.Should().Contain("Conflicting");
    }

    [Fact]
    public void LoaderRefusesRevokedModuleBeforeAssemblyProbingAndAdmitsAllowedModule()
    {
        using var tree = new TempTree();
        var modules = tree.PathFor("modules");
        CopySampleModule(Path.Combine(modules, "external-sample"));

        var revoked = Evidence(
            [
                new ModuleRevocationV2Entry("external-sample", Reason: "withdrawn"),
            ],
            namespaces: ["external-sample"]);
        ModuleRevocationV2AdmissionGate.TryCreate(
                [revoked],
                Skew,
                out var revokedGate,
                out var revokedError)
            .Should().BeTrue(revokedError);

        using var refused = LauncherModuleLoader.Load(
            modules,
            new ModuleServices(),
            authority: null,
            now: Now,
            revocationGate: revokedGate);
        refused.Modules.Should().BeEmpty();
        refused.Errors.Should().ContainSingle(error =>
            error.Contains("refused by revocation admission", StringComparison.Ordinal)
            && error.Contains(ModuleRevocationV2AdmissionGate.RevokedCode, StringComparison.Ordinal));

        var allowed = Evidence(
            [
                new ModuleRevocationV2Entry("acme.games/other", Reason: "other module"),
            ]);
        ModuleRevocationV2AdmissionGate.TryCreate(
                [allowed],
                Skew,
                out var allowedGate,
                out var allowedError)
            .Should().BeTrue(allowedError);
        using var loaded = LauncherModuleLoader.Load(
            modules,
            new ModuleServices(),
            authority: null,
            now: Now,
            revocationGate: allowedGate);
        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle().Which.Module.Id.Should().Be("external-sample");
    }

    [Fact]
    public void LoaderPassesTheRealEntryDigestToTheRevocationGate()
    {
        using var tree = new TempTree();
        var modules = tree.PathFor("modules");
        var directory = Path.Combine(modules, "external-sample");
        CopySampleModule(directory);
        var manifest = ModuleManifestReader.TryRead(directory, out var parsed, out var error);
        manifest.Should().BeTrue(error);
        var digest = Convert.ToHexStringLower(SHA256.HashData(
            File.ReadAllBytes(Path.Combine(directory, parsed.Assembly))));

        var gateEvidence = Evidence(
            [new ModuleRevocationV2Entry("external-sample", Sha256: digest, Reason: "bad build")],
            namespaces: ["external-sample"]);
        ModuleRevocationV2AdmissionGate.TryCreate(
                [gateEvidence],
                Skew,
                out var gate,
                out var gateError)
            .Should().BeTrue(gateError);

        using var refused = LauncherModuleLoader.Load(
            modules,
            new ModuleServices(),
            authority: null,
            now: Now,
            revocationGate: gate);
        refused.Modules.Should().BeEmpty();
        refused.Errors.Should().ContainSingle(item =>
            item.Contains(ModuleRevocationV2AdmissionGate.RevokedCode, StringComparison.Ordinal));
    }

    [Fact]
    public void LoaderNeverHashesAssemblyPathsOutsideTheModuleDirectory()
    {
        using var tree = new TempTree();
        var modules = tree.PathFor("modules");
        var moduleDir = Path.Combine(modules, "escape-module");
        Directory.CreateDirectory(moduleDir);
        var outside = Path.Combine(tree.Root, "outside.dll");
        File.WriteAllBytes(outside, [0x4d, 0x5a, 0x01, 0x02]);
        var gate = new RecordingGate();
        foreach (var assembly in new[] { "../outside.dll", outside })
        {
            File.WriteAllText(
                Path.Combine(moduleDir, "module.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 5,
                    packageFormat = 2,
                    id = "escape-module",
                    version = "1.0.0",
                    assembly,
                    entry = "Escape.Module",
                    minHostApi = 5,
                }));

            using var loaded = LauncherModuleLoader.Load(
                modules,
                new ModuleServices(),
                authority: null,
                now: Now,
                revocationGate: gate);

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(item =>
                item.Contains("escapes its module directory", StringComparison.Ordinal));
            gate.Calls.Should().Be(0,
                "a path escaping the module directory must be refused before hashing");
        }
    }

    private sealed class RecordingGate : IModuleRevocationAdmissionGate
    {
        internal int Calls { get; private set; }

        public ModuleRevocationAdmissionDecision Check(
            ModuleManifest manifest,
            string? packageDigest,
            DateTimeOffset now)
        {
            Calls++;
            return ModuleRevocationAdmissionDecision.Allow;
        }
    }

    private static ModuleVerifiedRevocationEvidence Evidence(
        IReadOnlyList<ModuleRevocationV2Entry> revoked,
        long sequence = 1,
        DateTimeOffset? expiresAt = null,
        IReadOnlyList<string>? namespaces = null)
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var ownership = Ownership(
            namespaces ?? ["acme.games"],
            publisherKey,
            revocationKey);
        var enrollment = SignEnrollment(enrollmentKey, [ownership]);
        var document = SignRevocation(
            revocationKey,
            Domain,
            sequence,
            Issued,
            expiresAt ?? Expires,
            revoked);
        var verification = ModuleRevocationV2.Verify(
            document,
            enrollment,
            revocationKey,
            enrollmentKey,
            ModuleRevocationV2.ComputeFingerprint(enrollmentKey),
            Now,
            Skew,
            out var error);
        verification.Should().NotBeNull(error);
        return new ModuleVerifiedRevocationEvidence(enrollment, verification!);
    }

    private static ModuleDomainEnrollmentDocument SignEnrollment(
        ECDsa signer,
        IReadOnlyList<ModuleDomainOwnership> domains)
    {
        var unsigned = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            Issued,
            Expires,
            domains,
            ModuleRevocationV2.SignatureAlgorithm);
        var input = ModuleRevocationV2.SignatureInputBytes(
            ModuleRevocationV2.CanonicalUnsignedBytes(unsigned));
        return unsigned with
        {
            Signature = Convert.ToBase64String(signer.SignData(
                input,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
    }

    private static ModuleRevocationV2Document SignRevocation(
        ECDsa signer,
        string domain,
        long sequence,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        IReadOnlyList<ModuleRevocationV2Entry> revoked)
    {
        var unsigned = new ModuleRevocationV2Document(
            ModuleRevocationV2.RevocationSchemaVersion,
            ModuleRevocationV2.RevocationKind,
            domain,
            sequence,
            issuedAt,
            expiresAt,
            ModuleRevocationV2.ComputeFingerprint(signer),
            revoked,
            ModuleRevocationV2.SignatureAlgorithm);
        var input = ModuleRevocationV2.SignatureInputBytes(
            ModuleRevocationV2.CanonicalUnsignedBytes(unsigned));
        return unsigned with
        {
            Signature = Convert.ToBase64String(signer.SignData(
                input,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
    }

    private static ModuleDomainOwnership Ownership(
        IReadOnlyList<string> namespaces,
        ECDsa publisherKey,
        ECDsa revocationKey) => new(
        Domain,
        "community",
        namespaces,
        ModuleTrustVerifier.ComputeSignerHash(publisherKey),
        ModuleTrustVerifier.ComputeSignerHash(revocationKey));

    private static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static void CopySampleModule(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = Path.GetDirectoryName(
            typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)), true);
        var manifest = JsonNode.Parse(File.ReadAllText(SampleManifest()))!.AsObject();
        File.WriteAllText(
            Path.Combine(directory, ModuleManifest.FileName),
            manifest.ToJsonString());
    }

    private static string SampleManifest()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName,
                "samples",
                "Re.Sample.ExternalModule",
                "module.json");
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException("The external sample manifest was not found.");
    }

    private sealed class TempTree : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("rook-revocation-admission-").FullName;

        internal string Root => _root;

        internal string PathFor(string name) =>
            Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
