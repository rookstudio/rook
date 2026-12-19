using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Modules;
using Re.Kernel;
using Re.LauncherHost;
using Re.Platform.Local;

namespace Re.Cli.Tests;

public sealed class HostRuntimeReleaseInventoryPolicyTests
{
    [Fact]
    public async Task MissingReleaseInventoryFailsClosedWithoutExplicitDevelopmentOptIn()
    {
        var root = Directory.CreateTempSubdirectory("rook-inventory-policy-").FullName;
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        var previousInventory = Environment.GetEnvironmentVariable("RL_RELEASE_INVENTORY");
        var previousOptIn = Environment.GetEnvironmentVariable("RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULES", null);
            Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", null);
            Environment.SetEnvironmentVariable("RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY", null);
            var paths = ProductPaths.FromProfileRoot(root);
            var denied = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "status"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                new LauncherHostOptions(),
                configurePlatformPlugins: null);
            denied.RecoveryError.Should().BeNull();
            using (var runtime = denied.Runtime!)
            {
                runtime.ReleaseInventoryError.Should().NotBeNull()
                    .And.Contain("release inventory");
                runtime.ReleaseAuthority.Should().BeNull();
            }

            // Source-tree test outputs carry rl/rl.dll beside the test assembly; the explicit
            // development opt-in must still permit a missing inventory there.
            File.Exists(Path.Combine(AppContext.BaseDirectory, "rl.dll")).Should().BeTrue();
            var optedIn = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "status"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                new LauncherHostOptions(),
                configurePlatformPlugins: null,
                allowDevelopmentWithoutInventory: true);
            optedIn.RecoveryError.Should().BeNull();
            using (var runtime = optedIn.Runtime!)
            {
                runtime.ReleaseInventoryError.Should().BeNull();
                runtime.ReleaseAuthority.Should().BeNull();
            }

            Environment.SetEnvironmentVariable(
                "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY", "1");
            var envOptIn = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "status"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                new LauncherHostOptions(),
                configurePlatformPlugins: null);
            envOptIn.RecoveryError.Should().BeNull();
            using (var runtime = envOptIn.Runtime!)
            {
                runtime.ReleaseInventoryError.Should().BeNull();
                runtime.ReleaseAuthority.Should().BeNull();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
            Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", previousInventory);
            Environment.SetEnvironmentVariable("RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY", previousOptIn);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public void PackagedOfficialEnrollmentVerifiesWithTheEmbeddedAnchor()
    {
        var enrollmentPath = Path.Combine(AppContext.BaseDirectory, OfficialTrust.EnrollmentFileName);
        File.Exists(enrollmentPath).Should().BeTrue(
            "the launcher publish output must package enrollment.json beside rl");
        using var key = ECDsa.Create();
        key.ImportFromPem(OfficialTrust.EnrollmentPublicKeyPem);
        var fingerprint = ModuleRevocationV2.ComputeFingerprint(key);
        OfficialTrust.EnrollmentPublicKeySha256.Should().Be(fingerprint);

        var enrollment = ModuleRevocationV2.LoadEnrollment(
            File.ReadAllBytes(enrollmentPath),
            out var loadError);
        loadError.Should().BeNull();
        var verified = ModuleRevocationV2.VerifyEnrollment(
            enrollment!,
            key,
            fingerprint,
            DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(5),
            out var verifyError);
        verifyError.Should().BeNull();
        var domain = verified!.Domains.Should().ContainSingle().Subject;
        domain.Domain.Should().Be("rook");
        foreach (var expected in new[]
                 {
                     "accounts", "dev", "discord", "drg", "drg-mint", "external-sample",
                     "genshin", "honkai", "hsr", "hytale", "library", "loaders", "minecraft",
                     "netplay", "proton", "recipes", "rimworld", "sharing", "ss14", "steam",
                     "sunrise", "terraria", "thunderstore", "zzz",
                 })
        {
            domain.Namespaces.Should().Contain(expected);
        }
    }

    [Fact]
    public async Task HostRuntimeBuildsVerifiedRevocationAdmissionGateAtStartup()
    {
        var root = Directory.CreateTempSubdirectory("rook-revocation-wiring-").FullName;
        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in new[]
                 {
                     "RL_MODULES", "RL_RELEASE_INVENTORY", "RL_MODULE_TRUST_MODE",
                     "RL_MODULE_TRUST_KEY", "RL_MODULE_REVOCATIONS", "RL_MODULE_REVOCATIONS_URL",
                     "RL_REVOCATION_TRUST_KEY", "RL_MODULE_ENROLLMENT",
                     "RL_ENROLLMENT_TRUST_KEY", "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY",
                 })
        {
            previous[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, null);
        }
        try
        {
            var paths = ProductPaths.FromProfileRoot(root);
            Directory.CreateDirectory(paths.Cache);
            var packagedPath = Path.Combine(
                AppContext.BaseDirectory,
                OfficialTrust.EnrollmentFileName);
            var packaged = ModuleRevocationV2.LoadEnrollment(
                File.ReadAllBytes(packagedPath),
                out var packagedError);
            packagedError.Should().BeNull();
            var packagedDomain = packaged!.Domains.Should().ContainSingle().Subject;
            packagedDomain.Domain.Should().Be("rook");
            using var enrollmentKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var moduleKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var revocationKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var moduleKeyPath = Path.Combine(root, "module-public.pem");
            var revocationKeyPath = Path.Combine(root, "revocation-public.pem");
            var enrollmentKeyPath = Path.Combine(root, "enrollment-public.pem");
            File.WriteAllText(moduleKeyPath, moduleKey.ExportSubjectPublicKeyInfoPem());
            File.WriteAllText(revocationKeyPath, revocationKey.ExportSubjectPublicKeyInfoPem());
            File.WriteAllText(enrollmentKeyPath, enrollmentKey.ExportSubjectPublicKeyInfoPem());

            var now = DateTimeOffset.UtcNow;
            var domain = new ModuleDomainOwnership(
                packagedDomain.Domain,
                packagedDomain.Authority,
                packagedDomain.Namespaces,
                ModuleRevocationV2.ComputeFingerprint(moduleKey),
                ModuleRevocationV2.ComputeFingerprint(revocationKey));
            var unsignedEnrollment = new ModuleDomainEnrollmentDocument(
                ModuleRevocationV2.EnrollmentSchemaVersion,
                ModuleRevocationV2.EnrollmentKind,
                now.AddHours(-1),
                now.AddDays(1),
                [domain],
                ModuleRevocationV2.SignatureAlgorithm);
            var enrollmentInput = ModuleRevocationV2.SignatureInputBytes(
                ModuleRevocationV2.CanonicalUnsignedBytes(unsignedEnrollment));
            var enrollment = unsignedEnrollment with
            {
                Signature = Convert.ToBase64String(enrollmentKey.SignData(
                    enrollmentInput,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            };
            File.WriteAllBytes(
                Path.Combine(paths.Cache, "enrollment.json"),
                ModuleRevocationV2.CanonicalDocumentBytes(enrollment));

            var unsignedRevocation = new ModuleRevocationV2Document(
                ModuleRevocationV2.RevocationSchemaVersion,
                ModuleRevocationV2.RevocationKind,
                packagedDomain.Domain,
                7,
                now.AddHours(-1),
                now.AddDays(1),
                ModuleRevocationV2.ComputeFingerprint(revocationKey),
                [],
                ModuleRevocationV2.SignatureAlgorithm);
            var revocationInput = ModuleRevocationV2.SignatureInputBytes(
                ModuleRevocationV2.CanonicalUnsignedBytes(unsignedRevocation));
            var revocation = unsignedRevocation with
            {
                Signature = Convert.ToBase64String(revocationKey.SignData(
                    revocationInput,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            };
            var feedJson = Encoding.UTF8.GetString(
                ModuleRevocationV2.CanonicalDocumentBytes(revocation));
            var feedPolicy = new ModuleTrustPolicy(ModuleTrustMode.Pinned)
            {
                RevocationsUrl = "https://registry.test/revocations.json",
            };
            using var feedHttp = new HttpClient(new StaticJsonHandler(feedJson));
            var fetched = await ModuleRevocationFeed.LoadAsync(
                feedPolicy,
                revocationKey,
                null,
                paths.Cache,
                now,
                feedHttp);
            fetched.Error.Should().BeNull();
            fetched.List.Should().NotBeNull();
            File.Exists(Path.Combine(paths.Cache, "revocations.json")).Should().BeTrue();
            File.Exists(Path.Combine(paths.Cache, ModuleRevocationFeed.WatermarkFileName))
                .Should().BeTrue();

            Environment.SetEnvironmentVariable("RL_MODULE_TRUST_MODE", "pinned");
            Environment.SetEnvironmentVariable("RL_MODULE_TRUST_KEY", moduleKeyPath);
            Environment.SetEnvironmentVariable("RL_REVOCATION_TRUST_KEY", revocationKeyPath);
            Environment.SetEnvironmentVariable("RL_ENROLLMENT_TRUST_KEY", enrollmentKeyPath);

            var creation = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "status"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                new LauncherHostOptions(),
                configurePlatformPlugins: null,
                allowDevelopmentWithoutInventory: true);
            creation.RecoveryError.Should().BeNull();
            using var runtime = creation.Runtime!;
            runtime.StartupRevocationError.Should().BeNull();
            runtime.StartupRevocations.Should().NotBeNull();
            runtime.RevocationGate.Should().NotBeNull();
            runtime.RevocationGate.Should().BeOfType<ModuleRevocationV2AdmissionGate>();
            var watermarkPath = Path.Combine(paths.Cache, ModuleRevocationFeed.WatermarkFileName);
            ModuleRevocationWatermark.TryRead(watermarkPath, out var watermark, out var readError)
                .Should().BeTrue(readError);
            watermark!.Sequence.Should().Be(7);
        }
        finally
        {
            foreach (var (key, value) in previous)
                Environment.SetEnvironmentVariable(key, value);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }


    private sealed class StaticJsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }
}
