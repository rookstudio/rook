using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>CLI double-confirmation, exact plan-hash re-planning, force-guest refusal, durable
/// tombstones and reload-failure rollback for per-module unsandboxed grants.</summary>
public sealed class ModuleUnsandboxedCommandTests
{
    private const string SampleId = "external-sample";

    [Fact]
    public async Task Plan_grant_revoke_requires_exact_plan_hash_and_yes_and_records_audited_tombstone()
    {
        using var layout = new Layout();
        layout.Install(SampleId);
        var grantStore = new ModuleUnsandboxedGrantStore(new InMemoryStore());
        var paths = ProductPaths.FromProfileRoot(
            Path.Combine(layout.Base, "profile"));
        var rl = await HarnessAsync(layout, paths, grantStore);

        var planJson = await rl.RunAsync("--json", "module", "unsandboxed", "plan", SampleId);
        planJson.Exit.Should().Be(0, Because(planJson));
        using var planDoc = JsonDocument.Parse(planJson.Written.Trim());
        var plan = planDoc.RootElement.GetProperty("data");
        var planHash = plan.GetProperty("planHash").GetString();
        planHash.Should().NotBeNullOrWhiteSpace();
        plan.GetProperty("planId").GetString().Should().StartWith("module.unsandboxed.grant:");
        plan.GetProperty("canApply").GetBoolean().Should().BeTrue();
        plan.GetProperty("moduleId").GetString().Should().Be(SampleId);
        plan.GetProperty("version").GetString().Should().Be("1.0.0");
        plan.GetProperty("profileScope").GetString().Should().Be("profile:" + paths.ProfileRoot);
        plan.GetProperty("platformRid").GetString().Should().Be(
            Re.Modules.ModuleUnsandboxedGrantIdentity.CurrentPlatformRid);
        plan.GetProperty("canonicalDescriptorDigest").GetString().Should().HaveLength(64);
        plan.GetProperty("treeDigest").GetString().Should().HaveLength(64);
        plan.GetProperty("packageSha256").GetString().Should().HaveLength(64);
        plan.GetProperty("placementPolicy").GetString().Should().Be("official-guest");
        plan.GetProperty("grantState").GetString().Should().Be("none");
        plan.GetProperty("risks").GetArrayLength().Should().BeGreaterThan(0);

        var noYes = await rl.RunAsync(
            "module", "unsandboxed", "grant", SampleId, "--plan-hash", planHash!);
        noYes.Exit.Should().Be(1);
        noYes.Written.Should().Contain(ModuleErrorCodes.UnsandboxedConfirmRequired);
        (await grantStore.ReadAsync(plan.GetProperty("profileScope").GetString()!))
            .Record.Should().BeNull();

        var wrongHash = await rl.RunAsync(
            "module", "unsandboxed", "grant", SampleId, "--plan-hash", "stale-hash", "--yes");
        wrongHash.Exit.Should().Be(1);
        wrongHash.Written.Should().Contain(ModuleErrorCodes.UnsandboxedStale);
        (await grantStore.ReadAsync(plan.GetProperty("profileScope").GetString()!))
            .Record.Should().BeNull();

        var granted = await rl.RunAsync(
            "--json",
            "module", "unsandboxed", "grant", SampleId, "--plan-hash", planHash!, "--yes");
        granted.Exit.Should().Be(0, Because(granted));
        using var grantDoc = JsonDocument.Parse(granted.Written.Trim());
        var grantData = grantDoc.RootElement.GetProperty("data");
        grantData.GetProperty("action").GetString().Should().Be("grant");
        grantData.GetProperty("granted").GetBoolean().Should().BeTrue();
        grantData.GetProperty("state").GetString().Should().Be("active");
        var grantId = grantData.GetProperty("grantId").GetString();
        grantId.Should().NotBeNullOrWhiteSpace();
        grantData.GetProperty("profileScope").GetString()
            .Should().Be("profile:" + paths.ProfileRoot);

        var read = await grantStore.ReadAsync("profile:" + paths.ProfileRoot);
        read.Error.Should().BeNull();
        var record = read.Record!;
        record.Grants.Should().ContainSingle();
        var stored = record.Grants![0];
        stored.GrantId.Should().Be(grantId);
        stored.ModuleId.Should().Be(SampleId);
        stored.Version.Should().Be("1.0.0");
        stored.CanonicalDescriptorDigest.Should()
            .Be(plan.GetProperty("canonicalDescriptorDigest").GetString());
        stored.TreeDigest.Should().Be(plan.GetProperty("treeDigest").GetString());
        stored.PackageSha256.Should().Be(plan.GetProperty("packageSha256").GetString());
        stored.PlatformRid.Should().Be(plan.GetProperty("platformRid").GetString());
        stored.ProfileScope.Should().Be("profile:" + paths.ProfileRoot);
        stored.Actor.Should().StartWith("cli:");

        // The old plan hash is stale and the module now reports the grant in list/show/audit.
        var secondPlan = await rl.RunAsync("--json", "module", "unsandboxed", "plan", SampleId);
        secondPlan.Exit.Should().Be(0);
        using (var secondDoc = JsonDocument.Parse(secondPlan.Written.Trim()))
        {
            var second = secondDoc.RootElement.GetProperty("data");
            second.GetProperty("canApply").GetBoolean().Should().BeFalse();
            second.GetProperty("grantState").GetString().Should().Be("active");
            second.GetProperty("refusalCode").GetString()
                .Should().Be(ModuleErrorCodes.UnsandboxedAlreadyGranted);
        }
        var listed = await rl.RunAsync("module", "list");
        listed.Written.Should().Contain("active unsandboxed grant");
        var shown = await rl.RunAsync("--json", "module", "show", SampleId);
        using (var showDoc = JsonDocument.Parse(shown.Written.Trim()))
        {
            showDoc.RootElement.GetProperty("data").GetProperty("module")
                .GetProperty("unsandboxedGrant").GetString().Should().Be("active");
        }
        var audited = await rl.RunAsync("module", "audit");
        audited.Written.Should().Contain("active unsandboxed grant");

        var noYesRevoke = await rl.RunAsync("module", "unsandboxed", "revoke", SampleId);
        noYesRevoke.Exit.Should().Be(1);
        noYesRevoke.Written.Should().Contain(ModuleErrorCodes.UnsandboxedConfirmRequired);

        var revoked = await rl.RunAsync("--json", "module", "unsandboxed", "revoke", SampleId, "--yes");
        revoked.Exit.Should().Be(0, Because(revoked));
        using var revokeDoc = JsonDocument.Parse(revoked.Written.Trim());
        var revokeData = revokeDoc.RootElement.GetProperty("data");
        revokeData.GetProperty("action").GetString().Should().Be("revoke");
        revokeData.GetProperty("revoked").GetBoolean().Should().BeTrue();
        revokeData.GetProperty("state").GetString().Should().Be("revoked");
        revokeData.GetProperty("grantId").GetString().Should().Be(grantId);

        var afterRevoke = await grantStore.ReadAsync("profile:" + paths.ProfileRoot);
        var tombstone = afterRevoke.Record!.Grants!.Should().ContainSingle().Subject;
        tombstone.State.Should().Be("revoked");
        tombstone.RevokedAt.Should().NotBeNull();
        tombstone.RevokedActor.Should().StartWith("cli:");
        tombstone.RevocationReason.Should().Contain("Revoked by cli:");
        afterRevoke.Record.FindActive(StoredIdentity(afterRevoke.Record.Grants![0]), DateTimeOffset.UtcNow)
            .Should().BeNull();
    }

