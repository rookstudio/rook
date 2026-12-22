using System.Text.Json;
using FluentAssertions;
using Re.Cli.App;
using Re.LauncherHost;
using Re.Modules;
using Re.Module.Sdk;
using Launcher = Re.LauncherHost.LauncherHost;

namespace Re.Cli.Tests;

public sealed class OfficialAddonHostTests
{
    private static readonly string[] EnvironmentVariables =
    [
        "RL_MODULES",
        "RL_RELEASE_INVENTORY",
        "RL_RELEASE_ROOT",
        "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY",
        "RL_MODULE_TRUST_MODE",
        "RL_MODULE_PLACEMENT",
        "RL_MODULE_TRUST_KEY",
        "RL_MODULE_REVOCATIONS",
        "RL_MODULE_ENROLLMENT",
        "RL_REVOCATION_TRUST_KEY",
        "RL_ENROLLMENT_TRUST_KEY",
        "RL_UPDATE_TRUST_KEY",
        "RL_UPDATE_PREVIOUS_TRUST_KEY",
        "RL_OFFICIAL_ADDONS_CHANNEL",
        "RL_OFFICIAL_ADDONS_INVENTORY",
        "RL_OFFICIAL_ADDONS_URL",
        "RL_REGISTRY_TRUST_KEY",
    ];

    [Fact]
    public void PackagedOfficialAddonConstantsMatchTheUpdateAndEnrollmentAnchors()
    {
        OfficialAddonHost.Rid.Should().Be("linux-x64");
        OfficialAddonHost.ContractVersion.Should().Be(ModuleContract.Version);
    }

