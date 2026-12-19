using System.Security.Cryptography;
using FluentAssertions;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class ModuleRevocationStartupTests : IDisposable
{
    private const string Domain = "acme.community";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "rook-revocation-startup-tests",
        Guid.NewGuid().ToString("N"));

    public ModuleRevocationStartupTests() => Directory.CreateDirectory(_root);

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

    [Fact]
    public void StartupRequiresVerifiedEnrollmentAndWritesSequenceWatermark()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollmentPath = WriteEnrollment(enrollmentKey, publisherKey, revocationKey);
        var revocationPath = WriteRevocation(revocationKey, sequence: 4);
        var watermarkPath = Path.Combine(_root, "cache", "revocations.watermark");
        var policy = Policy(enrollmentKey, revocationKey);

        ModuleRevocationStartupLoad.TryLoad(
                revocationPath,
                enrollmentPath,
                policy,
                watermarkPath,
                Now,
                out var list,
                out var gate,
                out var error)
            .Should().BeTrue(error);
        list.Should().NotBeNull();
        gate.Should().NotBeNull();
        ModuleRevocationWatermark.TryRead(watermarkPath, out var watermark, out var readError)
            .Should().BeTrue(readError);
        watermark!.Sequence.Should().Be(4);
        watermark.Domain.Should().Be(Domain);

        // Replay of a lower sequence is refused even when its issuedAt is newer.
        WriteRevocation(revocationKey, sequence: 3, issuedAt: Now.AddMinutes(-5));
        ModuleRevocationStartupLoad.TryLoad(
                revocationPath,
                enrollmentPath,
                policy,
                watermarkPath,
                Now,
                out _,
                out var replayGate,
                out var replayError)
            .Should().BeFalse();
        replayGate.Should().BeNull();
        replayError.Should().Contain("older than").And.Contain("watermark");

        // Same sequence with a different signed document conflicts.
        WriteRevocation(
            revocationKey,
            sequence: 4,
            revoked: [new ModuleRevocationV2Entry("acme.games/game", Reason: "changed")]);
        ModuleRevocationStartupLoad.TryLoad(
                revocationPath,
                enrollmentPath,
                policy,
                watermarkPath,
                Now,
                out _,
                out _,
                out var conflictError)
            .Should().BeFalse();
        conflictError.Should().Contain("conflicts");

        // A corrupt watermark fails closed instead of resetting the ordering state.
        File.WriteAllText(watermarkPath, "{not-json");
        WriteRevocation(revocationKey, sequence: 5);
        ModuleRevocationStartupLoad.TryLoad(
                revocationPath,
                enrollmentPath,
                policy,
                watermarkPath,
                Now,
                out _,
                out var corruptGate,
                out var corruptError)
            .Should().BeFalse();
        corruptGate.Should().BeNull();
        corruptError.Should().Contain("watermark");
    }

    [Fact]
    public void StartupAcceptsExpiredDocumentWithinOfflineGraceAndRefusesBeyondIt()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollmentPath = WriteEnrollment(enrollmentKey, publisherKey, revocationKey);
        var watermarkPath = Path.Combine(_root, "cache", "revocations.watermark");
        var policy = Policy(enrollmentKey, revocationKey) with { OfflineGraceDays = 30 };

        // Expired yesterday but inside the 30-day offline grace.
        var withinGrace = WriteRevocation(
            revocationKey,
            sequence: 1,
            issuedAt: Now.AddDays(-2),
            expiresAt: Now.AddDays(-1));
        ModuleRevocationStartupLoad.TryLoad(
                withinGrace,
                enrollmentPath,
                policy,
                watermarkPath,
                Now,
                out var list,
                out var gate,
                out var error)
            .Should().BeTrue(error);
        list.Should().NotBeNull();
        gate!.Check(
                new ModuleManifest { Id = "acme.games/other", Version = "1.0.0" },
                packageDigest: null,
                Now)
            .Admitted.Should().BeTrue(
                "admission must use the same offline grace as startup verification");

        // Expired beyond the grace window must fail closed.
        var beyondGrace = WriteRevocation(
            revocationKey,
            sequence: 2,
            issuedAt: Now.AddDays(-33),
            expiresAt: Now.AddDays(-31));
        ModuleRevocationStartupLoad.TryLoad(
                beyondGrace,
                enrollmentPath,
                policy,
                watermarkPath,
                Now,
                out _,
                out var refusedGate,
                out var refusedError)
            .Should().BeFalse();
        refusedGate.Should().BeNull();
        refusedError.Should().Contain("expired");
    }

    [Fact]
    public void StartupRejectsAnEnrollmentWithAnInvalidSignature()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollmentPath = WriteEnrollment(enrollmentKey, publisherKey, revocationKey);
        var bytes = File.ReadAllBytes(enrollmentPath);
        // Replace the signature with another validly shaped signature produced by a different key.
        using var attacker = NewKey();
        var unsigned = ModuleRevocationV2.LoadEnrollment(bytes, out _)!;
        var unsignedOnly = unsigned with { Signature = null };
        var input = ModuleRevocationV2.SignatureInputBytes(
            ModuleRevocationV2.CanonicalUnsignedBytes(unsignedOnly));
        var forged = unsignedOnly with
        {
            Signature = Convert.ToBase64String(attacker.SignData(
                input,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        File.WriteAllBytes(enrollmentPath, ModuleRevocationV2.CanonicalDocumentBytes(forged));
        var revocationPath = WriteRevocation(revocationKey, sequence: 1);
        var watermarkPath = Path.Combine(_root, "cache", "revocations.watermark");

        ModuleRevocationStartupLoad.TryLoad(
                revocationPath,
                enrollmentPath,
                Policy(enrollmentKey, revocationKey),
                watermarkPath,
                Now,
                out _,
                out var gate,
                out var error)
            .Should().BeFalse();
        gate.Should().BeNull();
        error.Should().Contain("enrollment").And.Contain("signature");
        File.Exists(watermarkPath).Should().BeFalse();
    }

    [Fact]
    public void ProductionVerifyRejectsAnUnverifiedEnrollmentSignature()
    {
        using var enrollmentKey = NewKey();
        using var wrongEnrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollment = SignEnrollment(enrollmentKey, publisherKey, revocationKey);
        var document = SignRevocation(revocationKey, sequence: 1);

        var verification = ModuleRevocationV2.Verify(
            document,
            enrollment,
            revocationKey,
            wrongEnrollmentKey,
            ModuleRevocationV2.ComputeFingerprint(wrongEnrollmentKey),
            Now,
            TimeSpan.FromMinutes(5),
            out var error);
        verification.Should().BeNull();
        error.Should().Contain("enrollment").And.Contain("signature");
    }

    private static ModuleTrustPolicy Policy(ECDsa enrollmentKey, ECDsa revocationKey) =>
        new(ModuleTrustMode.Pinned)
        {
            RevocationPublicKeyPem = revocationKey.ExportSubjectPublicKeyInfoPem(),
            EnrollmentPublicKeyPem = enrollmentKey.ExportSubjectPublicKeyInfoPem(),
        };

    private ModuleRevocationV2Document SignRevocation(ECDsa signer, long sequence)
    {
        var unsigned = new ModuleRevocationV2Document(
            ModuleRevocationV2.RevocationSchemaVersion,
            ModuleRevocationV2.RevocationKind,
            Domain,
            sequence,
            Now.AddHours(-1),
            Now.AddDays(1),
            ModuleRevocationV2.ComputeFingerprint(signer),
            [new ModuleRevocationV2Entry("acme.games/game", Reason: "withdrawn")],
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

    private string WriteEnrollment(
        ECDsa enrollmentKey,
        ECDsa publisherKey,
        ECDsa revocationKey)
    {
        var enrollment = SignEnrollment(enrollmentKey, publisherKey, revocationKey);
        var path = Path.Combine(_root, "enrollment.json");
        File.WriteAllBytes(path, ModuleRevocationV2.CanonicalDocumentBytes(enrollment));
        return path;
    }

    private ModuleDomainEnrollmentDocument SignEnrollment(
        ECDsa signer,
        ECDsa publisherKey,
        ECDsa revocationKey)
    {
        var unsigned = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            Now.AddHours(-1),
            Now.AddDays(1),
            [new ModuleDomainOwnership(
                Domain,
                "community",
                ["acme.games"],
                ModuleRevocationV2.ComputeFingerprint(publisherKey),
                ModuleRevocationV2.ComputeFingerprint(revocationKey))],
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

    private string WriteRevocation(
        ECDsa signer,
        long sequence,
        DateTimeOffset? issuedAt = null,
        IReadOnlyList<ModuleRevocationV2Entry>? revoked = null,
        DateTimeOffset? expiresAt = null)
    {
        var input = issuedAt ?? Now.AddHours(-1);
        var unsigned = new ModuleRevocationV2Document(
            ModuleRevocationV2.RevocationSchemaVersion,
            ModuleRevocationV2.RevocationKind,
            Domain,
            sequence,
            input,
            expiresAt ?? Now.AddDays(1),
            ModuleRevocationV2.ComputeFingerprint(signer),
            revoked ?? [new ModuleRevocationV2Entry("acme.games/game", Reason: "withdrawn")],
            ModuleRevocationV2.SignatureAlgorithm);
        var bytes = ModuleRevocationV2.SignatureInputBytes(
            ModuleRevocationV2.CanonicalUnsignedBytes(unsigned));
        var signed = unsigned with
        {
            Signature = Convert.ToBase64String(signer.SignData(
                bytes,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        var path = Path.Combine(_root, "revocations.json");
        File.WriteAllBytes(path, ModuleRevocationV2.CanonicalDocumentBytes(signed));
        return path;
    }

    private static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);
}
