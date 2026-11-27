using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Modules;
using Re.Module.Sdk;

namespace Re.Cli.Tests;

/// <summary>The local module distribution surface: installs are staged and validated by the same
/// loader startup uses, list reads manifests without loading code, replacement is explicit, and a
/// remove needs its destructive confirmation. Every case uses the external sample module, so the
/// package under test is the one an SDK user would actually produce.</summary>
public sealed class ModuleManagementTests
{
    private const string SampleId = "external-sample";

    [Fact]
    public async Task Install_ThenList_SeesTheModule()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);

        var installed = await rl.RunAsync("module", "install", package);

        installed.Exit.Should().Be(0, Because(installed));
        installed.Written.Should().Contain(SampleId);
        var target = Path.Combine(layout.Root, SampleId);
        Directory.Exists(target).Should().BeTrue("the validated package becomes an installed module");
        File.Exists(Path.Combine(target, "module.json")).Should().BeTrue();

        var listed = await rl.RunAsync("module", "list");

        listed.Exit.Should().Be(0, Because(listed));
        listed.Written.Should().Contain(SampleId);
        listed.Written.Should().Contain("Re.Sample.ExternalModule.ExternalModule");
        listed.Written.Should().Contain("Re.Sample.ExternalModule.dll");
        listed.Written.Should().Contain("Trust");
        listed.Written.Should().Contain("unsigned");
        listed.Written.Should().Contain("capabilities:").And.Contain("example:hello");
        listed.Written.Should().Contain("trusted code");

        var audited = await rl.RunAsync("module", "audit");

        audited.Exit.Should().Be(0, Because(audited));
        audited.Written.Should().Contain("unsigned");
        audited.Written.Should().Contain("capabilities:").And.Contain("example:hello");
        audited.Written.Should().Contain("Healthy");
        audited.Written.Should().Contain("trusted code");
    }

    [Fact]
    public async Task Install_RefusesAnExistingTarget_UnlessReplaceIsGiven()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);

        var reused = await rl.RunAsync("module", "install", package);

        reused.Exit.Should().Be(1, "an install never overwrites an installed module by surprise");
        reused.Written.Should().Contain("--replace");

        var replaced = await rl.RunAsync("module", "install", package, "--replace");

        replaced.Exit.Should().Be(0, Because(replaced));
        Directory.Exists(Path.Combine(layout.Root, SampleId)).Should().BeTrue();
    }

    [Fact]
    public async Task List_DoesNotCallADeclaredButInvalidSignatureSigned()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);
        var manifestPath = Path.Combine(layout.Root, SampleId, "module.json");
        var manifest = File.ReadAllText(manifestPath).TrimEnd();
        manifest = manifest[..^1]
            + ",\n  \"sha256\": \"" + new string('0', 64)
            + "\",\n  \"signature\": \"AAAA\"\n}\n";
        File.WriteAllText(manifestPath, manifest);

        var listed = await rl.RunAsync("module", "list");

        listed.Exit.Should().Be(0, Because(listed));
        listed.Written.Should().Contain(SampleId);
        listed.Written.Should().Contain("unsigned");
        listed.Written.Should().NotContain("[signed");
        listed.Written.Should().Contain("Warning").And.Contain("signature");

        var json = await rl.RunAsync("--json", "module", "list");
        json.Exit.Should().Be(0, Because(json));
        using var document = JsonDocument.Parse(json.Written.Trim());
        var payload = document.RootElement.GetProperty("data").GetProperty("payload");
        var module = payload.GetProperty("modules").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == SampleId);
        module.GetProperty("verification").GetString().Should().Be("unsigned");
        module.GetProperty("signed").GetBoolean().Should().BeFalse();
        module.GetProperty("capabilities").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain("example:hello");
        payload.GetProperty("diagnostics").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain(item => item!.Contains("signature"));
        payload.GetProperty("warning").GetString().Should().Contain("trusted code");
    }

    [Fact]
    public async Task Remove_RequiresYes_ThenDeletesOnlyTheModule()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);
        var target = Path.Combine(layout.Root, SampleId);

        var refused = await rl.RunAsync("module", "remove", SampleId);

        refused.Exit.Should().Be(1, "a destructive command needs its consent flag");
        refused.Written.Should().Contain("--yes");
        Directory.Exists(target).Should().BeTrue("nothing may be deleted without --yes");

        var removed = await rl.RunAsync("module", "remove", SampleId, "--yes");

        removed.Exit.Should().Be(0, Because(removed));
        Directory.Exists(target).Should().BeFalse();
        Directory.Exists(layout.Root).Should().BeTrue("only the module is deleted, not the root");
    }

    [Fact]
    public async Task PinnedTrust_RejectsAnUnsignedPackage_AndLeavesNoTarget()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var keyPath = Path.Combine(layout.Base, "modules.pem");
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
        var rl = await HarnessAsync(
            layout.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath));

        var installed = await rl.RunAsync("module", "install", package);

        installed.Exit.Should().Be(1);
        installed.Written.Should().Contain("is not signed");
        Directory.Exists(Path.Combine(layout.Root, SampleId))
            .Should().BeFalse("a package that fails the startup trust policy is never installed");
        Directory.Exists(Path.Combine(layout.Root, ".staging"))
            .Should().BeFalse("staging is cleaned after a refusal");
    }

    [Fact]
    public async Task Verify_ValidatesThePackage_WithoutInstallingIt()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);

        var verified = await rl.RunAsync("module", "verify", package);

        verified.Exit.Should().Be(0, Because(verified));
        verified.Written.Should().Contain("passed");
        Directory.Exists(Path.Combine(layout.Root, SampleId))
            .Should().BeFalse("verify reports on a package; it does not install it");
    }

    private static async Task<SurfaceFixture.CliHarness> HarnessAsync(
        string root,
        ModuleTrustPolicy? policy = null)
    {
        var plugin = new ModuleManagementPlugin(
            new ModuleDeployment(root, policy ?? ModuleTrustPolicy.Permissive),
            new ModuleServices());
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModuleManagementPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private static string Because(SurfaceFixture.Captured captured) =>
        captured.Exit == 0
            ? string.Empty
            : $"stdout:{Environment.NewLine}{captured.Written}"
              + $"{Environment.NewLine}stderr:{Environment.NewLine}{captured.Error}";

    /// <summary>A throwaway module layout: a root plus a source package built from the external
    /// sample's real build output, so the tested package is one a module author would publish.</summary>
    private sealed class Layout : IDisposable
    {
        public Layout()
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "relauncher-module-management",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Base);
        }

        public string Base { get; }

        public string Root => Path.Combine(Base, "modules");

        public string CreatePackage()
        {
            var source = Path.Combine(Base, "package");
            Directory.CreateDirectory(source);
            var assembly = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
            File.Copy(assembly, Path.Combine(source, Path.GetFileName(assembly)));
            File.Copy(SampleManifest(), Path.Combine(source, "module.json"));
            return source;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Base))
                    Directory.Delete(Base, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A temp directory left behind must not fail the test that just proved behavior.
            }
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

            throw new FileNotFoundException(
                "The external sample module's module.json was not found above the test output.");
        }
    }
}
