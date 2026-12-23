using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;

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
        listed.Written.Should().Contain(SampleId).And.Contain("unsigned");
        listed.Written.Should().Contain("rl module list --details").And.NotContain("Re.Sample.ExternalModule.dll");

        var health = await rl.RunAsync("module", "list", "--health");

        health.Exit.Should().Be(0, Because(health));
        health.Written.Should().Contain("Module health");

        var details = await rl.RunAsync("module", "list", "--details");

        details.Exit.Should().Be(0, Because(details));
        details.Written.Should().Contain("Re.Sample.ExternalModule.ExternalModule");
        details.Written.Should().Contain("Re.Sample.ExternalModule.dll");
        details.Written.Should().Contain("Trust");
        details.Written.Should().Contain("Capabilities").And.Contain("example:hello");
        details.Written.Should().Contain("trusted code");

        var audited = await rl.RunAsync("module", "audit");

        audited.Exit.Should().Be(0, Because(audited));
        audited.Written.Should().Contain("unsigned");
        audited.Written.Should().Contain("capabilities:").And.Contain("example:hello");
        audited.Written.Should().Contain("Healthy");
        audited.Written.Should().Contain("trusted code");
    }

    [Fact]
    public async Task ListHealthJsonCarriesObservedHealthAndProviderConflicts()
    {
        using var layout = new Layout();
        var health = new ModuleHealthRegistry();
        var moduleSet = new LauncherModuleSet();
        moduleSet.Errors.Add("Module 'broken-sample' assembly 'Broken.dll' is missing.");
        health.Observe(moduleSet);
        var games = new GameStatusRegistry();
        games.Add(new HealthTestGame("eco:duplicate"));
        games.Add(new HealthTestGame("eco:duplicate"));
        var rl = await HarnessAsync(
            layout.Root,
            configureServices: services =>
            {
                services.Provide(health);
                services.Provide(games);
            });

        var json = await rl.RunAsync("--json", "module", "list", "--health");

        json.Exit.Should().Be(0, Because(json));
        using var document = JsonDocument.Parse(json.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("health").EnumerateArray().Should().Contain(entry =>
            entry.GetProperty("moduleId").GetString() == "broken-sample"
            && entry.GetProperty("state").GetString() == "failed"
            && entry.GetProperty("errors").EnumerateArray()
                .Select(error => error.GetString())
                .Any(error => error!.Contains("Broken.dll")));
        data.GetProperty("conflicts").EnumerateArray().Should().Contain(entry =>
            entry.GetProperty("source").GetString() == "Game card"
            && entry.GetProperty("key").GetString() == "eco:duplicate"
            && entry.GetProperty("existingOwner").GetString() == "static"
            && entry.GetProperty("incomingOwner").GetString() == "static");
    }

    [Fact]
    public async Task Install_ReportsDaemonReloadingAfterThisCommand()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var notifier = new FakeDaemonReloadNotifier(_ => Task.FromResult(true));
        var rl = await HarnessAsync(
            layout.Root,
            configureServices: services => services.Provide<IDaemonReloadNotifier>(notifier));

        var installed = await rl.RunAsync("module", "install", package);

        installed.Exit.Should().Be(0, Because(installed));
        installed.Written.Should().Contain("Daemon").And.Contain("reloading after this command");
        notifier.Calls.Should().Be(1);

        var json = await rl.RunAsync("--json", "module", "install", package, "--replace");
        json.Exit.Should().Be(0, Because(json));
        using var document = JsonDocument.Parse(json.Written.Trim());
        var payload = document.RootElement.GetProperty("data");
        payload.GetProperty("id").GetString().Should().Be(SampleId);
        payload.GetProperty("daemon").GetString().Should().Be("reloading after this command");
        payload.GetProperty("warnings").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(item => item!.Contains("trusted code"));
    }

    [Fact]
    public async Task OfficialAddonRefresh_ReportsDaemonReloadingAfterThisCommand()
    {
        using var layout = new Layout();
        var notifier = new FakeDaemonReloadNotifier(_ => Task.FromResult(true));
        var refresh = new FakeOfficialAddonRefresh();
        var rl = await HarnessAsync(
            layout.Root,
            configureServices: services =>
            {
                services.Provide<IOfficialAddonRefresh>(refresh);
                services.Provide<IDaemonReloadNotifier>(notifier);
            });

        var refreshed = await rl.RunAsync("module", "official", "refresh");

        refreshed.Exit.Should().Be(0, Because(refreshed));
        refreshed.Written.Should().Contain("Daemon").And.Contain("reloading after this command");
        refresh.Calls.Should().Be(1);
        notifier.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Install_ReportsLockWarningInPayloadWhenLockCannotBeRefreshed()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        Directory.CreateDirectory(Path.Combine(layout.Root, ModuleLockStore.FileName));
        var rl = await HarnessAsync(layout.Root);

        var installed = await rl.RunAsync("--json", "module", "install", package);

        installed.Exit.Should().Be(0, Because(installed));
        using var document = JsonDocument.Parse(installed.Written.Trim());
        document.RootElement.GetProperty("data").GetProperty("warnings").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain(item => item!.Contains("not refreshed"));
    }

    [Fact]
    public async Task Install_WhenNoDaemonAcceptedReloadOmitsTheDaemonField()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var notifier = new FakeDaemonReloadNotifier(_ => Task.FromResult(false));
        var rl = await HarnessAsync(
            layout.Root,
            configureServices: services => services.Provide<IDaemonReloadNotifier>(notifier));

        var installed = await rl.RunAsync("module", "install", package);

        installed.Exit.Should().Be(0, Because(installed));
        installed.Written.Should().NotContain("Daemon");
        notifier.Calls.Should().Be(1);

        var json = await rl.RunAsync("--json", "module", "install", package, "--replace");
        json.Exit.Should().Be(0, Because(json));
        using var document = JsonDocument.Parse(json.Written.Trim());
        document.RootElement.GetProperty("data").TryGetProperty("daemon", out _)
            .Should().BeFalse("no daemon accepted the reload");
        notifier.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Install_WhenDaemonReloadThrowsReportsTheDeferredReason()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var notifier = new FakeDaemonReloadNotifier(
            _ => Task.FromException<bool>(new IOException("daemon gone")));
        var rl = await HarnessAsync(
            layout.Root,
            configureServices: services => services.Provide<IDaemonReloadNotifier>(notifier));

        var installed = await rl.RunAsync("module", "install", package);

        installed.Exit.Should().Be(0, Because(installed));
        installed.Written.Should().Contain("Daemon").And.Contain("reload deferred: daemon gone");
        notifier.Calls.Should().Be(1);

        var json = await rl.RunAsync("--json", "module", "install", package, "--replace");
        json.Exit.Should().Be(0, Because(json));
        using var document = JsonDocument.Parse(json.Written.Trim());
        document.RootElement.GetProperty("data").GetProperty("daemon").GetString()
            .Should().Be("reload deferred: daemon gone");
        notifier.Calls.Should().Be(2);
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
    public async Task Update_ThenRollback_RestoresThePreviousModule()
    {
        using var layout = new Layout();
        var version1 = layout.CreatePackage("1.0.0");
        var version2 = layout.CreatePackage("2.0.0");
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", version1)).Exit.Should().Be(0);

        var updated = await rl.RunAsync("--json", "module", "update", version2);

        updated.Exit.Should().Be(0, Because(updated));
        using (var document = JsonDocument.Parse(updated.Written.Trim()))
        {
            var payload = document.RootElement.GetProperty("data");
            payload.GetProperty("version").GetString().Should().Be("2.0.0");
            payload.GetProperty("warnings").EnumerateArray().Select(item => item.GetString())
                .Should().Contain(item => item!.Contains("trusted code"));
        }
        updated.Written.Should().Contain("2.0.0");
        var listed = await rl.RunAsync("module", "list");
        listed.Written.Should().Contain("2.0.0");

        var rolledBack = await rl.RunAsync("module", "rollback", SampleId);

        rolledBack.Exit.Should().Be(0, Because(rolledBack));
        rolledBack.Written.Should().Contain("1.0.0");
        File.ReadAllText(Path.Combine(layout.Root, SampleId, "module.json"))
            .Should().Contain("\"version\": \"1.0.0\"");
        var after = await rl.RunAsync("module", "list");
        after.Written.Should().Contain("1.0.0");
    }

    [Fact]
    public async Task Install_WithAfterInstalledDependency_Succeeds()
    {
        using var layout = new Layout();
        var accounts = layout.CreatePackage("1.0.0");
        var accountsTarget = Path.Combine(layout.Root, "accounts");
        CopyDirectory(accounts, accountsTarget);
        var accountsManifest = Path.Combine(accountsTarget, "module.json");
        File.WriteAllText(
            accountsManifest,
            File.ReadAllText(accountsManifest)
                .Replace("\"id\": \"external-sample\"", "\"id\": \"accounts\""));
        var package = layout.CreatePackage("1.0.0", after: ["accounts"]);
        var rl = await HarnessAsync(layout.Root);

        var installed = await rl.RunAsync("module", "install", package);

        installed.Exit.Should().Be(0, Because(installed));
        installed.Written.Should().Contain(SampleId);
    }

    [Fact]
    public async Task Update_RefusesWhenTheModuleIsNotInstalled()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var rl = await HarnessAsync(layout.Root);

        var updated = await rl.RunAsync("module", "update", package);

        updated.Exit.Should().Be(1);
        updated.Written.Should().Contain("is not installed");
        Directory.Exists(Path.Combine(layout.Root, SampleId)).Should().BeFalse();
    }

    [Fact]
    public async Task FailedUpdate_LeavesThePreviousModuleInstalled()
    {
        using var layout = new Layout();
        var version1 = layout.CreatePackage("1.0.0");
        var broken = layout.CreatePackage(
            "2.0.0",
            entry: "Re.Sample.ExternalModule.MissingModule");
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", version1)).Exit.Should().Be(0);

        var updated = await rl.RunAsync("module", "update", broken);

        updated.Exit.Should().Be(1);
        File.ReadAllText(Path.Combine(layout.Root, SampleId, "module.json"))
            .Should().Contain("\"version\": \"1.0.0\"");
        (await rl.RunAsync("module", "list")).Written.Should().Contain("1.0.0");
    }

    [Fact]
    public async Task Rollback_RestoresTheReceiptOfThePreviousVersion()
    {
        using var layout = new Layout();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", layout.CreatePackage("1.0.0"))).Exit.Should().Be(0);
        (await rl.RunAsync("module", "update", layout.CreatePackage("2.0.0"))).Exit.Should().Be(0);
        ModuleReceiptStore.Read(layout.Root, SampleId)!.Version.Should().Be("2.0.0");

        (await rl.RunAsync("module", "rollback", SampleId)).Exit.Should().Be(0);

        var receipt = ModuleReceiptStore.Read(layout.Root, SampleId);
        receipt.Should().NotBeNull();
        receipt!.Version.Should().Be("1.0.0");
    }

    [Fact]
    public async Task Rollback_WithoutABackup_Refuses()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);

        var rolledBack = await rl.RunAsync("module", "rollback", SampleId);

        rolledBack.Exit.Should().Be(1);
        rolledBack.Written.Should().Contain("no retained rollback");
        (await rl.RunAsync("module", "list")).Written.Should().Contain("1.0.0");
    }

    [Fact]
    public async Task Install_RefusesARevokedPackageBeforeLoadingIt()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = Path.Combine(layout.Base, "modules.pem");
        File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
        var revocation = WriteRevocation(
            layout.Base,
            "revocations.json",
            key,
            new ModuleRevocationEntry(SampleId, Reason: "withdrawn"));
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)
        {
            RevocationPath = revocation,
        };
        var rl = await HarnessAsync(layout.Root, policy);

        var installed = await rl.RunAsync("module", "install", package);

        installed.Exit.Should().Be(1);
        installed.Written.Should().Contain("revoked");
        Directory.Exists(Path.Combine(layout.Root, SampleId)).Should().BeFalse();
    }

    [Fact]
    public async Task Rollback_RefusesToRestoreARevokedVersion()
    {
        using var layout = new Layout();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", layout.CreatePackage("1.0.0"))).Exit.Should().Be(0);
        (await rl.RunAsync("module", "update", layout.CreatePackage("2.0.0"))).Exit.Should().Be(0);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = Path.Combine(layout.Base, "modules.pem");
        File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
        var revocation = WriteRevocation(
            layout.Base,
            "revocations.json",
            key,
            new ModuleRevocationEntry(SampleId, "1.0.0", Reason: "bad rollback target"));
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)
        {
            RevocationPath = revocation,
        };
        var guarded = await HarnessAsync(layout.Root, policy);

        var rolledBack = await guarded.RunAsync("module", "rollback", SampleId);

        rolledBack.Exit.Should().Be(1);
        rolledBack.Written.Should().Contain("revoked");
        File.ReadAllText(Path.Combine(layout.Root, SampleId, "module.json"))
            .Should().Contain("\"version\": \"2.0.0\"");
    }

    [Fact]
    public async Task Remove_DeletesRetainedRollbackDirectories()
    {
        using var layout = new Layout();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", layout.CreatePackage("1.0.0"))).Exit.Should().Be(0);
        (await rl.RunAsync("module", "update", layout.CreatePackage("2.0.0"))).Exit.Should().Be(0);
        var backups = Path.Combine(layout.Root, ".backups", SampleId);
        Directory.Exists(backups).Should().BeTrue();

        (await rl.RunAsync("module", "remove", SampleId, "--yes")).Exit.Should().Be(0);

        Directory.Exists(backups).Should().BeFalse();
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
            + "\",\n  \"signature\": \"AAAA\",\n  \"signatureAlgorithm\": \"ecdsa-p256-sha256\","
            + "\n  \"signatureVersion\": 6,\n  \"files\": [{\"path\": \"Re.Sample.ExternalModule.dll\", \"sha256\": \""
            + new string('0', 64) + "\", \"bytes\": 1}]\n}\n";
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
        var payload = document.RootElement.GetProperty("data");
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
    public async Task List_UsesTheStartupRevocationSnapshot_WithoutReportingTheListMissing()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var installer = await HarnessAsync(layout.Root);
        (await installer.RunAsync("module", "install", package)).Exit.Should().Be(0);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = Path.Combine(layout.Base, "modules.pem");
        File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
        var revocationPath = WriteRevocation(layout.Base, "revocations.json", key);
        var revocations = ModuleRevocationList.Load(
            revocationPath,
            key,
            null,
            TimeSpan.FromDays(1),
            DateTimeOffset.UtcNow,
            out var revocationError);
        revocations.Should().NotBeNull(revocationError);
        var rl = await HarnessAsync(
            layout.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)
            {
                RequireRevocation = true,
            },
            startupRevocations: revocations);

        var listed = await rl.RunAsync("module", "list");

        listed.Exit.Should().Be(0, Because(listed));
        listed.Written.Should().Contain(SampleId);
        listed.Written.Should().NotContain("Module revocation is required");
    }

    [Fact]
    public async Task List_WithAConfiguredLocalRevocationList_DoesNotReportTheListMissing()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var installer = await HarnessAsync(layout.Root);
        (await installer.RunAsync("module", "install", package)).Exit.Should().Be(0);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = Path.Combine(layout.Base, "modules.pem");
        File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
        var revocationPath = WriteRevocation(layout.Base, "revocations.json", key);
        var rl = await HarnessAsync(
            layout.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)
            {
                RevocationPath = revocationPath,
                RequireRevocation = true,
            });

        var listed = await rl.RunAsync("module", "list");

        listed.Exit.Should().Be(0, Because(listed));
        listed.Written.Should().Contain(SampleId);
        listed.Written.Should().NotContain("Module revocation is required");
    }

    [Fact]
    public async Task Show_UsesTheStartupRevocationSnapshot()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var installer = await HarnessAsync(layout.Root);
        (await installer.RunAsync("module", "install", package)).Exit.Should().Be(0);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = Path.Combine(layout.Base, "modules.pem");
        File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
        var revocationPath = WriteRevocation(
            layout.Base,
            "revocations.json",
            key,
            new ModuleRevocationEntry(SampleId, Reason: "withdrawn"));
        var revocations = ModuleRevocationList.Load(
            revocationPath,
            key,
            null,
            TimeSpan.FromDays(1),
            DateTimeOffset.UtcNow,
            out var revocationError);
        revocations.Should().NotBeNull(revocationError);
        var rl = await HarnessAsync(
            layout.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath),
            startupRevocations: revocations);

        var shown = await rl.RunAsync("module", "show", SampleId);

        shown.Exit.Should().Be(1);
        shown.Written.Should().Contain("revoked");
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
    public async Task CleanupPreviewThenConfirmationMovesIgnoredFoldersAndReceipts()
    {
        using var layout = new Layout();
        Directory.CreateDirectory(layout.Root);
        var steam = Path.Combine(layout.Root, "steam");
        var discord = Path.Combine(layout.Root, "discord");
        Directory.CreateDirectory(steam);
        Directory.CreateDirectory(discord);
        File.WriteAllText(Path.Combine(steam, "module.json"), "{ legacy");
        File.WriteAllText(Path.Combine(discord, "module.json"), "{ legacy");
        ModuleReceiptStore.Stage(
            layout.Root,
            new ModuleReceipt(
                ModuleReceipt.CurrentSchemaVersion,
                "steam",
                "0.1.0-pre",
                new string('a', 64),
                "local",
                DateTimeOffset.UtcNow,
                []));
        var refusals = new[]
        {
            Refusal(steam, "steam"),
            Refusal(discord, "discord"),
        };
        var rl = await HarnessAsync(layout.Root, releaseRefusals: refusals);

        var preview = await rl.RunAsync("module", "cleanup");

        preview.Exit.Should().Be(0, Because(preview));
        preview.Written.Should().Contain("Ignored modules (2)")
            .And.Contain("Preview only")
            .And.Contain("rl module cleanup --yes")
            .And.Contain("steam")
            .And.Contain("discord");
        Directory.Exists(steam).Should().BeTrue("preview must not move anything");
        Directory.Exists(discord).Should().BeTrue();

        var previewJson = await rl.RunAsync("--json", "module", "cleanup");
        using (var previewDocument = JsonDocument.Parse(previewJson.Written.Trim()))
        {
            var data = previewDocument.RootElement.GetProperty("data");
            data.GetProperty("ignored").GetArrayLength().Should().Be(2);
            data.GetProperty("moved").GetBoolean().Should().BeFalse();
            data.GetProperty("next").GetString().Should().Be("rl module cleanup --yes");
        }

        var cleaned = await rl.RunAsync("module", "cleanup", "--yes");

        cleaned.Exit.Should().Be(0, Because(cleaned));
        cleaned.Written.Should().Contain("Moved").And.Contain("Backup").And.Contain(".stale");
        Directory.Exists(steam).Should().BeFalse();
        Directory.Exists(discord).Should().BeFalse();
        Directory.Exists(Path.Combine(layout.Root, ModuleReceiptStore.DirectoryName, "steam.json"))
            .Should().BeFalse("the ignored module receipt is removed with its folder");
        var backup = Directory.EnumerateDirectories(
            Path.Combine(layout.Root, ".stale")).Should().ContainSingle().Subject;
        Directory.Exists(Path.Combine(backup, "steam")).Should().BeTrue();
        Directory.Exists(Path.Combine(backup, "discord")).Should().BeTrue();

        var after = await rl.RunAsync("module", "cleanup");
        after.Exit.Should().Be(0, Because(after));
        after.Written.Should().Contain("Nothing to clean");
    }

    [Fact]
    public async Task CleanupSkipsSymbolicLinksAndKeepsThemOutOfMoves()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var layout = new Layout();
        Directory.CreateDirectory(layout.Root);
        var outside = Path.Combine(layout.Base, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "sentinel"), "keep");
        var link = Path.Combine(layout.Root, "linked");
        Directory.CreateSymbolicLink(link, outside);
        var real = Path.Combine(layout.Root, "old");
        Directory.CreateDirectory(real);
        var rl = await HarnessAsync(
            layout.Root,
            releaseRefusals: [Refusal(real, "old"), Refusal(link, "linked")]);

        var cleaned = await rl.RunAsync("module", "cleanup", "--yes");

        cleaned.Exit.Should().Be(0, Because(cleaned));
        cleaned.Written.Should().Contain("Skipped").And.Contain("linked");
        Directory.Exists(real).Should().BeFalse();
        Directory.Exists(link).Should().BeTrue();
        File.Exists(Path.Combine(outside, "sentinel")).Should().BeTrue();
    }

    [Fact]
    public async Task ListShowsOneAggregateWarningForIgnoredFolders()
    {
        using var layout = new Layout();
        Directory.CreateDirectory(layout.Root);
        var first = Path.Combine(layout.Root, "steam");
        var second = Path.Combine(layout.Root, "discord");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        var rl = await HarnessAsync(
            layout.Root,
            releaseRefusals: [Refusal(first, "steam"), Refusal(second, "discord")]);

        var listed = await rl.RunAsync("module", "list");

        listed.Exit.Should().Be(0, Because(listed));
        listed.Written.Should().Contain("2 module folders in the user module root were ignored")
            .And.Contain("module cleanup");
        listed.Written.Should().NotContain("outside the verified release image");
    }

    private static ModuleReleaseRefusal Refusal(string directory, string moduleId) =>
        new(
            Path.GetFullPath(directory),
            moduleId,
            null,
            ReleaseInventoryStatus.OutsideReleaseRoot,
            ReleaseInventoryReason.OutsideReleaseRoot,
            $"Module directory '{Path.GetFullPath(directory)}' is outside the verified release image.");

    [Fact]
    public async Task PinnedTrust_RejectsAnUnsignedPackage_AndLeavesNoTarget()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var keyPath = Path.Combine(layout.Base, "modules.pem");
        string revocationPath;
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            revocationPath = WriteRevocation(layout.Base, "revocations.json", key);
        }
        var rl = await HarnessAsync(
            layout.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
            {
                RevocationPath = revocationPath,
            });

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

    [Fact]
    public async Task Verify_WithLoad_ChecksEntryMetadataWithoutLoadingTheAssembly()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);

        var verified = await rl.RunAsync("module", "verify", package, "--load");

        verified.Exit.Should().Be(0, Because(verified));
        verified.Written.Should().Contain("entry metadata")
            .And.Contain("no assembly")
            .And.Contain("external-sample");
        verified.Written.Should().NotContain("Loaded",
            "Stage 1 verification must not execute package code, including under --load");
        Directory.Exists(Path.Combine(layout.Root, SampleId))
            .Should().BeFalse("verify never installs");
    }

    [Fact]
    public async Task Install_FromATarGzArchive_ExtractsAndValidatesThePackage()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var tool = Path.Combine(package, "tool");
        File.WriteAllText(tool, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                tool,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var archive = Path.Combine(layout.Base, "external-sample-1.0.0.tar.gz");
        CreateTarGz(package, archive, includeBaseDirectory: true);
        var rl = await HarnessAsync(layout.Root);

        var installed = await rl.RunAsync("module", "install", archive);

        installed.Exit.Should().Be(0, Because(installed));
        File.Exists(Path.Combine(layout.Root, SampleId, "module.json"))
            .Should().BeTrue("the archive becomes a normal installed module");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(Path.Combine(layout.Root, SampleId, "tool"))
                .Should().HaveFlag(UnixFileMode.UserExecute,
                    "an installed sidecar or helper must stay executable");
        }
        (await rl.RunAsync("module", "list")).Written.Should().Contain(SampleId);
    }

    [Fact]
    public async Task LocalArchiveInstallCanBeRestoredFromItsLock()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var archive = Path.Combine(layout.Base, "external-sample-1.0.0.tar.gz");
        CreateTarGz(package, archive, includeBaseDirectory: true);
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", archive)).Exit.Should().Be(0);
        var lockPath = Path.Combine(layout.Root, ModuleLockStore.FileName);
        var document = ModuleLockStore.Read(layout.Root, out var error);
        error.Should().BeNull();
        document!.Modules.Should().ContainSingle().Which.Archive.Should().Be(archive);
        var saved = Path.Combine(layout.Base, "archive.lock.json");
        File.Copy(lockPath, saved);

        (await rl.RunAsync("module", "remove", SampleId, "--yes")).Exit.Should().Be(0);
        var restored = await rl.RunAsync("--json", "module", "restore", "--lock", saved);

        restored.Exit.Should().Be(0, Because(restored));
        using (var restoredDocument = JsonDocument.Parse(restored.Written.Trim()))
        {
            restoredDocument.RootElement.GetProperty("data").GetProperty("lock").GetString()
                .Should().Be(Path.GetFullPath(saved));
        }
        File.Exists(Path.Combine(layout.Root, SampleId, "module.json")).Should().BeTrue();
    }

    [Fact]
    public void Extraction_DetectsGzipWhenTheCacheNameHasNoArchiveSuffix()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var tool = Path.Combine(package, "tool");
        File.WriteAllText(tool, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                tool,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var archive = Path.Combine(layout.Base, "external-sample-1.0.0.tar.gz");
        CreateTarGz(package, archive, includeBaseDirectory: true);
        var cached = Path.Combine(layout.Base, "digest.pkg");
        File.Copy(archive, cached);
        var destination = Path.Combine(layout.Base, "extracted");

        ModuleManagementOperations.ExtractPackageArchive(cached, destination);

        Directory.GetFiles(destination, "module.json", SearchOption.AllDirectories)
            .Should().ContainSingle("the digest-named registry cache still holds a gzip tar");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(Directory.GetFiles(destination, "tool", SearchOption.AllDirectories).Single())
                .Should().HaveFlag(UnixFileMode.UserExecute,
                    "tar extraction must preserve the executable bit");
        }
    }

    [Fact]
    public async Task Install_FromAFlatArchive_ReadsModuleJsonAtTheRoot()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var archive = Path.Combine(layout.Base, "flat-package.tar.gz");
        CreateTarGz(package, archive, includeBaseDirectory: false);
        var rl = await HarnessAsync(layout.Root);

        var installed = await rl.RunAsync("module", "install", archive);

        installed.Exit.Should().Be(0, Because(installed));
        File.Exists(Path.Combine(layout.Root, SampleId, "module.json")).Should().BeTrue();
    }

    [Fact]
    public async Task Install_RejectsAnArchivePathTraversal()
    {
        using var layout = new Layout();
        var archive = Path.Combine(layout.Base, "evil.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(
                zip.CreateEntry("../escaped.txt").Open());
            writer.Write("escape");
        }

        var rl = await HarnessAsync(layout.Root);
        var installed = await rl.RunAsync("module", "install", archive);

        installed.Exit.Should().Be(1);
        installed.Written.Should().Contain("escapes");
        File.Exists(Path.Combine(layout.Base, "escaped.txt")).Should().BeFalse();
        Directory.Exists(Path.Combine(layout.Root, SampleId)).Should().BeFalse();
    }

    [Fact]
    public void ExtractPackageArchive_RefusesATraversalEntry()
    {
        using var layout = new Layout();
        var archive = Path.Combine(layout.Base, "evil-package.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("../escaped.txt").Open());
            writer.Write("escape");
        }
        var destination = Path.Combine(layout.Base, "destination");

        var act = () => ModuleManagementOperations.ExtractPackageArchive(archive, destination);

        act.Should().Throw<InvalidDataException>().WithMessage("*escapes*");
        File.Exists(Path.Combine(layout.Base, "escaped.txt")).Should().BeFalse();
    }

    [Fact]
    public void ExtractPackageArchive_RefusesAChildDirectorySymlink()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var layout = new Layout();
        var outside = Path.Combine(layout.Base, "outside");
        Directory.CreateDirectory(outside);
        var destination = Path.Combine(layout.Base, "linked-destination");
        Directory.CreateDirectory(destination);
        Directory.CreateSymbolicLink(Path.Combine(destination, "child"), outside);
        var archive = Path.Combine(layout.Base, "child-link.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("child/escaped.txt").Open());
            writer.Write("escape");
        }

        var act = () => ModuleManagementOperations.ExtractPackageArchive(archive, destination);

        act.Should().Throw<InvalidDataException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty(
            "extraction must not write through a symlinked directory");
    }

    [Fact]
    public void ExtractPackageArchive_ExtractsANormalZip()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var archive = Path.Combine(layout.Base, "package.zip");
        ZipFile.CreateFromDirectory(package, archive);
        var destination = Path.Combine(layout.Base, "zip-out");

        ModuleManagementOperations.ExtractPackageArchive(archive, destination);

        File.Exists(Path.Combine(destination, "module.json")).Should().BeTrue();
    }

    [Fact]
    public void ExtractPackageArchive_ExtractsANormalTar()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var archive = Path.Combine(layout.Base, "package.tar");
        TarFile.CreateFromDirectory(package, archive, includeBaseDirectory: false);
        var destination = Path.Combine(layout.Base, "tar-out");

        ModuleManagementOperations.ExtractPackageArchive(archive, destination);

        File.Exists(Path.Combine(destination, "module.json")).Should().BeTrue();
    }

    [Fact]
    public void ExtractPackageArchive_DetectsATarWhoseFirstEntryStartsWithPk()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var named = Path.Combine(layout.Base, "PKG");
        CopyDirectory(package, named);
        var archive = Path.Combine(layout.Base, "PKG.tar");
        TarFile.CreateFromDirectory(named, archive, includeBaseDirectory: true);
        var destination = Path.Combine(layout.Base, "pk-tar-out");

        ModuleManagementOperations.ExtractPackageArchive(archive, destination);

        File.Exists(Path.Combine(destination, "PKG", "module.json")).Should().BeTrue(
            "a tar entry starting with PK is not a zip signature");
    }

    [Fact]
    public async Task List_ShowsABundledModuleAndInstallRefusesToShadowIt()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var bundledRoot = Path.Combine(layout.Base, "bundled");
        var bundledPackage = Path.Combine(bundledRoot, SampleId);
        CopyDirectory(package, bundledPackage);
        var rl = await HarnessAsync(layout.Root, bundledRoot: bundledRoot);

        var listed = await rl.RunAsync("module", "list");

        listed.Exit.Should().Be(0, Because(listed));
        listed.Written.Should().Contain("bundled");
        listed.Written.Should().Contain(SampleId);

        var installed = await rl.RunAsync("module", "install", package);
        installed.Exit.Should().Be(1);
        installed.Written.Should().Contain("bundled");
        Directory.Exists(Path.Combine(layout.Root, SampleId)).Should().BeFalse();

        var removed = await rl.RunAsync("module", "remove", SampleId, "--yes");
        removed.Exit.Should().Be(1);
        removed.Written.Should().Contain("bundled");
        Directory.Exists(bundledPackage).Should().BeTrue();
    }

    [Fact]
    public async Task Install_RecordsTheAcceptedDigestInTheTrustHistory()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);

        var store = Path.Combine(layout.Root, ".trust", "modules.json");
        File.Exists(store).Should().BeTrue("an install records the accepted package digest");
        File.ReadAllText(store).Should().Contain(SampleId).And.Contain("1.0.0");

        var audited = await rl.RunAsync("module", "audit");
        audited.Exit.Should().Be(0, Because(audited));
        audited.Written.Should().Contain("TrustStore").And.Contain("present (1 records)");
    }

    [Fact]
    public async Task Audit_FlagsAHandCopiedDigestNotInTrustHistory()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage("1.0.0");
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);
        var target = Path.Combine(layout.Root, SampleId);
        TestDirectory.Delete(target);
        CopyDirectory(package, target);
        File.AppendAllText(Path.Combine(target, "Re.Sample.ExternalModule.dll"), "tampered");

        var audited = await rl.RunAsync("module", "audit");

        audited.Exit.Should().Be(1);
        audited.Written.Should().Contain("Finding").And.Contain("digest is not in the local trust");
        var listed = await rl.RunAsync("module", "list");
        listed.Exit.Should().Be(0, "the audit finding must not hide the installed manifest");
        listed.Written.Should().Contain(SampleId);
    }

    [Fact]
    public async Task CorruptTrustHistory_IsReportedWithoutHidingTheModule()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);
        var store = Path.Combine(layout.Root, ".trust", "modules.json");
        File.WriteAllText(store, "{ this is not json");

        var audited = await rl.RunAsync("module", "audit");

        audited.Exit.Should().Be(1);
        var flattened = string.Join(
            ' ',
            audited.Written.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        flattened.Should().Contain("Trust store").And.Contain("could not be read");
        var listed = await rl.RunAsync("module", "list");
        listed.Exit.Should().Be(0);
        listed.Written.Should().Contain(SampleId);
    }

    [Fact]
    public async Task Rollback_RecordsTheRestoredDigest()
    {
        using var layout = new Layout();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", layout.CreatePackage("1.0.0"))).Exit.Should().Be(0);
        (await rl.RunAsync("module", "update", layout.CreatePackage("2.0.0"))).Exit.Should().Be(0);
        (await rl.RunAsync("module", "rollback", SampleId)).Exit.Should().Be(0);

        var audited = await rl.RunAsync("module", "audit");
        audited.Exit.Should().Be(0, Because(audited));
        audited.Written.Should().Contain("present (1 records)");
    }

    [Fact]
    public async Task AuditJsonCarriesDynamicNotesAndWarnings()
    {
        using var layout = new Layout();
        var package = layout.CreatePackage();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", package)).Exit.Should().Be(0);
        Directory.Delete(Path.Combine(layout.Root, SampleId), recursive: true);
        File.Delete(Path.Combine(layout.Root, ModuleLockStore.FileName));

        var audited = await rl.RunAsync("--json", "module", "audit");

        audited.Exit.Should().Be(0, Because(audited));
        using var document = JsonDocument.Parse(audited.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("notes").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(item => item!.Contains("Receipt for 'external-sample' remains"));
        data.GetProperty("warnings").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(item => item!.Contains("trusted code"));
    }

    [Fact]
    public async Task Restore_RefusesALocalInstallWithoutAPortableArchive()
    {
        using var layout = new Layout();
        var rl = await HarnessAsync(layout.Root);
        (await rl.RunAsync("module", "install", layout.CreatePackage("1.0.0"))).Exit.Should().Be(0);
        File.Exists(Path.Combine(layout.Root, ModuleLockStore.FileName)).Should().BeTrue();

        var restored = await rl.RunAsync("module", "restore");

        restored.Exit.Should().Be(1);
        restored.Written.Should().Contain("cannot restore local directory installs")
            .And.Contain(SampleId);
        File.Exists(Path.Combine(layout.Root, SampleId, "module.json")).Should().BeTrue();
    }

    [Fact]
    public void ModuleLockCommandReportsRestorableAndLocalEntries()
    {
        using var layout = new Layout();
        Directory.CreateDirectory(layout.Root);
        var receipt = new ModuleReceipt(
            ModuleReceipt.CurrentSchemaVersion,
            SampleId,
            "1.0.0",
            new string('a', 64),
            "local",
            DateTimeOffset.UtcNow,
            []);
        ModuleReceiptStore.Stage(layout.Root, receipt);
        var lockPath = ModuleLockStore.Write(
            layout.Root,
            [receipt],
            DateTimeOffset.UtcNow);

        var document = ModuleLockStore.ReadFile(lockPath, out var error);

        error.Should().BeNull();
        document!.Modules.Should().ContainSingle().Which.Archive.Should().BeNull();
    }

    [Fact]
    public void StartupRecoveryRollsBackAPreparedModuleJournal()
    {
        using var layout = new Layout();
        var target = Path.Combine(layout.Root, SampleId);
        var backup = Path.Combine(layout.Root, ".backups", SampleId, "previous");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(target, "value"), "new");
        File.WriteAllText(Path.Combine(backup, "value"), "old");
        var journal = ModuleReceiptStore.TransactionDirectoryFor(layout.Root);
        Directory.CreateDirectory(journal);
        File.WriteAllText(
            Path.Combine(journal, "crashed.json"),
            System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    operation = "module-install",
                    state = "prepared",
                    entries = new[]
                    {
                        new
                        {
                            target,
                            staged = Path.Combine(layout.Root, "gone"),
                            backup,
                            targetExisted = true,
                        },
                    },
                },
                AtomicFile.JsonOptions));

        var error = ModuleDelivery.Recover(layout.Root);

        error.Should().BeNull();
        File.ReadAllText(Path.Combine(target, "value")).Should().Be("old");
        Directory.Exists(backup).Should().BeFalse();
    }

    [Fact]
    public void CachePruneKeepsTheNewestPackagesAndDeletesOnlyStaleFiles()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "rook-module-cache", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "packages"));
        try
        {
            var freshPackage = Path.Combine(root, "packages", "fresh.pkg");
            var oldPackage = Path.Combine(root, "packages", "old.pkg");
            File.WriteAllText(freshPackage, "fresh");
            File.WriteAllText(oldPackage, "old");
            File.SetLastWriteTimeUtc(freshPackage, DateTime.UtcNow);
            File.SetLastWriteTimeUtc(oldPackage, DateTime.UtcNow.AddDays(-60));
            var oldDocument = Path.Combine(root, "old.json");
            var freshDocument = Path.Combine(root, "fresh.json");
            File.WriteAllText(oldDocument, "{}");
            File.WriteAllText(freshDocument, "{}");
            File.SetLastWriteTimeUtc(oldDocument, DateTime.UtcNow.AddDays(-60));
            File.SetLastWriteTimeUtc(freshDocument, DateTime.UtcNow);
            var staleTemporary = Path.Combine(root, "orphan.tmp");
            File.WriteAllText(staleTemporary, "partial");
            File.SetLastWriteTimeUtc(staleTemporary, DateTime.UtcNow.AddHours(-2));

            var preview = ModuleCachePruner.Prune(
                root, TimeSpan.FromDays(30), keepPackages: 1, dryRun: true);

            preview.Errors.Should().BeEmpty();
            preview.Deleted.Should().Be(3);
            File.Exists(oldPackage).Should().BeTrue("a dry run never deletes");

            var result = ModuleCachePruner.Prune(
                root, TimeSpan.FromDays(30), keepPackages: 1, dryRun: false);

            result.Deleted.Should().Be(3);
            result.Kept.Should().Be(1);
            result.Bytes.Should().BeGreaterThan(0);
            result.Errors.Should().BeEmpty();
            File.Exists(freshPackage).Should().BeTrue("the newest package stays for offline reinstall");
            File.Exists(oldPackage).Should().BeFalse();
            File.Exists(freshDocument).Should().BeTrue();
            File.Exists(oldDocument).Should().BeFalse();
            File.Exists(staleTemporary).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task LoadingARegistryPrunesExpiredCacheButKeepsFreshDocumentsAndPackages()
    {
        using var layout = new Layout();
        var services = new ModuleServices();
        services.Provide(new ProductPaths(
            Path.Combine(layout.Base, "data"),
            Path.Combine(layout.Base, "config"),
            Path.Combine(layout.Base, "cache")));
        var registryCache = ModuleRegistryLoader.CacheRootFor(services);
        var packages = Path.Combine(registryCache, "packages");
        Directory.CreateDirectory(packages);
        var now = DateTime.UtcNow;
        var expiredDocument = Path.Combine(registryCache, "expired.json");
        var freshDocument = Path.Combine(registryCache, "fresh.json");
        File.WriteAllText(expiredDocument, "{}");
        File.WriteAllText(freshDocument, "{}");
        File.SetLastWriteTimeUtc(expiredDocument, now.AddDays(-60));
        File.SetLastWriteTimeUtc(freshDocument, now);
        var packagePaths = Enumerable.Range(0, ModuleCachePruner.DefaultKeepPackages + 2)
            .Select(index => Path.Combine(packages, $"package-{index:D2}.pkg"))
            .ToArray();
        for (var index = 0; index < packagePaths.Length; index++)
        {
            File.WriteAllText(packagePaths[index], "package");
            File.SetLastWriteTimeUtc(packagePaths[index], now.AddDays(-40 - index));
        }

        var registryPath = Path.Combine(layout.Base, "registry.json");
        File.WriteAllText(
            registryPath,
            JsonSerializer.Serialize(new ModuleRegistryDocument(
                Name: "Test registry",
                IssuedAt: DateTimeOffset.UtcNow,
                ExpiresAt: DateTimeOffset.UtcNow.AddDays(30))));
        var loader = new ModuleRegistryLoader(
            new ModuleDeployment(
                layout.Root,
                new ModuleTrustPolicy(ModuleTrustMode.Permissive)),
            services);

        var loaded = await loader.LoadAsync(registryPath, refresh: true, CancellationToken.None);

        loaded.Error.Should().BeNull();
        loaded.Registry.Should().NotBeNull();
        File.Exists(expiredDocument).Should().BeFalse("expired cache documents are pruned");
        File.Exists(freshDocument).Should().BeTrue("fresh cache documents are retained");
        packagePaths.Take(ModuleCachePruner.DefaultKeepPackages)
            .Should().OnlyContain(path => File.Exists(path),
                "the newest package archives stay for offline reinstall");
        packagePaths.Skip(ModuleCachePruner.DefaultKeepPackages)
            .Should().OnlyContain(path => !File.Exists(path),
                "aged packages beyond the newest retained set are pruned");
    }

    private static void CreateTarGz(
        string source,
        string destination,
        bool includeBaseDirectory)
    {
        var tar = destination + ".tar";
        TarFile.CreateFromDirectory(source, tar, includeBaseDirectory);
        using (var input = File.OpenRead(tar))
        using (var output = File.Create(destination))
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
        {
            input.CopyTo(gzip);
        }
        File.Delete(tar);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                CopyDirectory(entry, target);
            }
            else
            {
                File.Copy(entry, target);
            }
        }
    }

    private static async Task<SurfaceFixture.CliHarness> HarnessAsync(
        string root,
        ModuleTrustPolicy? policy = null,
        string? bundledRoot = null,
        ModuleRevocationList? startupRevocations = null,
        Action<ModuleServices>? configureServices = null,
        IReadOnlyList<ModuleReleaseRefusal>? releaseRefusals = null)
    {
        var services = new ModuleServices();
        configureServices?.Invoke(services);
        var plugin = new ModuleManagementPlugin(
            new ModuleDeployment(
                root,
                policy ?? ModuleTrustPolicy.Permissive,
                bundledRoot is null ? null : [bundledRoot]),
            services,
            startupRevocations)
        {
            ReleaseRefusals = releaseRefusals ?? [],
        };
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModuleManagementPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private static string WriteRevocation(
        string directory,
        string name,
        ECDsa key,
        params ModuleRevocationEntry[] entries)
    {
        var now = DateTimeOffset.UtcNow;
        var document = new ModuleRevocationDocument(
            IssuedAt: now,
            ExpiresAt: now.AddDays(30),
            Revoked: entries);
        document = document.Sign(key);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, document.ToSignedJson());
        return path;
    }

    private static string Because(SurfaceFixture.Captured captured) =>
        captured.Exit == 0
            ? string.Empty
            : $"stdout:{Environment.NewLine}{captured.Written}"
              + $"{Environment.NewLine}stderr:{Environment.NewLine}{captured.Error}";

    private sealed class HealthTestGame(string id) : IGameStatus
    {
        public string Id => id;

        public string DisplayName => id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, true, "ready", []));
    }

    private sealed class FakeOfficialAddonRefresh : IOfficialAddonRefresh
    {
        public int Calls { get; private set; }

        public Task<OfficialAddonRefreshResult> RefreshAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new OfficialAddonRefreshResult(true, null, true, null));
        }
    }

    /// <summary>A throwaway module layout: a root plus a source package built from the external
    /// sample's real build output, so the tested package is one a module author would publish.</summary>
    private sealed class Layout : IDisposable
    {
        public Layout()
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "rook-module-management",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Base);
        }

        public string Base { get; }

        public string Root => Path.Combine(Base, "modules");

        public string CreatePackage(
            string? version = null,
            string? entry = null,
            IReadOnlyList<string>? after = null)
        {
            var source = Path.Combine(
                Base,
                "package-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(source);
            var assembly = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
            File.Copy(assembly, Path.Combine(source, Path.GetFileName(assembly)));
            var manifest = File.ReadAllText(SampleManifest());
            if (version is not null)
            {
                manifest = manifest.Replace(
                    "\"schemaVersion\": 5,",
                    "\"schemaVersion\": 5,\n  \"version\": \"" + version + "\",");
            }
            if (entry is not null)
            {
                manifest = manifest.Replace(
                    "\"entry\": \"Re.Sample.ExternalModule.ExternalModule\"",
                    "\"entry\": \"" + entry + "\"");
            }
            if (after is not null)
            {
                manifest = manifest.Replace(
                    "\"schemaVersion\": 5,",
                    "\"schemaVersion\": 5,\n  \"after\": ["
                    + string.Join(",", after.Select(item => "\"" + item + "\""))
                    + "],");
            }
            File.WriteAllText(Path.Combine(source, "module.json"), manifest);
            return source;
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