    [Fact]
    public async Task DaemonGenerationLoadsCachedOfficialAddonAndRefreshWithdrawsIt()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            var inventory = fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            await using var generation = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            generation.Runtime.OfficialAddons.Should().NotBeNull(
                generation.Runtime.OfficialAddonError ?? "official addon cache should load");
            generation.Runtime.StartupEnrollment.Should().NotBeNull();
            generation.Runtime.RevocationGate.Should().NotBeNull();
            generation.Current.Modules.Errors.Should().BeEmpty(
                string.Join("; ", generation.Current.Modules.Errors));
            generation.Current.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);

            // Refresh through the callable seam, then reload the daemon generation.
            var now = DateTimeOffset.UtcNow;
            var nextInventory = OfficialAddonInventory.GenerateFromDirectories(
                [fixture.PackageDirectory],
                "stable",
                2,
                now.AddMinutes(-30),
                now.AddDays(1),
                OfficialAddonHost.Rid,
                trustPolicy: fixture.PinnedPolicy);
            fixture.WriteFeed(nextInventory);
            var refreshed = await generation.Runtime.RefreshOfficialAddonsAsync();
            refreshed.Success.Should().BeTrue(refreshed.Error);
            refreshed.Updated.Should().BeTrue();
            refreshed.Inventory!.Generation.Should().Be(2);
            var next = await generation.Launcher.Generations.ReloadAsync();
            next.Modules.Errors.Should().BeEmpty(string.Join("; ", next.Modules.Errors));
            next.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);

            // A higher-generation snapshot that withdraws the add-on disables it while the
            // bundled composition keeps working.
            var withdrawn = OfficialAddonInventory.GenerateFromDirectories(
                [],
                "stable",
                3,
                now.AddMinutes(-20),
                now.AddDays(1),
                OfficialAddonHost.Rid,
                trustPolicy: fixture.PinnedPolicy);
            fixture.WriteFeed(withdrawn);
            var withdrawnRefresh = await generation.Runtime.RefreshOfficialAddonsAsync();
            withdrawnRefresh.Success.Should().BeTrue(withdrawnRefresh.Error);
            var afterWithdrawal = await generation.Launcher.Generations.ReloadAsync();
            afterWithdrawal.Modules.Modules.Should().BeEmpty();
            afterWithdrawal.Modules.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.NotListed);

            // An expired cached snapshot disables the add-on branch fail-closed with a warning;
            // the generation still prepares with the bundled modules.
            var expired = OfficialAddonInventory.GenerateFromDirectories(
                [fixture.PackageDirectory],
                "stable",
                4,
                now.AddHours(-2),
                now.AddMinutes(-1),
                OfficialAddonHost.Rid,
                trustPolicy: fixture.PinnedPolicy);
            fixture.OverwriteCacheSnapshot(expired);
            var afterExpiry = await generation.Launcher.Generations.ReloadAsync();
            afterExpiry.Modules.Modules.Should().BeEmpty();
            afterExpiry.Modules.Warnings.Should().Contain(message =>
                message.Contains("Official add-ons are disabled", StringComparison.Ordinal)
                && message.Contains("expired", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task ActiveCliCompositionLoadsCachedOfficialAddonThroughSharedAdmissionPath()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            var options = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = composition => PlatformComposition.Register(composition),
            };
            var captured = await RunAsync(
                [
                    "--profile",
                    fixture.Paths.ProfileRoot!,
                    "--no-color",
                    "plugin",
                    "list",
                ],
                options);
            captured.Exit.Should().Be(0, captured.Error);
            captured.Output.Should().Contain("re.sample.external");
            Directory.Exists(Path.Combine(
                fixture.Paths.UserModules,
                OfficialAddonStore.DirectoryName,
                OfficialAddonStore.StoreDirectoryName)).Should().BeTrue();
            Directory.Exists(Path.Combine(
                fixture.Paths.UserModules,
                OfficialAddonHostFixture.AddonId)).Should().BeFalse(
                "official add-ons load only from the content-addressed store");
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task MissingOfficialAddonCacheKeepsBundledOnlyWithoutError()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false);
            fixture.SetEnvironment();
            // Remove the cached snapshot/signature/watermark to simulate a never-refreshed profile.
            foreach (var path in new[]
                     {
                         OfficialAddonCachePaths.ForDataRoot(fixture.Paths.Data, "stable").SnapshotPath,
                         OfficialAddonCachePaths.ForDataRoot(fixture.Paths.Data, "stable").PrimarySignaturePath,
                         OfficialAddonCachePaths.ForDataRoot(fixture.Paths.Data, "stable").NextSignaturePath,
                         OfficialAddonCachePaths.ForDataRoot(fixture.Paths.Data, "stable").WatermarkPath,
                     })
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            await using var generation = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            generation.Runtime.OfficialAddons.Should().BeNull();
            generation.Runtime.OfficialAddonError.Should().BeNull();
            generation.Runtime.OfficialAddonWarning.Should().Contain("No cached official add-on");
            generation.Current.Modules.Modules.Should().BeEmpty();
            generation.Current.Modules.Errors.Should().BeEmpty();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task MalformedCachedInventoryDisablesOfficialAddonsAndBundledGenerationStarts()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false);
            fixture.SetEnvironment();
            var paths = OfficialAddonCachePaths.ForDataRoot(fixture.Paths.Data, "stable");
            File.WriteAllText(paths.SnapshotPath, "{not-json");
            await using var generation = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            generation.Runtime.OfficialAddons.Should().BeNull();
            generation.Runtime.OfficialAddonError.Should().NotBeNull();
            generation.Runtime.OfficialAddonError.Should().Contain("invalid");
            generation.Current.Modules.Modules.Should().BeEmpty();
            generation.Current.Modules.Warnings.Should().Contain(message =>
                message.Contains("Official add-ons are disabled", StringComparison.Ordinal));
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task GenerationReloadReadsFreshEnrollmentRotationAndWithdrawal()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            await using var generation = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            generation.Current.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);

            // Rotate the official enrollment file so its namespace no longer covers the add-on.
            fixture.WriteEnrollment(
                [fixture.PackageDirectory],
                DateTimeOffset.UtcNow,
                namespacesOverride: ["other-module"]);
            var withdrawn = await generation.Launcher.Generations.ReloadAsync();
            withdrawn.Modules.Modules.Should().BeEmpty();
            withdrawn.Modules.Warnings.Should().Contain(message =>
                message.Contains("Official add-ons are disabled", StringComparison.Ordinal));

            // Restoring a fresh valid enrollment statement admits it again without a restart.
            fixture.WriteEnrollment(
                [fixture.PackageDirectory],
                DateTimeOffset.UtcNow);
            var restored = await generation.Launcher.Generations.ReloadAsync();
            restored.Modules.Errors.Should().BeEmpty(string.Join("; ", restored.Modules.Errors));
            restored.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);

            // A publisher rotation in the enrollment document also takes effect on reload.
            fixture.WriteEnrollment(
                [fixture.PackageDirectory],
                DateTimeOffset.UtcNow,
                publisherKey: fixture.EnrollmentKey);
            var rotated = await generation.Launcher.Generations.ReloadAsync();
            rotated.Modules.Modules.Should().BeEmpty();

            fixture.WriteEnrollment(
                [fixture.PackageDirectory],
                DateTimeOffset.UtcNow);
            var rotatedBack = await generation.Launcher.Generations.ReloadAsync();
            rotatedBack.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task GenerationReloadAcquiresOfficialAuthorityAfterValidEnrollmentEvidenceAppears()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], writeAdmissionEvidence: false);
            fixture.SetEnvironment();
            await using var generation = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            generation.Runtime.OfficialAddons.Should().BeNull();
            generation.Current.Modules.Modules.Should().BeEmpty();

            fixture.WriteAdmissionEvidence(
                [fixture.PackageDirectory],
                DateTimeOffset.UtcNow);
            var reloaded = await generation.Launcher.Generations.ReloadAsync();
            reloaded.Modules.Errors.Should().BeEmpty(string.Join("; ", reloaded.Modules.Errors));
            reloaded.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task EmptyCacheRefreshCommandPopulatesSnapshotAndThenRegistryInstallWorks()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare(
                [fixture.PackageDirectory],
                installIntoStore: false,
                writeCache: false);
            fixture.SetEnvironment();
            var registryPath = fixture.WriteRegistry("official-addons", fixture.PackageDirectory);
            var options = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = composition => PlatformComposition.Register(composition),
            };
            var refreshed = await RunAsync(
                [
                    "--profile",
                    fixture.Paths.ProfileRoot!,
                    "--no-color",
                    "module",
                    "official",
                    "refresh",
                ],
                options);
            refreshed.Exit.Should().Be(0, refreshed.Error + refreshed.Output);
            refreshed.Output.Should().Contain("official-addons");
            var cachePaths = OfficialAddonCachePaths.ForDataRoot(fixture.Paths.Data, "stable");
            File.Exists(cachePaths.SnapshotPath).Should().BeTrue();
            File.Exists(cachePaths.WatermarkPath).Should().BeTrue();

            var installed = await RunAsync(
                [
                    "--profile",
                    fixture.Paths.ProfileRoot!,
                    "--no-color",
                    "module",
                    "registry",
                    "install",
                    OfficialAddonHostFixture.AddonId,
                    "--registry",
                    registryPath,
                ],
                options);
            installed.Exit.Should().Be(0, installed.Error + installed.Output);
            OfficialAddonStore.TryReadActive(
                    fixture.Paths.UserModules,
                    OfficialAddonHostFixture.AddonId,
                    out var active,
                    out var activeError)
                .Should().BeTrue(activeError);
            active!.Version.Should().Be("1.0.0");
            Directory.Exists(Path.Combine(
                    fixture.Paths.UserModules,
                    OfficialAddonHostFixture.AddonId))
                .Should().BeFalse("official add-ons must not install into a plain user directory");
            Directory.EnumerateDirectories(OfficialAddonStore.StoreRoot(fixture.Paths.UserModules))
                .SelectMany(tree => Directory.EnumerateDirectories(tree))
                .Should().Contain(tree => Path.GetFileName(tree) == OfficialAddonHostFixture.AddonId);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task CliRefreshUpdatesRunningDaemonGenerationOnReload()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            await using var generation = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            generation.Current.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);

            var now = DateTimeOffset.UtcNow;
            var withdrawn = OfficialAddonInventory.GenerateFromDirectories(
                [],
                "stable",
                2,
                now.AddMinutes(-20),
                now.AddDays(1),
                OfficialAddonHost.Rid,
                trustPolicy: fixture.PinnedPolicy);
            fixture.WriteFeed(withdrawn);
            var options = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = composition => PlatformComposition.Register(composition),
            };
            var refreshed = await RunAsync(
                [
                    "--profile",
                    fixture.Paths.ProfileRoot!,
                    "--no-color",
                    "module",
                    "official",
                    "refresh",
                ],
                options);
            refreshed.Exit.Should().Be(0, refreshed.Error + refreshed.Output);
            refreshed.Output.Should().Contain("official-addons");

            var reloaded = await generation.Launcher.Generations.ReloadAsync();
            reloaded.Modules.Modules.Should().BeEmpty();
            reloaded.Modules.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.NotListed);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static Dictionary<string, string?> SaveEnvironment()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in EnvironmentVariables)
            values[key] = Environment.GetEnvironmentVariable(key);
        return values;
    }

    private static void RestoreEnvironment(Dictionary<string, string?> previous)
    {
        foreach (var (key, value) in previous)
            Environment.SetEnvironmentVariable(key, value);
    }

    private static async Task<Captured> RunAsync(string[] args, LauncherHostOptions options)
    {
        var previousOut = Console.Out;
        var previousError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exit = await Launcher.RunAsync(args, options);
            return new Captured(exit, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    private sealed record Captured(int Exit, string Output, string Error);
}
