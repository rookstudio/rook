using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Play;
using Re.Cli;
using Re.Cli.App;
using Re.Modules;
using Re.Modules.Management;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Testing;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class PassiveCliReadTests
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
            PassiveCliRead.CanReadWithoutStore(paths).Should().BeTrue(
                "a fresh profile has no product store to consult");

            Directory.CreateDirectory(Path.GetDirectoryName(paths.Store)!);
            File.WriteAllText(paths.Store, "existing");
            PassiveCliRead.CanReadWithoutStore(paths).Should().BeFalse(
                "an existing store without a read model uses the active fallback once");
            ProductSettingsReadModel.HasReadableModel(paths).Should().BeFalse();

            ProductSettingsReadModel.WriteTrustMode(paths, "pinned");
            ProductSettingsReadModel.TryReadTrustMode(paths, out var mode).Should().BeTrue();
            mode.Should().Be("pinned");
            PassiveCliRead.CanReadWithoutStore(paths).Should().BeTrue();

            ProductSettingsReadModel.WriteTrustMode(paths, null);
            ProductSettingsReadModel.TryReadTrustMode(paths, out mode).Should().BeTrue();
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
        PassiveCliRead.Matches(["module", "list"]).Should().BeTrue();
        PassiveCliRead.Matches(["--json", "module", "list", "--details"]).Should().BeTrue();
        PassiveCliRead.Matches(["--no-color", "module", "show", "accounts"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "audit"]).Should().BeTrue();
        PassiveCliRead.Matches(["--json", "cache", "status"]).Should().BeTrue();
        PassiveCliRead.MatchesCacheStatus(["--json", "cache", "status"]).Should().BeTrue();
        PassiveCliRead.MatchesCacheStatus(["cache", "refresh"]).Should().BeFalse();
    }

    [Fact]
    public void MatchesStatusWithGlobalAndLocalSwitchesButNotHelpOrPositionals()
    {
        PassiveCliRead.Matches(["status"]).Should().BeTrue();
        PassiveCliRead.Matches(["--json", "status"]).Should().BeTrue();
        PassiveCliRead.Matches(["--no-color", "status", "--json"]).Should().BeTrue();
        PassiveCliRead.MatchesStatus(["--json", "status"]).Should().BeTrue();
        PassiveCliRead.MatchesStatus(["status", "--help"]).Should().BeFalse(
            "help routes through the passive command-surface manual");
        PassiveCliRead.MatchesStatus(["status", "-h"]).Should().BeFalse();
        PassiveCliRead.MatchesStatus(["status", "--version"]).Should().BeFalse();
        PassiveCliRead.Matches(["status", "--help"]).Should().BeFalse();
        PassiveCliRead.Matches(["status", "extra"]).Should().BeFalse();
        PassiveCliRead.Matches(["--", "status"]).Should().BeFalse();
        PassiveCliRead.MatchesStatus(["cache", "status"]).Should().BeFalse();
        PassiveCliRead.MatchesStatus([]).Should().BeFalse();
        PassiveCliRead.Matches(["status", "--refresh"]).Should().BeFalse(
            "an explicit live refresh must compose the active path");
        PassiveCliRead.MatchesStatus(["status", "--refresh"]).Should().BeFalse();
        PassiveCliRead.IsStatusRefresh(["--json", "status", "--refresh"]).Should().BeTrue();
        PassiveCliRead.IsStatusRefresh(["status", "--refresh", "extra"]).Should().BeFalse();
        PassiveCliRead.IsStatusRefresh(["status", "--help", "--refresh"]).Should().BeFalse();
        PassiveCliRead.StripStatusRefresh(["--json", "status", "--refresh"])
            .Should().Equal("--json", "status");
        PassiveCliRead.StripStatusRefresh(["status"]).Should().Equal("status");
    }

    [Fact]
    public void MatchesModuleSchemaIncludingOutputOption()
    {
        PassiveCliRead.Matches(["module", "schema"]).Should().BeTrue();
        PassiveCliRead.Matches(["--json", "module", "schema"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "schema", "--output", "module.schema.json"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "schema", "--output=module.schema.json"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "schema", "--output", "out/schema.json", "--json"])
            .Should().BeTrue();
        PassiveCliRead.MatchesModuleSchema(["--no-color", "module", "schema", "--output", "schema.json"])
            .Should().BeTrue();
        PassiveCliRead.MatchesModuleSchema(["module", "show", "accounts"]).Should().BeFalse();
        PassiveCliRead.MatchesModuleSchema(["cache", "status"]).Should().BeFalse();
    }

    [Fact]
    public void MatchesCompletionShellScriptsButNotCompletionComplete()
    {
        foreach (var shell in new[] { "bash", "zsh", "fish", "powershell" })
        {
            PassiveCliRead.Matches(["completion", shell]).Should().BeTrue();
            PassiveCliRead.Matches(["--json", "completion", shell]).Should().BeTrue();
            PassiveCliRead.MatchesCompletionScript(
                ["completion", shell, "--frontend", "rl-complete", "--cache", "/tmp/completion.json"])
                .Should().BeTrue();
            PassiveCliRead.Matches(["completion", shell, "--help"]).Should().BeFalse();
            PassiveCliRead.Matches(["completion", shell, "-h"]).Should().BeFalse();
            PassiveCliRead.Matches(["completion", shell, "--version"]).Should().BeFalse();
        }

        PassiveCliRead.Matches(["completion", "complete", "rl "]).Should().BeFalse();
        PassiveCliRead.Matches(["completion"]).Should().BeFalse();
        PassiveCliRead.MatchesCompletionScript(["cache", "status"]).Should().BeFalse();
    }

    [Fact]
    public void MayRequestHelpDetectsOnlyHelpSpellingsBeforeTheTerminator()
    {
        PassiveCliRead.MayRequestHelp(["--help"]).Should().BeTrue();
        PassiveCliRead.MayRequestHelp(["-h"]).Should().BeTrue();
        PassiveCliRead.MayRequestHelp(["--no-color", "module", "list", "--help"]).Should().BeTrue();
        PassiveCliRead.MayRequestHelp(["echo", "--", "--help"]).Should().BeFalse();
        PassiveCliRead.MayRequestHelp(["echo", "--", "-h"]).Should().BeFalse();
        PassiveCliRead.MayRequestHelp(["module", "list"]).Should().BeFalse();
        PassiveCliRead.Matches(["--help"]).Should().BeFalse(
            "help uses the passive command-surface path, not the data-only command path");
        PassiveCliRead.Matches(["module", "list", "--help"]).Should().BeFalse();
    }

    [Fact]
    public void DoesNotInterceptHelpVersionOrOtherSurfaces()
    {
        PassiveCliRead.Matches(["module", "list", "--help"]).Should().BeFalse(
            "help routes through the passive command-surface manual");
        PassiveCliRead.Matches(["module", "show", "accounts", "--version"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "--help"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "-h"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "--version"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "extra"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "verify"]).Should().BeFalse();
        PassiveCliRead.Matches(["completion", "complete", "rl "]).Should().BeFalse();
        PassiveCliRead.Matches(["status", "--help"]).Should().BeFalse();
        PassiveCliRead.Matches(["--", "module", "list"]).Should().BeFalse();
        PassiveCliRead.Matches([]).Should().BeFalse();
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
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("payloadType").GetString().Should().Be(nameof(ModuleSchemaView));
            var payload = data.GetProperty("payload");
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
            var payload = document.RootElement.GetProperty("data").GetProperty("payload");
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
            data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
            data.GetProperty("payloadType").GetString().Should().Be(nameof(LauncherGameList));
            data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
            data.GetProperty("payload").GetProperty("games").GetArrayLength().Should().Be(0);
            var fields = data.GetProperty("fields").EnumerateArray()
                .Select(field => (
                    field.GetProperty("label").GetString(),
                    field.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Status", "unknown"));
            fields.Should().Contain(field => field.Item1 == "Reason"
                && field.Item2!.Contains("No status snapshot", StringComparison.Ordinal));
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
        var store = PlatformStatusReadModelStore.ForPaths(layout.Paths);
        var publisher = new PlatformStatusReadModelPublisher(
            store,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            PlatformStatusReadModelStore.ScopeFor(layout.Paths),
            new PlatformStatusValidationContext(
                Version, ModuleContract.Version.ToString(), null, "Permissive"));

        string[] jsonArgs = ["--json", "status"];
        var activeJson = await RunActiveStatusAsync(registry, stats, publisher, jsonArgs);
        activeJson.Exit.Should().Be(0, activeJson.Error);
        store.TryRead(out var snapshot, out var readError).Should().BeTrue(readError);
        snapshot.Should().NotBeNull();
        var before = File.ReadAllBytes(store.SnapshotPath);

        var passiveJson = await RunPassiveAsync(layout.Paths, jsonArgs);
        passiveJson.Exit.Should().Be(0, passiveJson.Error);
        passiveJson.Error.Should().BeEmpty();
        passiveJson.Output.Should().Be(activeJson.Output);
        File.ReadAllBytes(store.SnapshotPath).Should().Equal(
            before, "a passive status query only reads the snapshot");
        File.Exists(layout.Paths.Store).Should().BeFalse();
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();

        using (var document = JsonDocument.Parse(passiveJson.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
            data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
            var games = data.GetProperty("payload").GetProperty("games").EnumerateArray().ToArray();
            games.Should().ContainSingle();
            games[0].GetProperty("id").GetString().Should().Be("eco:forest");
            games[0].GetProperty("next").GetString().Should().Be("ready");
            games[0].GetProperty("steps").EnumerateArray().Single()
                .GetProperty("done").GetBoolean().Should().BeTrue();
            games[0].GetProperty("stats").GetProperty("totalSeconds").GetInt64().Should().Be(5400);
            var fields = data.GetProperty("fields").EnumerateArray()
                .Select(field => (
                    field.GetProperty("label").GetString(),
                    field.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Ecosystem", "Forest"));
            fields.Should().Contain(("Ready", "ready"));
            fields.Should().Contain(("Summary", "all set"));
            fields.Should().Contain(("Next", "ready"));
            fields.Should().Contain(("Playtime", "1h 30m"));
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
        var store = PlatformStatusReadModelStore.ForPaths(layout.Paths);
        var now = DateTimeOffset.UtcNow;
        store.Write(new PlatformStatusSnapshot(
            PlatformStatusReadModelStore.CurrentSchemaVersion,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            PlatformStatusReadModelStore.ScopeFor(layout.Paths),
            now.AddMinutes(-10),
            now.AddMinutes(-5),
            new PlatformStatusValidationContext(
                Version, ModuleContract.Version.ToString(), null, "Permissive"),
            [new PlatformStatusGameSnapshot("eco:forest", "Forest", Status("eco:forest", "Forest"), null)],
            []));
        var before = File.ReadAllBytes(store.SnapshotPath);

        var text = await RunPassiveAsync(layout.Paths, "status");
        text.Exit.Should().Be(0, text.Error);
        text.Error.Should().BeEmpty();
        text.Output.Should().Contain("stale")
            .And.Contain("Status snapshot")
            .And.Contain("Forest")
            .And.MatchRegex(@"\d+m ago");
        File.ReadAllBytes(store.SnapshotPath).Should().Equal(before);
        File.Exists(layout.Paths.Store).Should().BeFalse();
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();

        var json = await RunPassiveAsync(layout.Paths, "--json", "status");
        json.Exit.Should().Be(0, json.Error);
        json.Error.Should().BeEmpty();
        using var document = JsonDocument.Parse(json.Output.Trim());
        var data = document.RootElement.GetProperty("data");
        var fields = data.GetProperty("fields").EnumerateArray()
            .Select(field => (
                field.GetProperty("label").GetString(),
                field.GetProperty("value").GetString()))
            .ToArray();
        fields.Should().Contain(("Status", "stale"));
        fields.Should().Contain(field => field.Item1 == "Age"
            && field.Item2!.EndsWith("ago", StringComparison.Ordinal));
        data.GetProperty("payload").GetProperty("games").EnumerateArray().Single()
            .GetProperty("id").GetString().Should().Be("eco:forest");
    }

    [Fact]
    public async Task PassiveStatusCorruptSnapshotReportsUnknownWithoutFallback()
    {
        using var layout = new Layout();
        var store = PlatformStatusReadModelStore.ForPaths(layout.Paths);
        Directory.CreateDirectory(store.Root);
        File.WriteAllText(store.SnapshotPath, "{ corrupt");

        var json = await RunPassiveAsync(layout.Paths, "--json", "status");
        json.Exit.Should().Be(0, json.Error);
        json.Error.Should().BeEmpty();
        using var document = JsonDocument.Parse(json.Output.Trim());
        var data = document.RootElement.GetProperty("data");
        var fields = data.GetProperty("fields").EnumerateArray()
            .Select(field => (
                field.GetProperty("label").GetString(),
                field.GetProperty("value").GetString()))
            .ToArray();
        fields.Should().Contain(("Status", "unknown"));
        fields.Should().Contain(field => field.Item1 == "Reason"
            && field.Item2!.Contains("corrupt", StringComparison.Ordinal));
        data.GetProperty("payload").GetProperty("games").GetArrayLength().Should().Be(0);
        File.Exists(layout.Paths.Store).Should().BeFalse();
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
        var store = PlatformStatusReadModelStore.ForPaths(layout.Paths);
        var publisher = new PlatformStatusReadModelPublisher(
            store,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            PlatformStatusReadModelStore.ScopeFor(layout.Paths),
            new PlatformStatusValidationContext(
                Version, ModuleContract.Version.ToString(), null, "Permissive"));

        var active = await RunActiveStatusAsync(registry, null, publisher, "--json", "status");
        active.Exit.Should().Be(0, active.Error);
        provider.Calls.Should().Be(1);
        game.InspectCalls.Should().Be(1);

        var passive = await RunPassiveAsync(layout.Paths, "--json", "status");
        passive.Exit.Should().Be(0, passive.Error);
        provider.Calls.Should().Be(1, "passive status must not query a live provider");
        game.InspectCalls.Should().Be(1, "passive status must not inspect a live game");

        store.TryRead(out var snapshot, out _).Should().BeTrue();
        store.Write(snapshot! with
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
                catalog.Generation,
                "permissive",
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
                    [],
                    "not-configured",
                    "absent",
                    Path.Combine(moduleRoot, ".trust", "modules.json"),
                    0),
                "test warning");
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
                data.GetProperty("payloadType").GetString().Should().Be(nameof(ModuleListView));
                var modules = data.GetProperty("payload").GetProperty("modules")
                    .EnumerateArray().ToArray();
                modules.Should().ContainSingle();
                modules[0].GetProperty("id").GetString().Should().Be("snapshot-module");
                modules[0].GetProperty("root").GetString().Should().Be(moduleRoot);
            }

            store.Write(snapshot with { CatalogGeneration = "other-generation" });
            var stale = await RunPassiveAsync(layout.Paths, "module", "list");
            stale.Exit.Should().NotBe(0);
            stale.Output.Should().Contain("stale for the current catalog generation");
            stale.Error.Should().NotContain("not a valid manifest");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
        }
    }

    private static Task<Captured> RunPassiveAsync(ProductPaths paths, params string[] args) =>
        CaptureAsync(() => PassiveCliRead.RunAsync(args, paths, Version));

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
