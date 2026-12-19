using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class ModuleRevocationV2Tests
{
    private const string CommunityDomain = "acme.community";
    private const string RevokedId = "acme.games/game";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(10_000);
    private static readonly DateTimeOffset Issued = Now.AddHours(-1);
    private static readonly DateTimeOffset Expires = Now.AddDays(1);
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(60);

    [Fact]
    public void SignedEnrollmentAndRevocationVerifyWithCanonicalDigest()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollment = SignEnrollment(
            enrollmentKey,
            [Ownership(CommunityDomain, "community", ["acme.games"], publisherKey, revocationKey)]);
        var document = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Issued,
            Expires,
            [
                new ModuleRevocationV2Entry(
                    RevokedId,
                    Version: "1.2.3",
                    Sha256: new string('d', 64),
                    Reason: "withdrawn"),
            ]);

        var verifiedEnrollment = ModuleRevocationV2.VerifyEnrollment(
            enrollment,
            enrollmentKey,
            ModuleRevocationV2.ComputeFingerprint(enrollmentKey),
            Now,
            Skew,
            out var enrollmentError);
        enrollmentError.Should().BeNull();
        verifiedEnrollment.Should().BeSameAs(enrollment);

        var digest = ModuleRevocationV2.ComputeDigest(document);
        digest.Should().HaveLength(64);
        var verification = ModuleRevocationV2.Verify(
            document,
            enrollment,
            revocationKey,
            enrollmentKey,
            ModuleRevocationV2.ComputeFingerprint(enrollmentKey),
            Now,
            Skew,
            out var error,
            expectedDigest: digest);
        error.Should().BeNull();
        verification.Should().NotBeNull();
        verification!.Document.Should().BeSameAs(document);
        verification.Ownership.Domain.Should().Be(CommunityDomain);
        verification.Digest.Should().Be(digest);
        verification.SignatureVerified.Should().BeTrue();
        verification.DigestVerified.Should().BeTrue();
        verification.CanonicalUnsignedJson.Should().Be(
            Encoding.UTF8.GetString(ModuleRevocationV2.CanonicalUnsignedBytes(document)));
        verification.CanonicalUnsignedJson.Should().NotContain("\"signature\":");
    }

    [Fact]
    public void EnrollmentCanonicalJsonRoundTripsAndRejectsNoncanonicalBytes()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollment = SignEnrollment(
            enrollmentKey,
            [
                Ownership(CommunityDomain, "community", ["acme.games"], publisherKey, revocationKey),
                Ownership("rook.launcher", "launcher", ["rook"], NewKey(), NewKey()),
            ]);
        var bytes = ModuleRevocationV2.CanonicalDocumentBytes(enrollment);

        var loaded = ModuleRevocationV2.LoadEnrollment(bytes, out var error);
        error.Should().BeNull();
        loaded.Should().BeEquivalentTo(enrollment);

        var text = Encoding.UTF8.GetString(bytes);
        var pretty = text.Replace("\"kind\":", " \"kind\":");
        ModuleRevocationV2.LoadEnrollment(Encoding.UTF8.GetBytes(pretty), out var prettyError)
            .Should().BeNull();
        prettyError.Should().Contain("canonical form");

        var unknown = JsonNode.Parse(text)!.AsObject();
        unknown["extra"] = true;
        ModuleRevocationV2.LoadEnrollment(unknown.ToJsonString(), out var unknownError)
            .Should().BeNull();
        unknownError.Should().Contain("unknown field");

        var duplicate = text.Replace(
            "\"kind\":\"re.module-domain-enrollment\"",
            "\"kind\":\"re.module-domain-enrollment\",\"kind\":\"re.module-domain-enrollment\"");
        ModuleRevocationV2.LoadEnrollment(duplicate, out var duplicateError).Should().BeNull();
        duplicateError.Should().Contain("duplicate field");

        var missing = JsonNode.Parse(text)!.AsObject();
        missing.Remove("signature");
        ModuleRevocationV2.LoadEnrollment(missing.ToJsonString(), out var missingError)
            .Should().BeNull();
        missingError.Should().Contain("missing required field");

        var bom = new byte[bytes.Length + 3];
        bom[0] = 0xEF;
        bom[1] = 0xBB;
        bom[2] = 0xBF;
        bytes.CopyTo(bom, 3);
        ModuleRevocationV2.LoadEnrollment(bom, out var bomError).Should().BeNull();
        bomError.Should().Contain("byte-order mark");

        ModuleRevocationV2.LoadEnrollment([], out var emptyError).Should().BeNull();
        emptyError.Should().Contain("empty");
        ModuleRevocationV2.LoadEnrollment(
                new string(' ', ModuleRevocationV2.MaxDocumentBytes + 1),
                out var oversizedError)
            .Should().BeNull();
        oversizedError.Should().Contain("exceeds");
    }

    [Fact]
    public void EnrollmentRejectsNamespaceOverlapAuthorityAndUnorderedFields()
    {
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var invalid = Ownership(CommunityDomain, "community", ["acme.games"], publisherKey, revocationKey);
        var overlap = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            Issued,
            Expires,
            [
                invalid,
                Ownership("acme.tools", "community", ["acme.games.tools"], NewKey(), NewKey()),
            ],
            ModuleRevocationV2.SignatureAlgorithm);
        ModuleRevocationV2.ValidateEnrollment(overlap, requireSignature: false)
            .Should().Contain("overlap");

        var reservedLauncher = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            Issued,
            Expires,
            [invalid, Ownership("rook.launcher", "community", ["rook"], NewKey(), NewKey())],
            ModuleRevocationV2.SignatureAlgorithm);
        ModuleRevocationV2.ValidateEnrollment(reservedLauncher, requireSignature: false)
            .Should().Contain("reserved launcher namespace");

        var unsortedDomains = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            Issued,
            Expires,
            [
                Ownership("rook.launcher", "launcher", ["rook"], NewKey(), NewKey()),
                invalid,
            ],
            ModuleRevocationV2.SignatureAlgorithm);
        ModuleRevocationV2.ValidateEnrollment(unsortedDomains, requireSignature: false)
            .Should().Contain("canonical sorted order");

        ModuleRevocationV2.ValidateEnrollment(
                new ModuleDomainEnrollmentDocument(
                    ModuleRevocationV2.EnrollmentSchemaVersion,
                    ModuleRevocationV2.EnrollmentKind,
                    Issued,
                    Expires,
                    [invalid with { Namespaces = ["acme.games", "acme.games.tools"] }],
                    ModuleRevocationV2.SignatureAlgorithm),
                requireSignature: false)
            .Should().Contain("overlap");

        ModuleRevocationV2.ValidateEnrollment(
                new ModuleDomainEnrollmentDocument(
                    ModuleRevocationV2.EnrollmentSchemaVersion,
                    ModuleRevocationV2.EnrollmentKind,
                    Issued,
                    Expires,
                    [invalid with { Authority = "unknown" }],
                    ModuleRevocationV2.SignatureAlgorithm),
                requireSignature: false)
            .Should().Contain("invalid authority");

        ModuleRevocationV2.ValidateEnrollment(
                new ModuleDomainEnrollmentDocument(
                    ModuleRevocationV2.EnrollmentSchemaVersion,
                    ModuleRevocationV2.EnrollmentKind,
                    Issued,
                    Expires,
                    [invalid with { Namespaces = [] }],
                    ModuleRevocationV2.SignatureAlgorithm),
                requireSignature: false)
            .Should().Contain("at least one namespace");

        ModuleRevocationV2.ValidateEnrollment(
                new ModuleDomainEnrollmentDocument(
                    1,
                    ModuleRevocationV2.EnrollmentKind,
                    Issued,
                    Expires,
                    [invalid],
                    "rsa"),
                requireSignature: false)
            .Should().Contain("signatureAlgorithm");
    }

    [Fact]
    public void EnrollmentSignatureFingerprintAndFreshnessFailClosed()
    {
        using var enrollmentKey = NewKey();
        using var foreignKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollment = SignEnrollment(
            enrollmentKey,
            [Ownership(CommunityDomain, "community", ["acme.games"], publisherKey, revocationKey)]);
        var fingerprint = ModuleRevocationV2.ComputeFingerprint(enrollmentKey);

        VerifyEnrollmentResult(enrollment, foreignKey, fingerprint, Now, Skew)
            .Should().Contain("does not match");

        VerifyEnrollmentResult(
                enrollment with { Signature = Convert.ToBase64String(new byte[64]) },
                enrollmentKey,
                fingerprint,
                Now,
                Skew)
            .Should().Contain("signature is invalid");

        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        VerifyEnrollmentResult(
                enrollment,
                p384,
                ModuleRevocationV2.ComputeFingerprint(p384),
                Now,
                Skew)
            .Should().Contain("P-256");

        var future = SignEnrollment(
            enrollmentKey,
            [Ownership(CommunityDomain, "community", ["acme.games"], publisherKey, revocationKey)],
            issuedAt: Now.AddSeconds(61),
            expiresAt: Now.AddDays(1));
        VerifyEnrollmentResult(future, enrollmentKey, fingerprint, Now, Skew)
            .Should().Contain("future");

        var expired = SignEnrollment(
            enrollmentKey,
            [Ownership(CommunityDomain, "community", ["acme.games"], publisherKey, revocationKey)],
            issuedAt: Now.AddMinutes(-1),
            expiresAt: Now);
        VerifyEnrollmentResult(expired, enrollmentKey, fingerprint, Now, Skew)
            .Should().Contain("expired at");

        var deadlineError = VerifyEnrollment(
            enrollment,
            enrollmentKey,
            fingerprint,
            Now,
            Skew,
            deploymentDeadline: Now,
            out var deadline);
        deadlineError.Should().BeNull();
        deadline.Should().Contain("deployment deadline");

        Action negative = () => ModuleRevocationV2.VerifyEnrollment(
            enrollment,
            enrollmentKey,
            fingerprint,
            Now,
            TimeSpan.FromSeconds(-1),
            out _);
        negative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void RevocationCanonicalJsonRoundTripsAndRejectsNoncanonicalBytes()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var enrollment = SignEnrollment(
            enrollmentKey,
            [Ownership(CommunityDomain, "community", ["acme.games"], publisherKey, revocationKey)]);
        var document = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Issued,
            Expires,
            [new ModuleRevocationV2Entry(RevokedId, Reason: "withdrawn")]);
        var bytes = ModuleRevocationV2.CanonicalDocumentBytes(document);

        var loaded = ModuleRevocationV2.LoadDocument(bytes, out var error);
        error.Should().BeNull();
        loaded.Should().BeEquivalentTo(document);

        var text = Encoding.UTF8.GetString(bytes);
        ModuleRevocationV2.LoadDocument(" " + text, out var prettyError).Should().BeNull();
        prettyError.Should().Contain("canonical form");

        var duplicate = text.Replace(
            $"\"domain\":\"{CommunityDomain}\"",
            $"\"domain\":\"{CommunityDomain}\",\"domain\":\"{CommunityDomain}\"");
        ModuleRevocationV2.LoadDocument(duplicate, out var duplicateError).Should().BeNull();
        duplicateError.Should().Contain("duplicate field");

        var machine = JsonNode.Parse(text)!.AsObject();
        machine["sequence"] = "1";
        ModuleRevocationV2.LoadDocument(machine.ToJsonString(), out var machineError).Should().BeNull();
        machineError.Should().Contain("64-bit integer");

        var future = document with
        {
            Signature = null,
            Sequence = 2,
        };
        ModuleRevocationV2.CanonicalUnsignedBytes(future)
            .Should().NotBeNull();
        Action missingSignature = () => ModuleRevocationV2.CanonicalDocumentBytes(future);
        missingSignature.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void DocumentValidationEnforcesEntryShapeOrderingAndBounds()
    {
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var signer = ModuleRevocationV2.ComputeFingerprint(revocationKey);
        var valid = new ModuleRevocationV2Document(
            ModuleRevocationV2.RevocationSchemaVersion,
            ModuleRevocationV2.RevocationKind,
            CommunityDomain,
            1,
            Issued,
            Expires,
            signer,
            [new ModuleRevocationV2Entry(RevokedId, Reason: "withdrawn")],
            ModuleRevocationV2.SignatureAlgorithm,
            Signature: null);

        ModuleRevocationV2.ValidateDocument(valid, requireSignature: false).Should().BeNull();
        ModuleRevocationV2.ValidateDocument(null, requireSignature: false).Should().Contain("missing");
        ModuleRevocationV2.ValidateDocument(valid with { SchemaVersion = 1 }, false)
            .Should().Contain("schemaVersion");
        ModuleRevocationV2.ValidateDocument(valid with { Kind = "other" }, false)
            .Should().Contain("kind");
        ModuleRevocationV2.ValidateDocument(valid with { Domain = "ROOK" }, false)
            .Should().Contain("domain");
        ModuleRevocationV2.ValidateDocument(valid with { Sequence = 0 }, false)
            .Should().Contain("sequence");
        ModuleRevocationV2.ValidateDocument(valid with { ExpiresAt = Issued }, false)
            .Should().Contain("after");
        ModuleRevocationV2.ValidateDocument(valid with { Signer = signer.ToUpperInvariant() }, false)
            .Should().Contain("signer");
        ModuleRevocationV2.ValidateDocument(valid with { SignatureAlgorithm = "rsa" }, false)
            .Should().Contain("signatureAlgorithm");
        ModuleRevocationV2.ValidateDocument(valid with { Signature = "not base64" }, false)
            .Should().Contain("base64");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked =
            [
                new ModuleRevocationV2Entry("z", Reason: "one"),
                new ModuleRevocationV2Entry("a", Reason: "two"),
            ],
        }, false).Should().Contain("canonical sorted order");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked =
            [
                new ModuleRevocationV2Entry(RevokedId, Reason: "one"),
                new ModuleRevocationV2Entry(RevokedId, Reason: "one"),
            ],
        }, false).Should().Contain("duplicate entry");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked = [new ModuleRevocationV2Entry("Bad Id", Reason: "one")],
        }, false).Should().Contain("id");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked = [new ModuleRevocationV2Entry(RevokedId, Version: "1.2", Reason: "one")],
        }, false).Should().Contain("version");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked =
            [
                new ModuleRevocationV2Entry(RevokedId, Sha256: "not-a-digest", Reason: "one"),
            ],
        }, false).Should().Contain("sha256");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked = [new ModuleRevocationV2Entry(RevokedId, Reason: " ")],
        }, false).Should().Contain("reason");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked = [new ModuleRevocationV2Entry(RevokedId, Reason: new string('x', 513))],
        }, false).Should().Contain("reason");
        ModuleRevocationV2.ValidateDocument(valid with
        {
            Revoked = Enumerable.Range(0, 513)
                .Select(index => new ModuleRevocationV2Entry($"acme.games/m{index:D3}", Reason: "r"))
                .ToArray(),
        }, false).Should().Contain("exceed");
    }

    [Fact]
    public void VerificationBindsDomainNamespaceSignerDigestAndSignature()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        using var otherKey = NewKey();
        var ownership = Ownership(
            CommunityDomain,
            "community",
            ["acme.games"],
            publisherKey,
            revocationKey);
        var enrollment = SignEnrollment(enrollmentKey, [ownership]);
        var document = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Issued,
            Expires,
            [new ModuleRevocationV2Entry(RevokedId, Reason: "withdrawn")]);

        var unknownDomain = SignRevocation(
            revocationKey,
            "unknown.domain",
            1,
            Issued,
            Expires,
            [new ModuleRevocationV2Entry("unknown.domain/game", Reason: "withdrawn")]);
        VerifyResult(unknownDomain, enrollment, enrollmentKey, revocationKey).Should().Contain("unknown domain");

        var outside = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Issued,
            Expires,
            [new ModuleRevocationV2Entry("acme.other/game", Reason: "withdrawn")]);
        VerifyResult(outside, enrollment, enrollmentKey, revocationKey).Should().Contain("outside the enrolled");

        var hyphenBoundary = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Issued,
            Expires,
            [new ModuleRevocationV2Entry("acme.games-fake/game", Reason: "withdrawn")]);
        VerifyResult(hyphenBoundary, enrollment, enrollmentKey, revocationKey)
            .Should().Contain("outside the enrolled");

        var wrongSigner = document with
        {
            Signer = ModuleRevocationV2.ComputeFingerprint(otherKey),
        };
        VerifyResult(wrongSigner, enrollment, enrollmentKey, revocationKey).Should().Contain("does not match the enrolled");

        VerifyResult(document, enrollment, enrollmentKey, otherKey).Should().Contain("does not match signer");

        var wrongSignature = document with
        {
            Signature = Convert.ToBase64String(otherKey.SignData(
                ModuleRevocationV2.SignatureInputBytes(ModuleRevocationV2.CanonicalUnsignedBytes(document)),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        VerifyResult(wrongSignature, enrollment, enrollmentKey, revocationKey)
            .Should().Contain("signature is invalid");

        var wrongDigest = new string('f', 64);
        VerifyResult(
                document,
                enrollment,
                enrollmentKey,
                revocationKey,
                expectedDigest: wrongDigest)
            .Should().Contain("digest");

        var expected = ModuleRevocationV2.ComputeDigest(document);
        ModuleRevocationV2.Verify(
                document,
                enrollment,
                revocationKey,
                enrollmentKey,
                ModuleRevocationV2.ComputeFingerprint(enrollmentKey),
                Now,
                Skew,
                out var expectedError,
                expectedDigest: expected)
            .Should().NotBeNull();
        expectedError.Should().BeNull();
    }

    [Fact]
    public void VerificationEnforcesDocumentAndEnrollmentDeadlines()
    {
        using var enrollmentKey = NewKey();
        using var publisherKey = NewKey();
        using var revocationKey = NewKey();
        var ownership = Ownership(
            CommunityDomain,
            "community",
            ["acme.games"],
            publisherKey,
            revocationKey);
        var enrollment = SignEnrollment(enrollmentKey, [ownership]);
        var document = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Issued,
            Expires,
            [new ModuleRevocationV2Entry(RevokedId, Reason: "withdrawn")]);

        var future = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Now.AddSeconds(61),
            Now.AddDays(1),
            [new ModuleRevocationV2Entry(RevokedId, Reason: "withdrawn")]);
        VerifyResult(future, enrollment, enrollmentKey, revocationKey).Should().Contain("future");

        var expired = SignRevocation(
            revocationKey,
            CommunityDomain,
            1,
            Now.AddMinutes(-1),
            Now,
            [new ModuleRevocationV2Entry(RevokedId, Reason: "withdrawn")]);
        VerifyResult(expired, enrollment, enrollmentKey, revocationKey).Should().Contain("expired at");

        var unexpiredEnrollment = SignEnrollment(
            enrollmentKey,
            [ownership],
            issuedAt: Now.AddMinutes(-1),
            expiresAt: Now);
        VerifyResult(document, unexpiredEnrollment, enrollmentKey, revocationKey)
            .Should().Contain("expired at");

        var deadlineRefusal = ModuleRevocationV2.Verify(
            document,
            enrollment,
            revocationKey,
            enrollmentKey,
            ModuleRevocationV2.ComputeFingerprint(enrollmentKey),
            Now,
            Skew,
            out var deadlineError,
            deploymentDeadline: Now);
        deadlineRefusal.Should().BeNull();
        deadlineError.Should().Contain("deployment deadline");
    }

    [Fact]
    public void CanonicalTimestampFormatIsStrict()
    {
        ModuleRevocationV2.FormatTimestamp(Now)
            .Should().Be("1970-01-01T02:46:40.0000000Z");
        using var enrollmentKey = NewKey();
        var enrollment = SignEnrollment(
            enrollmentKey,
            [Ownership(CommunityDomain, "community", ["acme.games"], NewKey(), NewKey())],
            issuedAt: Now,
            expiresAt: Now.AddDays(1));
        var bytes = ModuleRevocationV2.CanonicalDocumentBytes(enrollment);
        var text = Encoding.UTF8.GetString(bytes).Replace(
            $"\"issuedAt\":\"{ModuleRevocationV2.FormatTimestamp(Now)}\"",
            "\"issuedAt\":\"10000\"");
        ModuleRevocationV2.LoadEnrollment(text, out var error).Should().BeNull();
        error.Should().Contain("timestamp");
    }

    private static ModuleDomainEnrollmentDocument SignEnrollment(
        ECDsa signer,
        IReadOnlyList<ModuleDomainOwnership> domains,
        DateTimeOffset? issuedAt = null,
        DateTimeOffset? expiresAt = null)
    {
        var unsigned = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            issuedAt ?? Issued,
            expiresAt ?? Expires,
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
        string domain,
        string authority,
        IReadOnlyList<string> namespaces,
        ECDsa publisherKey,
        ECDsa revocationKey) =>
        new(
            domain,
            authority,
            namespaces,
            ModuleTrustVerifier.ComputeSignerHash(publisherKey),
            ModuleTrustVerifier.ComputeSignerHash(revocationKey));

    private static ECDsa NewKey() =>
        ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static string? VerifyEnrollmentResult(
        ModuleDomainEnrollmentDocument enrollment,
        ECDsa key,
        string expectedSigner,
        DateTimeOffset now,
        TimeSpan skew)
    {
        var result = VerifyEnrollment(
            enrollment,
            key,
            expectedSigner,
            now,
            skew,
            null,
            out var error);
        return result is null ? error ?? "refused without diagnostic" : null;
    }

    private static ModuleDomainEnrollmentDocument? VerifyEnrollment(
        ModuleDomainEnrollmentDocument enrollment,
        ECDsa key,
        string expectedSigner,
        DateTimeOffset now,
        TimeSpan skew,
        DateTimeOffset? deploymentDeadline,
        out string? error) =>
        ModuleRevocationV2.VerifyEnrollment(
            enrollment,
            key,
            expectedSigner,
            now,
            skew,
            out error,
            deploymentDeadline);

    private static string? VerifyResult(
        ModuleRevocationV2Document document,
        ModuleDomainEnrollmentDocument enrollment,
        ECDsa enrollmentKey,
        ECDsa key,
        string? expectedDigest = null)
    {
        var verification = ModuleRevocationV2.Verify(
            document,
            enrollment,
            key,
            enrollmentKey,
            ModuleRevocationV2.ComputeFingerprint(enrollmentKey),
            Now,
            Skew,
            out var error,
            expectedDigest: expectedDigest);
        return verification is null ? error ?? "refused without diagnostic" : null;
    }
}