    [Fact]
    public async Task Force_guest_refuses_grant_plan_and_never_applies()
    {
        using var layout = new Layout();
        layout.Install(SampleId);
        var grantStore = new ModuleUnsandboxedGrantStore(new InMemoryStore());
        var paths = ProductPaths.FromProfileRoot(Path.Combine(layout.Base, "force-guest-profile"));
        var previous = Environment.GetEnvironmentVariable("RL_MODULE_PLACEMENT");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", "force-guest");
            var rl = await HarnessAsync(layout, paths, grantStore);

            var plan = await rl.RunAsync("--json", "module", "unsandboxed", "plan", SampleId);
            plan.Exit.Should().Be(0, Because(plan));
            using var planDoc = JsonDocument.Parse(plan.Written.Trim());
            var data = planDoc.RootElement.GetProperty("data");
            data.GetProperty("canApply").GetBoolean().Should().BeFalse();
            data.GetProperty("refusalCode").GetString()
                .Should().Be(ModuleErrorCodes.UnsandboxedForceGuest);
            var planHash = data.GetProperty("planHash").GetString();

            var refused = await rl.RunAsync(
                "--json",
                "module", "unsandboxed", "grant", SampleId, "--plan-hash", planHash!, "--yes");
            refused.Exit.Should().Be(1);
            refused.Written.Should().Contain(ModuleErrorCodes.UnsandboxedForceGuest);
            (await grantStore.ReadAsync("profile:" + paths.ProfileRoot)).Record.Should().BeNull();
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", previous);
        }
    }

    [Fact]
    public async Task Grant_reload_failure_rolls_back_new_grant_while_revoke_stays_durable()
    {
        using var layout = new Layout();
        layout.Install(SampleId);
        var grantStore = new ModuleUnsandboxedGrantStore(new InMemoryStore());
        var paths = ProductPaths.FromProfileRoot(Path.Combine(layout.Base, "reload-profile"));
        var notifier = new FakeDaemonReloadNotifier(_ => Task.FromResult(true));
        var rl = await HarnessAsync(layout, paths, grantStore, services =>
            services.Provide<IDaemonReloadNotifier>(notifier));

        var plan = await PlanAsync(rl, SampleId);
        notifier.Handler = _ => Task.FromException<bool>(new IOException("reload failed"));
        var failed = await rl.RunAsync(
            "--json",
            "module", "unsandboxed", "grant", SampleId,
            "--plan-hash", plan.PlanHash, "--yes");
        failed.Exit.Should().Be(1);
        failed.Written.Should().Contain(ModuleErrorCodes.UnsandboxedReloadFailed);
        notifier.Calls.Should().Be(1);
        var afterRollback = await grantStore.ReadAsync(plan.ProfileScope);
        afterRollback.Error.Should().BeNull();
        (afterRollback.Record?.Grants?.Any(grant => grant.ModuleId == SampleId) ?? false)
            .Should().BeFalse();

        notifier.Handler = _ => Task.FromResult(true);
        var freshPlan = await PlanAsync(rl, SampleId);
        var granted = await rl.RunAsync(
            "module", "unsandboxed", "grant", SampleId,
            "--plan-hash", freshPlan.PlanHash, "--yes");
        granted.Exit.Should().Be(0, Because(granted));
        granted.Written.Should().Contain("reloading after this command");

        notifier.Handler = _ => Task.FromException<bool>(new IOException("daemon gone"));
        var revoked = await rl.RunAsync("module", "unsandboxed", "revoke", SampleId, "--yes");
        revoked.Exit.Should().Be(0, Because(revoked));
        revoked.Written.Should().Contain("reload deferred");
        var afterRevoke = await grantStore.ReadAsync(plan.ProfileScope);
        afterRevoke.Record!.Grants!.Should().ContainSingle()
            .Which.State.Should().Be("revoked");
    }

    [Fact]
    public async Task Grant_is_profile_scoped_and_plan_is_stable_under_unchanged_state()
    {
        using var layout = new Layout();
        layout.Install(SampleId);
        var sharedStore = new ModuleUnsandboxedGrantStore(new InMemoryStore());
        var profileA = ProductPaths.FromProfileRoot(Path.Combine(layout.Base, "profile-a"));
        var profileB = ProductPaths.FromProfileRoot(Path.Combine(layout.Base, "profile-b"));
        var rlA = await HarnessAsync(layout, profileA, sharedStore);
        var rlB = await HarnessAsync(layout, profileB, sharedStore);

        var first = await PlanAsync(rlA, SampleId);
        var second = await PlanAsync(rlA, SampleId);
        second.PlanHash.Should().Be(first.PlanHash);
        second.PlanId.Should().Be(first.PlanId);

        var granted = await rlA.RunAsync(
            "module", "unsandboxed", "grant", SampleId,
            "--plan-hash", first.PlanHash, "--yes");
        granted.Exit.Should().Be(0, Because(granted));

        var other = await PlanAsync(rlB, SampleId);
        other.ProfileScope.Should().Be("profile:" + profileB.ProfileRoot);
        other.GrantState.Should().Be("none");
        other.CanApply.Should().BeTrue();
        (await sharedStore.ReadAsync(other.ProfileScope)).Record.Should().BeNull();
    }

    private static async Task<ModuleUnsandboxedPlanView> PlanAsync(
        SurfaceFixture.CliHarness rl,
        string moduleId)
    {
        var result = await rl.RunAsync("--json", "module", "unsandboxed", "plan", moduleId);
        result.Exit.Should().Be(0, Because(result));
        using var document = JsonDocument.Parse(result.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        return StockPlanFromJson(data);
    }

    private static ModuleUnsandboxedPlanView StockPlanFromJson(JsonElement data)
    {
        // Mirror the JSON payload into the public plan contract for concise assertions.
        var effects = new List<Effect>();
        foreach (var item in data.GetProperty("effects").EnumerateArray())
        {
            effects.Add(new Effect(
                Enum.Parse<EffectKind>(item.GetProperty("kind").GetString()!, ignoreCase: true),
                item.GetProperty("scope").GetString()!,
                item.TryGetProperty("detail", out var detail) ? detail.GetString() : null));
        }
        var required = data.GetProperty("requiredGrants").EnumerateArray()
            .Select(item => Enum.Parse<EffectKind>(item.GetString()!, ignoreCase: true))
            .ToArray();
        var diagnostics = data.GetProperty("diagnostics").EnumerateArray()
            .Select(item => new ApiDiagnostic(
                item.GetProperty("code").GetString()!,
                Enum.Parse<ApiSeverity>(item.GetProperty("severity").GetString()!, true),
                item.GetProperty("message").GetString()!))
            .ToArray();
        static string? OptionalString(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        return new ModuleUnsandboxedPlanView(
            data.GetProperty("planId").GetString()!,
            data.GetProperty("planHash").GetString()!,
            data.GetProperty("canApply").GetBoolean(),
            effects,
            required,
            diagnostics,
            data.GetProperty("action").GetString()!,
            data.GetProperty("moduleId").GetString()!,
            data.GetProperty("version").GetString()!,
            data.GetProperty("canonicalDescriptorDigest").GetString()!,
            data.GetProperty("treeDigest").GetString()!,
            data.GetProperty("packageSha256").GetString()!,
            data.GetProperty("assembly").GetString()!,
            data.GetProperty("verification").GetString()!,
            OptionalString(data, "signerId"),
            OptionalString(data, "signerSha256"),
            data.GetProperty("platformRid").GetString()!,
            data.GetProperty("profileScope").GetString()!,
            data.GetProperty("placementPolicy").GetString()!,
            data.GetProperty("role").GetString()!,
            data.GetProperty("placement").GetString()!,
            data.GetProperty("grantState").GetString()!,
            OptionalString(data, "grantId"),
            data.TryGetProperty("grantExpiresAt", out var expiry)
                && expiry.ValueKind == JsonValueKind.String
                    ? DateTimeOffset.Parse(expiry.GetString()!)
                    : null,
            OptionalString(data, "refusalCode"),
            OptionalString(data, "refusalMessage"),
            data.GetProperty("risks").EnumerateArray().Select(item => item.GetString()!).ToArray(),
            data.GetProperty("warnings").EnumerateArray().Select(item => item.GetString()!).ToArray());
    }

    private static ModuleUnsandboxedGrantIdentity StoredIdentity(ModuleUnsandboxedGrant grant) =>
        new(
            grant.ModuleId,
            grant.Version,
            grant.CanonicalDescriptorDigest,
            grant.TreeDigest,
            grant.PackageSha256,
            grant.Assembly,
            grant.Verification,
            grant.SignerId,
            grant.SignerSha256,
            grant.PlatformRid,
            grant.ProfileScope);

    private static async Task<SurfaceFixture.CliHarness> HarnessAsync(
        Layout layout,
        ProductPaths paths,
        ModuleUnsandboxedGrantStore grantStore,
        Action<ModuleServices>? configure = null)
    {
        var services = new ModuleServices();
        services.Provide(paths);
        services.Provide<IModuleUnsandboxedGrantStore>(grantStore);
        configure?.Invoke(services);
        var plugin = new ModuleManagementPlugin(
            new ModuleDeployment(layout.Root, ModuleTrustPolicy.Permissive),
            services);
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModuleManagementPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private static string Because(SurfaceFixture.Captured captured) =>
        captured.Exit == 0
            ? string.Empty
            : $"stdout:{Environment.NewLine}{captured.Written}"
              + $"{Environment.NewLine}stderr:{Environment.NewLine}{captured.Error}";

    private sealed class Layout : IDisposable
    {
        internal Layout()
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "rook-module-unsandboxed",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Base);
        }

        internal string Base { get; }
        internal string Root => Path.Combine(Base, "modules");

        internal void Install(string id)
        {
            var target = Path.Combine(Root, id);
            Directory.CreateDirectory(target);
            var sourceType = typeof(Re.Sample.ExternalModule.ExternalModule);
            var assembly = sourceType.Assembly.Location;
            File.Copy(
                assembly,
                Path.Combine(target, Path.GetFileName(assembly)),
                overwrite: true);
            var manifest = File.ReadAllText(SampleManifest())
                .Replace("\"id\": \"external-sample\"", $"\"id\": \"{id}\"");
            File.WriteAllText(Path.Combine(target, ModuleManifest.FileName), manifest);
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
            throw new InvalidOperationException("Could not find the sample module manifest.");
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Base))
                    TestDirectory.Delete(Base);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
