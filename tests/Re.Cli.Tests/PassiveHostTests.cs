using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Play;
using Re.Cli;
using Re.Cli.App;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class PassiveHostTests
{
    private const string Version = "test-version";

    [Fact]
    public void TrustModeReadModelRoundTripsAndFallsBackUntilPublished()
    {
        var root = Directory.CreateTempSubdirectory("rook-passive-model-").FullName;
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"),
                Path.Combine(root, "run"));
            PassiveHost.CanReadWithoutStore(paths).Should().BeTrue(
                "a fresh profile has no product store to consult");

            Directory.CreateDirectory(Path.GetDirectoryName(paths.Store)!);
            File.WriteAllText(paths.Store, "existing");
            PassiveHost.CanReadWithoutStore(paths).Should().BeFalse(
                "an existing store without a read model uses the active fallback once");
            StaticReadModelStore.HasReadableSettingsModel(paths).Should().BeFalse();

            StaticReadModelStore.WriteTrustMode(paths, "pinned");
            StaticReadModelStore.TryReadTrustMode(paths, out var mode).Should().BeTrue();
            mode.Should().Be("pinned");
            PassiveHost.CanReadWithoutStore(paths).Should().BeTrue();

            StaticReadModelStore.WriteTrustMode(paths, null);
            StaticReadModelStore.TryReadTrustMode(paths, out mode).Should().BeTrue();
            mode.Should().BeNull();
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void MatchesModuleListAndShowWithGlobalOrLocalSwitches()
    {
        PassiveHost.Matches(["module", "list"]).Should().BeTrue();
        PassiveHost.Matches(["--json", "module", "list", "--details"]).Should().BeTrue();
        PassiveHost.Matches(["--no-color", "module", "show", "accounts"]).Should().BeTrue();
        PassiveHost.Matches(["module", "audit"]).Should().BeTrue();
        PassiveHost.Matches(["--json", "cache", "status"]).Should().BeTrue();
        PassiveHost.MatchesCacheStatus(["--json", "cache", "status"]).Should().BeTrue();
        PassiveHost.MatchesCacheStatus(["cache", "refresh"]).Should().BeFalse();
    }

    [Fact]
    public void MatchesStatusWithGlobalAndLocalSwitchesButNotHelpOrPositionals()
    {
        PassiveHost.Matches(["status"]).Should().BeTrue();
        PassiveHost.Matches(["--json", "status"]).Should().BeTrue();
        PassiveHost.Matches(["--no-color", "status", "--json"]).Should().BeTrue();
        PassiveHost.MatchesStatus(["--json", "status"]).Should().BeTrue();
        PassiveHost.MatchesStatus(["status", "--help"]).Should().BeFalse(
            "help routes through the passive command-surface manual");
        PassiveHost.MatchesStatus(["status", "-h"]).Should().BeFalse();
        PassiveHost.MatchesStatus(["status", "--version"]).Should().BeFalse();
        PassiveHost.Matches(["status", "--help"]).Should().BeFalse();
        PassiveHost.Matches(["status", "extra"]).Should().BeFalse();
        PassiveHost.Matches(["--", "status"]).Should().BeFalse();
        PassiveHost.MatchesStatus(["cache", "status"]).Should().BeFalse();
        PassiveHost.MatchesStatus([]).Should().BeFalse();
        PassiveHost.Matches(["status", "--refresh"]).Should().BeFalse(
            "an explicit live refresh must compose the active path");
        PassiveHost.MatchesStatus(["status", "--refresh"]).Should().BeFalse();
        PassiveHost.IsStatusRefresh(["--json", "status", "--refresh"]).Should().BeTrue();
        PassiveHost.IsStatusRefresh(["status", "--refresh", "extra"]).Should().BeFalse();
        PassiveHost.IsStatusRefresh(["status", "--help", "--refresh"]).Should().BeFalse();
        PassiveHost.StripStatusRefresh(["--json", "status", "--refresh"])
            .Should().Equal("--json", "status");
        PassiveHost.StripStatusRefresh(["status"]).Should().Equal("status");
    }

    [Fact]
    public void MatchesModuleSchemaIncludingOutputOption()
    {
        PassiveHost.Matches(["module", "schema"]).Should().BeTrue();
        PassiveHost.Matches(["--json", "module", "schema"]).Should().BeTrue();
        PassiveHost.Matches(["module", "schema", "--output", "module.schema.json"]).Should().BeTrue();
        PassiveHost.Matches(["module", "schema", "--output=module.schema.json"]).Should().BeTrue();
        PassiveHost.Matches(["module", "schema", "--output", "out/schema.json", "--json"])
            .Should().BeTrue();
        PassiveHost.MatchesModuleSchema(["--no-color", "module", "schema", "--output", "schema.json"])
            .Should().BeTrue();
        PassiveHost.MatchesModuleSchema(["module", "show", "accounts"]).Should().BeFalse();
        PassiveHost.MatchesModuleSchema(["cache", "status"]).Should().BeFalse();

        PassiveHost.Matches(["module", "grants"]).Should().BeTrue();
        PassiveHost.Matches(["--json", "module", "grants", "--schema"]).Should().BeTrue();
        PassiveHost.Matches(["--no-color", "module", "grants", "some-module"]).Should().BeTrue();
        PassiveHost.MatchesModuleGrants(["module", "grants", "some-module"]).Should().BeTrue();
        PassiveHost.MatchesModuleGrants(["module", "grants", "--schema"]).Should().BeTrue();
        PassiveHost.MatchesModuleGrants(["module", "grants", "--help"]).Should().BeFalse();
        PassiveHost.Matches(["module", "grants", "one", "two"]).Should().BeFalse();
    }

    [Fact]
    public void MatchesCompletionShellScriptsButNotCompletionComplete()
    {
        foreach (var shell in new[] { "bash", "zsh", "fish", "powershell" })
        {
            PassiveHost.Matches(["completion", shell]).Should().BeTrue();
            PassiveHost.Matches(["--json", "completion", shell]).Should().BeTrue();
            PassiveHost.MatchesCompletionScript(
                ["completion", shell, "--frontend", "rl-complete", "--cache", "/tmp/completion.json"])
                .Should().BeTrue();
            PassiveHost.Matches(["completion", shell, "--help"]).Should().BeFalse();
            PassiveHost.Matches(["completion", shell, "-h"]).Should().BeFalse();
            PassiveHost.Matches(["completion", shell, "--version"]).Should().BeFalse();
        }

        PassiveHost.Matches(["completion", "complete", "rl "]).Should().BeFalse();
        PassiveHost.Matches(["completion"]).Should().BeFalse();
        PassiveHost.MatchesCompletionScript(["cache", "status"]).Should().BeFalse();
    }

    [Fact]
    public void MayRequestHelpDetectsOnlyHelpSpellingsBeforeTheTerminator()
    {
        PassiveHost.MayRequestHelp(["--help"]).Should().BeTrue();
        PassiveHost.MayRequestHelp(["-h"]).Should().BeTrue();
        PassiveHost.MayRequestHelp(["--no-color", "module", "list", "--help"]).Should().BeTrue();
        PassiveHost.MayRequestHelp(["echo", "--", "--help"]).Should().BeFalse();
        PassiveHost.MayRequestHelp(["echo", "--", "-h"]).Should().BeFalse();
        PassiveHost.MayRequestHelp(["module", "list"]).Should().BeFalse();
        PassiveHost.Matches(["--help"]).Should().BeFalse(
            "help uses the passive command-surface path, not the data-only command path");
        PassiveHost.Matches(["module", "list", "--help"]).Should().BeFalse();
    }

    [Fact]
    public void DoesNotInterceptHelpVersionOrOtherSurfaces()
    {
        PassiveHost.Matches(["module", "list", "--help"]).Should().BeFalse(
            "help routes through the passive command-surface manual");
        PassiveHost.Matches(["module", "show", "accounts", "--version"]).Should().BeFalse();
        PassiveHost.Matches(["module", "schema", "--help"]).Should().BeFalse();
        PassiveHost.Matches(["module", "schema", "-h"]).Should().BeFalse();
        PassiveHost.Matches(["module", "schema", "--version"]).Should().BeFalse();
        PassiveHost.Matches(["module", "schema", "extra"]).Should().BeFalse();
        PassiveHost.Matches(["module", "verify"]).Should().BeFalse();
        PassiveHost.Matches(["completion", "complete", "rl "]).Should().BeFalse();
        PassiveHost.Matches(["status", "--help"]).Should().BeFalse();
        PassiveHost.Matches(["--", "module", "list"]).Should().BeFalse();
        PassiveHost.Matches([]).Should().BeFalse();
    }

    [Fact]
    public async Task ModuleSchemaPassivelyMatchesActiveOutputWithoutStoreOrCatalog()
    {
        using var layout = new Layout();
        string[] args = ["--json", "module", "schema"];

        var passive = await RunPassiveAsync(layout.Paths, args);
        passive.Exit.Should().Be(0, passive.Error);
        passive.Error.Should().BeEmpty();
        AssertNoProductState(layout);

        using (var document = JsonDocument.Parse(passive.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data");
            payload.GetProperty("manifestSchemaVersion").GetInt32()
                .Should().Be(ModuleManifest.CurrentSchemaVersion);
            payload.GetProperty("minimumManifestSchemaVersion").GetInt32()
                .Should().Be(ModuleManifest.MinimumSchemaVersion);
            payload.GetProperty("dialect").GetString().Should().Be(ModuleManifestSchema.Dialect);
            payload.GetProperty("path").GetString().Should().BeEmpty();
            payload.GetProperty("schema").GetString().Should().Be(ModuleManifestSchema.Text);
        }

        var active = await RunActiveAsync(layout.Paths, args);
        active.Exit.Should().Be(0, active.Error);
        passive.Output.Should().Be(active.Output);
        passive.Error.Should().Be(active.Error);
    }

    [Fact]
    public async Task ModuleGrantsPassivelyMatchesActiveOutputWithoutStoreOrCatalog()
    {
        using var layout = new Layout();
        var module = Path.Combine(layout.Root, "grant-module");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "module.json"), """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "external-sample",
              "version": "1.0.0",
              "assembly": "Re.Sample.ExternalModule.dll",
              "entry": "Re.Sample.ExternalModule.ExternalModule",
              "minHostApi": 5
            }
            """);
        File.WriteAllText(Path.Combine(module, "sandbox.grants.json"), """
            {
              "schemaVersion": 1,
              "roots": [{"name": "game", "role": "game", "access": "read"}]
            }
            """);

        string[] args = ["--json", "module", "grants", module];
        var passive = await RunPassiveAsync(layout.Paths, args);
        passive.Exit.Should().Be(0, passive.Error);
        passive.Error.Should().BeEmpty();
        AssertNoProductState(layout);

        using (var document = JsonDocument.Parse(passive.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data");
            payload.GetProperty("module").GetString().Should().Be("external-sample");
            payload.GetProperty("grantCount").GetInt32().Should().Be(1);
            payload.GetProperty("summary").EnumerateArray().Select(item => item.GetString())
                .Should().Equal(["root game read -> game"]);
        }

        var active = await RunActiveAsync(layout.Paths, args);
        active.Exit.Should().Be(0, active.Error);
        passive.Output.Should().Be(active.Output);
        passive.Error.Should().Be(active.Error);

        string[] schemaArgs = ["--json", "module", "grants", "--schema"];
        var passiveSchema = await RunPassiveAsync(layout.Paths, schemaArgs);
        passiveSchema.Exit.Should().Be(0, passiveSchema.Error);
        passiveSchema.Error.Should().BeEmpty();
        AssertNoProductState(layout);
        using (var document = JsonDocument.Parse(passiveSchema.Output.Trim()))
        {
            document.RootElement.GetProperty("data").GetProperty("schema").GetString()
                .Should().Be(ModuleSandboxGrantsSchema.Text);
        }
        var activeSchema = await RunActiveAsync(layout.Paths, schemaArgs);
        activeSchema.Exit.Should().Be(0, activeSchema.Error);
        passiveSchema.Output.Should().Be(activeSchema.Output);
        passiveSchema.Error.Should().Be(activeSchema.Error);
    }

    [Fact]
    public async Task ModuleSchemaPlainOutputMatchesActiveCommand()
    {
        using var layout = new Layout();
        string[] args = ["module", "schema"];

        var passive = await RunPassiveAsync(layout.Paths, args);
        passive.Exit.Should().Be(0, passive.Error);
        passive.Error.Should().BeEmpty();
        AssertNoProductState(layout);

        var active = await RunActiveAsync(layout.Paths, args);
        active.Exit.Should().Be(0, active.Error);
        passive.Output.Should().Be(active.Output);
        passive.Error.Should().Be(active.Error);
        passive.Output.Should().Contain("$schema");
    }

    [Fact]
    public async Task ModuleSchemaOutputWritesTheExactDocumentWithoutProductState()
    {
        using var layout = new Layout();
        var outputPath = Path.Combine(layout.Root, "schema-out", "module.schema.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        string[] args = ["--json", "module", "schema", "--output", outputPath];

        var passive = await RunPassiveAsync(layout.Paths, args);
        passive.Exit.Should().Be(0, passive.Error);
        passive.Error.Should().BeEmpty();
        File.ReadAllText(outputPath).Should().Be(ModuleManifestSchema.Text);
        using (var document = JsonDocument.Parse(passive.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data");
            payload.GetProperty("path").GetString().Should().Be(Path.GetFullPath(outputPath));
            payload.GetProperty("schema").GetString().Should().Be(ModuleManifestSchema.Text);
        }
        AssertNoProductState(layout);

        var active = await RunActiveAsync(layout.Paths, args);
        active.Exit.Should().Be(0, active.Error);
        passive.Output.Should().Be(active.Output);
        passive.Error.Should().Be(active.Error);
        File.ReadAllText(outputPath).Should().Be(ModuleManifestSchema.Text);
    }

    [Fact]
    public async Task ModuleSchemaUnwritableOutputReturnsAStructuredFailure()
    {
        using var layout = new Layout();
        var blocker = Path.Combine(layout.Root, "not-a-directory");
        File.WriteAllText(blocker, "occupied");
        var outputPath = Path.Combine(blocker, "module.schema.json");

        var result = await RunPassiveAsync(
            layout.Paths, "--json", "module", "schema", "--output", outputPath);

        result.Exit.Should().Be(1);
        result.Error.Should().NotContain("Unhandled exception");
        using var document = JsonDocument.Parse(result.Output.Trim());
        document.RootElement.GetProperty("status").GetString().Should().Be("Failure");
        document.RootElement.GetProperty("diagnostics").EnumerateArray()
            .Should().ContainSingle()
            .Which.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace();
        result.Error.Should().Contain("rl: error:");
        Directory.Exists(layout.Paths.Data).Should().BeFalse();
    }

    [Fact]
    public async Task CompletionShellScriptsPassivelyMatchActiveOutputWithoutProductState()
    {
        using var layout = new Layout();
        foreach (var shell in new[] { "bash", "zsh", "fish", "powershell" })
        {
            string[] args = ["completion", shell];
            var passive = await RunPassiveAsync(layout.Paths, args);
            passive.Exit.Should().Be(0, passive.Error);
            passive.Error.Should().BeEmpty();
            AssertNoProductState(layout);

            var active = await RunActiveAsync(layout.Paths, args);
            active.Exit.Should().Be(0, active.Error);
            passive.Output.Should().Be(
                active.Output, $"the {shell} script is rendered from the same program name");
            passive.Error.Should().Be(active.Error);
        }
    }

    [Fact]
    public async Task PassiveStatusWithoutSnapshotReportsUnknownWithoutStoreOrModuleLoading()
    {
        using var layout = new Layout();
        var moduleRoot = Path.Combine(layout.Root, "sentinel-modules");
        Directory.CreateDirectory(moduleRoot);
        File.WriteAllText(Path.Combine(moduleRoot, "module.json"), "{ not a valid manifest");
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        Environment.SetEnvironmentVariable("RL_MODULES", moduleRoot);
        try
        {
            var text = await RunPassiveAsync(layout.Paths, "status");
            text.Exit.Should().Be(0, text.Error);
            text.Error.Should().BeEmpty();
            text.Output.Should().Contain("unknown").And.Contain("No status snapshot");
            AssertNoProductState(layout);

            var json = await RunPassiveAsync(layout.Paths, "--json", "status");
            json.Exit.Should().Be(0, json.Error);
            json.Error.Should().BeEmpty();
            AssertNoProductState(layout);
            using var document = JsonDocument.Parse(json.Output.Trim());
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("games").GetArrayLength().Should().Be(0);
            data.GetProperty("status").GetString().Should().Be("unknown");
            data.GetProperty("reason").GetString().Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
        }
    }

    [Fact]
    public async Task PassiveStatusFreshSnapshotMatchesActiveOutputWithStatsAndStaysReadOnly()
    {
        using var layout = new Layout();
        var stats = new PlayStatsService(new InMemoryStore());
        await stats.BeginAsync(new PlaySessionStart("eco:forest", "Forest", SessionId: "forest-1"));
        await stats.FinishAsync("forest-1", new PlaySessionFinish(
            PlaySessionStates.Exited,
            Duration: TimeSpan.FromMinutes(90),
            Started: true,
            Successful: true));
        var registry = new GameStatusRegistry();
        registry.Add(new StaticGame(Status("eco:forest", "Forest")));
        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var publisher = new PlatformStatusReadModelPublisher(
            store,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            StaticReadModelStore.ScopeFor(layout.Paths),
            ReadModelValidationContext.Current(
                null, ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths)));

        string[] jsonArgs = ["--json", "status"];
        var activeJson = await RunActiveStatusAsync(registry, stats, publisher, jsonArgs);
        activeJson.Exit.Should().Be(0, activeJson.Error);
        var statusExpected = ReadModelCompatibilityContext.ForProfile(
            layout.Paths, ReadModelCompatibilityContext.CurrentCatalogGeneration(layout.Paths),
            requireCatalogGeneration: false);
        store.TryReadPlatformStatus(statusExpected, out var snapshot, out var readError).Should().BeTrue(readError);
        snapshot.Should().NotBeNull();
        var before = File.ReadAllBytes(store.PlatformStatusPath);

        var passiveJson = await RunPassiveAsync(layout.Paths, jsonArgs);
        passiveJson.Exit.Should().Be(0, passiveJson.Error);
        passiveJson.Error.Should().BeEmpty();
        passiveJson.Output.Should().Be(activeJson.Output);
        File.ReadAllBytes(store.PlatformStatusPath).Should().Equal(
            before, "a passive status query only reads the snapshot");
        File.Exists(layout.Paths.Store).Should().BeFalse();
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();

        using (var document = JsonDocument.Parse(passiveJson.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            var games = data.GetProperty("games").EnumerateArray().ToArray();
            games.Should().ContainSingle();
            games[0].GetProperty("id").GetString().Should().Be("eco:forest");
            games[0].GetProperty("next").GetString().Should().Be("ready");
            games[0].GetProperty("steps").EnumerateArray().Single()
                .GetProperty("done").GetBoolean().Should().BeTrue();
            games[0].GetProperty("stats").GetProperty("totalSeconds").GetInt64().Should().Be(5400);
        }

        string[] textArgs = ["status"];
        var activeText = await RunActiveStatusAsync(registry, stats, publisher, textArgs);
        activeText.Exit.Should().Be(0, activeText.Error);
        var passiveText = await RunPassiveAsync(layout.Paths, textArgs);
        passiveText.Exit.Should().Be(0, passiveText.Error);
        passiveText.Error.Should().BeEmpty();
        passiveText.Output.Should().Be(activeText.Output);
        passiveText.Output.Should().Contain("Forest").And.Contain("1h 30m");
    }

    [Fact]
    public async Task PassiveStatusStaleSnapshotShowsStaleAgeAndCachedGames()
    {
        using var layout = new Layout();
        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var now = DateTimeOffset.UtcNow;
        store.WritePlatformStatus(new PlatformStatusSnapshot(
            StaticReadModelStore.PlatformStatusSchemaVersion,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            StaticReadModelStore.ScopeFor(layout.Paths),
            now.AddMinutes(-10),
            now.AddMinutes(-5),
            ReadModelValidationContext.Current(
                null, ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths)),
            [new PlatformStatusGameSnapshot("eco:forest", "Forest", Status("eco:forest", "Forest"), null)],
            []));
        var before = File.ReadAllBytes(store.PlatformStatusPath);

        var text = await RunPassiveAsync(layout.Paths, "status");
        text.Exit.Should().Be(0, text.Error);
        text.Error.Should().BeEmpty();
        text.Output.Should().Contain("stale")
            .And.Contain("Status snapshot")
            .And.Contain("Forest")
            .And.MatchRegex(@"\d+m ago");
        File.ReadAllBytes(store.PlatformStatusPath).Should().Equal(before);
        File.Exists(layout.Paths.Store).Should().BeFalse();
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();

        var json = await RunPassiveAsync(layout.Paths, "--json", "status");
        json.Exit.Should().Be(0, json.Error);
        json.Error.Should().BeEmpty();
        using var document = JsonDocument.Parse(json.Output.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("status").GetString().Should().Be("stale");
        data.GetProperty("age").GetString().Should().NotBeNullOrWhiteSpace();
        data.GetProperty("observed").GetString().Should().NotBeNullOrWhiteSpace();
        data.GetProperty("games").EnumerateArray().Single()
            .GetProperty("id").GetString().Should().Be("eco:forest");
    }

    [Fact]
    public async Task PassiveStatusCorruptSnapshotReportsUnknownWithoutFallback()
    {
        using var layout = new Layout();
        var store = StaticReadModelStore.ForPaths(layout.Paths);
        Directory.CreateDirectory(store.Root);
        File.WriteAllText(store.PlatformStatusPath, "{ corrupt");

        var json = await RunPassiveAsync(layout.Paths, "--json", "status");
        json.Exit.Should().Be(0, json.Error);
        json.Error.Should().BeEmpty();
        using var document = JsonDocument.Parse(json.Output.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("games").GetArrayLength().Should().Be(0);
        data.GetProperty("status").GetString().Should().Be("unknown");
        data.GetProperty("reason").GetString().Should().Contain("corrupt");
        File.Exists(layout.Paths.Store).Should().BeFalse();
        var text = await RunPassiveAsync(layout.Paths, "status");
        text.Output.Should().Contain("unknown").And.Contain("corrupt");
    }

    [Fact]
    public async Task PassiveStatusNeverInvokesLiveProviderOrGameRegistryCallbacks()
    {
        using var layout = new Layout();
        var registry = new GameStatusRegistry();
        var provider = new CountingProvider();
        var game = new StaticGame(Status("eco:forest", "Forest"));
        registry.AddProvider(provider);
        registry.Add(game);
        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var publisher = new PlatformStatusReadModelPublisher(
            store,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            StaticReadModelStore.ScopeFor(layout.Paths),
            ReadModelValidationContext.Current(
                null, ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths)));

        var active = await RunActiveStatusAsync(registry, null, publisher, "--json", "status");
        active.Exit.Should().Be(0, active.Error);
        provider.Calls.Should().Be(1);
        game.InspectCalls.Should().Be(1);

        var passive = await RunPassiveAsync(layout.Paths, "--json", "status");
        passive.Exit.Should().Be(0, passive.Error);
        provider.Calls.Should().Be(1, "passive status must not query a live provider");
        game.InspectCalls.Should().Be(1, "passive status must not inspect a live game");

        var statusExpected = ReadModelCompatibilityContext.ForProfile(
            layout.Paths, ReadModelCompatibilityContext.CurrentCatalogGeneration(layout.Paths),
            requireCatalogGeneration: false);
        store.TryReadPlatformStatus(statusExpected, out var snapshot, out _).Should().BeTrue();
        store.WritePlatformStatus(snapshot! with
        {
            ObservedAt = DateTimeOffset.UtcNow.AddMinutes(-20),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-10),
        });
        var stale = await RunPassiveAsync(layout.Paths, "status");
        stale.Exit.Should().Be(0, stale.Error);
        stale.Output.Should().Contain("stale");
        provider.Calls.Should().Be(1);
        game.InspectCalls.Should().Be(1);
    }

    [Fact]
    public async Task PassiveModuleListReadsCatalogSnapshotWithoutScanningModuleRoots()
    {
        using var layout = new Layout();
        var moduleRoot = Path.Combine(layout.Root, "modules");
        Directory.CreateDirectory(moduleRoot);
        File.WriteAllText(Path.Combine(moduleRoot, "module.json"), "{ not a valid manifest");
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        Environment.SetEnvironmentVariable("RL_MODULES", moduleRoot);
        try
        {
            var catalogRoot = Path.Combine(layout.Paths.Data, "catalog");
            var descriptor = new ModuleDescriptor(
                ModuleDescriptor.CurrentSchemaVersion,
                "snapshot-module",
                "1.2.3",
                "extension",
                "registry",
                "in-process",
                "Snapshot.dll",
                "Snapshot.Entry",
                4,
                ["filesystem:read"],
                ["snapshot-setting"],
                ["linux"],
                ["capability:snapshot"],
                [],
                [],
                []);
            var now = DateTimeOffset.UtcNow;
            var catalog = new ModuleCatalogStore(catalogRoot)
                .Publish([descriptor], now, "gen-1");
            var snapshot = new ModuleInventorySnapshot(
                ModuleInventorySnapshot.CurrentSchemaVersion,
                "test-inventory",
                "user",
                now,
                ReadModelValidationContext.Current(
                    catalog.Generation, ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths)),
                layout.Paths.UserModules,
                [],
                [
                    new ModuleInventoryModule(
                        descriptor.Id,
                        descriptor.Version,
                        descriptor.Entry,
                        descriptor.Assembly,
                        Path.Combine(moduleRoot, "snapshot-module"),
                        descriptor.Kind,
                        descriptor.Distribution,
                        descriptor.Execution,
                        moduleRoot,
                        "user",
                        false,
                        "digest-only",
                        descriptor.Permissions,
                        descriptor.Settings,
                        descriptor.Capabilities,
                        descriptor.Games),
                ],
                new ModuleInventoryAudit(
                    true,
                    [],
                    ["passive trust note"],
                    "not-configured",
                    "absent",
                    Path.Combine(moduleRoot, ".trust", "modules.json"),
                    0),
                "passive warning");
            var store = ModuleInventoryReadModelStore.ForPaths(layout.Paths);
            store.Write(snapshot);

            var json = await RunPassiveAsync(layout.Paths, "--json", "module", "list");
            json.Exit.Should().Be(0, json.Error);
            json.Error.Should().BeEmpty();
            File.Exists(layout.Paths.Store).Should().BeFalse();
            Directory.Exists(layout.Paths.Cache).Should().BeFalse();
            using (var document = JsonDocument.Parse(json.Output.Trim()))
            {
                var data = document.RootElement.GetProperty("data");
                var modules = data.GetProperty("modules").EnumerateArray().ToArray();
                modules.Should().ContainSingle();
                modules[0].GetProperty("id").GetString().Should().Be("snapshot-module");
                modules[0].GetProperty("root").GetString().Should().Be(moduleRoot);
            }

            var healthJson = await RunPassiveAsync(
                layout.Paths, "--json", "module", "list", "--health");
            healthJson.Exit.Should().Be(0, healthJson.Error);
            using (var healthDocument = JsonDocument.Parse(healthJson.Output.Trim()))
            {
                var data = healthDocument.RootElement.GetProperty("data");
                data.GetProperty("health").GetArrayLength().Should().Be(0);
                data.GetProperty("conflicts").GetArrayLength().Should().Be(0);
                data.GetProperty("healthUnavailable").GetString()
                    .Should().Contain("passive snapshot");
            }

            var auditJson = await RunPassiveAsync(layout.Paths, "--json", "module", "audit");
            auditJson.Exit.Should().Be(0, auditJson.Error);
            using (var auditDocument = JsonDocument.Parse(auditJson.Output.Trim()))
            {
                var data = auditDocument.RootElement.GetProperty("data");
                data.GetProperty("notes").EnumerateArray().Select(item => item.GetString())
                    .Should().Contain("passive trust note");
                data.GetProperty("warnings").EnumerateArray().Select(item => item.GetString())
                    .Should().Contain("passive warning");
            }

            store.Write(snapshot with
            {
                ValidationContext = snapshot.ValidationContext with
                {
                    CatalogGeneration = "other-generation",
                },
            });
            var stale = await RunPassiveAsync(layout.Paths, "module", "list");
            stale.Exit.Should().NotBe(0);
            stale.Output.Should().Contain("catalog generation");
            stale.Error.Should().NotContain("not a valid manifest");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
        }
    }

    [Fact]
    public async Task PassiveModuleInventoryStaleRevisionFallsThroughToActiveComposition()
    {
        using var layout = new Layout();
        var now = DateTimeOffset.UtcNow;
        var catalog = new ModuleCatalogStore(Path.Combine(layout.Paths.Data, "catalog"))
            .Publish([], now, "gen-1");
        var store = ModuleInventoryReadModelStore.ForPaths(layout.Paths);
        store.Write(InventorySnapshot(layout.Paths, catalog.Generation));
        ProductCatalogRevision.Bump(layout.Paths).Should().BeTrue();

        var stale = await PassiveHost.TryRunAsync(
            ["--no-color", "module", "list"], layout.Paths, Version);

        stale.Should().BeNull(
            "a same-generation module mutation makes the passive inventory stale and the next "
            + "read must republish through the active composition");
        var usage = await PassiveHost.TryRunAsync(
            ["--no-color", "module", "show"], layout.Paths, Version);
        usage.Should().Be(2, "a usage error stays on the passive path without loading modules");
    }

    [Fact]
    public void CatalogInvalidationDropsInventoryWhenRevisionMarkerCannotBeWritten()
    {
        using var layout = new Layout();
        var now = DateTimeOffset.UtcNow;
        var catalog = new ModuleCatalogStore(Path.Combine(layout.Paths.Data, "catalog"))
            .Publish([], now, "gen-1");
        var store = ModuleInventoryReadModelStore.ForPaths(layout.Paths);
        store.Write(InventorySnapshot(layout.Paths, catalog.Generation));
        Directory.CreateDirectory(Path.GetDirectoryName(layout.Paths.Cache)!);
        File.WriteAllText(layout.Paths.Cache, "not a directory");

        ModuleManagementOperations.InvalidateCatalogReadModels(layout.Paths);

        File.Exists(store.SnapshotPath).Should().BeFalse(
            "when the revision marker cannot be written the stale inventory is dropped so the "
            + "next passive read still republishes through active composition");
    }

    [Fact]
    public void InventoryRejectsMismatchedCompatibilityAndBundleRequiresFreshProfile()
    {
        var now = DateTimeOffset.UtcNow;
        using var profile = new Layout();
        var catalog = new ModuleCatalogStore(Path.Combine(profile.Paths.Data, "catalog"))
            .Publish([], now, "gen-1");
        var store = ModuleInventoryReadModelStore.ForPaths(profile.Paths);
        var snapshot = InventorySnapshot(profile.Paths, catalog.Generation);
        var expected = ReadModelCompatibilityContext.ForProfile(
            profile.Paths, catalogGeneration: null, requireCatalogGeneration: false);
        store.Write(snapshot);

        store.TryRead(expected, out _, out _).Should().BeTrue();
        store.TryRead(expected with { Scope = "profile:/other" }, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("scope");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ProductVersion = "other" },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("product version");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ModuleContractVersion = "999" },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("module contract version");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { TrustMode = "Pinned" },
        });
        store.TryRead(expected with { TrustMode = "Permissive" }, out _, out error)
            .Should().BeFalse();
        error.Should().Contain("trust mode");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with
            {
                CatalogGeneration = "other-generation",
            },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("catalog generation");

        var inventoryExpected = ReadModelCompatibilityContext.ForModuleInventory(profile.Paths)
            with
            {
                CatalogRevision = "revision-2",
                RequireCatalogRevision = true,
            };
        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with
            {
                CatalogRevision = "revision-1",
            },
        });
        store.TryRead(inventoryExpected, out _, out error).Should().BeFalse();
        error.Should().Contain("catalog revision");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with
            {
                CatalogRevision = null,
            },
        });
        store.TryRead(inventoryExpected, out _, out error).Should().BeFalse();
        error.Should().Contain("catalog revision");
        store.TryRead(
                inventoryExpected with
                {
                    CatalogRevision = null,
                    RequireCatalogRevision = false,
                },
                out _,
                out _)
            .Should().BeTrue("a reader that does not bind revision still reads the generation");

        using var release = new Layout();
        var bundleCatalog = new ModuleCatalogStore(Path.Combine(release.Root, "catalog"))
            .Publish([], now, "bundle-gen");
        var bundleSnapshot = InventorySnapshot(profile.Paths, bundleCatalog.Generation);
        var bundleStore = ModuleInventoryReadModelStore.ForBundle(release.Root);
        bundleStore.Write(bundleSnapshot);

        using var fresh = new Layout();
        var bundleExpected = ReadModelCompatibilityContext.ForBundle(
            fresh.Paths,
            ReadModelCompatibilityContext.BundleCatalogGeneration(release.Root));
        bundleStore.TryReadForBundle(fresh.Paths, bundleExpected, out var rebased, out var bundleError)
            .Should().BeTrue(bundleError);
        rebased!.Root.Should().Be(fresh.Paths.UserModules);

        var profileBundleExpected = ReadModelCompatibilityContext.ForBundle(
            profile.Paths,
            ReadModelCompatibilityContext.BundleCatalogGeneration(release.Root));
        bundleStore.TryReadForBundle(
            profile.Paths, profileBundleExpected, out var refused, out var refusedError)
            .Should().BeFalse();
        refused.Should().BeNull();
        refusedError.Should().Contain("catalog state");
    }

    private static ModuleInventorySnapshot InventorySnapshot(
        ProductPaths paths,
        string catalogGeneration,
        string? trustMode = null) =>
        new(
            ModuleInventorySnapshot.CurrentSchemaVersion,
            "test-inventory",
            "user",
            DateTimeOffset.UtcNow,
            ReadModelValidationContext.Current(
                catalogGeneration,
                trustMode ?? ReadModelCompatibilityContext.CurrentTrustMode(paths)),
            paths.UserModules,
            [],
            [],
            new ModuleInventoryAudit(
                true,
                [],
                [],
                "not-configured",
                "absent",
                Path.Combine(paths.UserModules, ".trust", "modules.json"),
                0),
            "test warning");

    private static Task<Captured> RunPassiveAsync(ProductPaths paths, params string[] args) =>
        CaptureAsync(() => PassiveHost.RunAsync(args, paths, Version));

    private static Task<Captured> RunActiveStatusAsync(
        IGameStatusRegistry registry,
        IPlayStats? stats,
        PlatformStatusReadModelPublisher? publisher,
        params string[] args) =>
        CaptureAsync(async () =>
        {
            var host = SurfaceFixture.NewHost();
            host.AddPlugin(
                PlatformStatusPlugin.Id,
                new PlatformStatusPlugin(registry, stats, publisher),
                TrustLevel.Signed);
            await host.BuildAsync();
            var app = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl",
                Version = Version,
                Parser = CliArguments.ApplicationParser,
            });
            return await app.RunAsync(args);
        });

    private static GameStatus Status(string id, string displayName) =>
        new(id, displayName, true, "all set", [new ReadinessStep("Setup", true, null)]);

    private static Task<Captured> RunActiveAsync(ProductPaths paths, params string[] args) =>
        CaptureAsync(async () =>
        {
            var host = SurfaceFixture.NewHost();
            host.AddPlugin(
                ModuleManagementPlugin.Id,
                new ModuleManagementPlugin(
                    new ModuleDeployment(paths.UserModules, ModuleTrustPolicy.Permissive),
                    new ModuleServices()),
                TrustLevel.Trusted);
            await host.BuildAsync();
            var app = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl",
                Version = Version,
                Parser = CliArguments.ApplicationParser,
            });
            return await app.RunAsync(args);
        });

    private static async Task<Captured> CaptureAsync(Func<Task<int>> run)
    {
        var previousOut = Console.Out;
        var previousError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exit = await run();
            return new Captured(exit, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    private static void AssertNoProductState(Layout layout)
    {
        File.Exists(layout.Paths.Store).Should().BeFalse(
            "the passive path must not create product.db");
        Directory.Exists(layout.Paths.Data).Should().BeFalse(
            "the passive path must not create the data or catalog store");
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();
    }

    private sealed record Captured(int Exit, string Output, string Error);

    private sealed class StaticGame(GameStatus status) : IGameStatus
    {
        public int InspectCalls { get; private set; }

        public string Id => status.Id;

        public string DisplayName => status.DisplayName;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default)
        {
            InspectCalls++;
            return Task.FromResult(status);
        }
    }

    private sealed class CountingProvider : IGameStatusProvider
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IGameStatus>>([]);
        }
    }

    private sealed class Layout : IDisposable
    {
        internal Layout()
        {
            Root = Directory.CreateTempSubdirectory("rook-passive-").FullName;
            Paths = new ProductPaths(
                Path.Combine(Root, "data"),
                Path.Combine(Root, "config"),
                Path.Combine(Root, "cache"),
                Path.Combine(Root, "run"));
        }

        internal string Root { get; }

        internal ProductPaths Paths { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
