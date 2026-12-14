using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Play;
using Re.Cli.Commands;
using Re.Host;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The platform-wide first-run surface: it aggregates the game statuses modules contribute
/// and names the next command, without the core naming a game.</summary>
public sealed class PlatformStatusCommandTests
{
    [Fact]
    public async Task Status_WithNoGames_ReportsNoGameModulesInstalled()
    {
        var harness = await BuildAsync([]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("no game modules installed")
            .And.Contain("rl module install <package>")
            .And.Contain("rl module registry list")
            .And.NotContain("with 'rl module install");
    }

    [Fact]
    public async Task Status_AggregatesReadyAndUnreadyGames()
    {
        var harness = await BuildAsync(
        [
            Game(
                "eco:forest",
                "Forest",
                ready: true,
                "all set",
                new ReadinessStep("Account", true, "rl account login"),
                new ReadinessStep("Java", true, "rl java install")),
            Game(
                "eco:ocean",
                "Ocean",
                ready: false,
                "account still missing",
                new ReadinessStep("Files", true, null),
                new ReadinessStep("Account", false, "rl account login")),
        ]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Forest")
            .And.Contain("Ocean").And.Contain("1/2 steps complete")
            .And.Contain("all set")
            .And.Contain("account still missing")
            .And.Contain("rl account login")
            .And.Contain("rl java install");
        run.Written.Should().Contain("Needs attention (1)").And.Contain("Ready (1)");
        run.Written.IndexOf("Ocean", StringComparison.Ordinal).Should()
            .BeLessThan(run.Written.IndexOf("Forest", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Status_KeepsExternalPrerequisitesAndCommandsReadable()
    {
        const string command = "rl ocean configure --game-dir <path>";
        var harness = await BuildAsync([
            new FakeGameStatus(Status("eco:forest", "Forest", false,
                "Store client missing. Store client was not found; searched 1 root(s): /example/path") with
            {
                InstallState = LauncherGameInstallState.Unavailable,
                Next = "Install the store client, then run: rl forest status",
            }),
            new FakeGameStatus(Status("eco:ocean", "Ocean", false, "Point to the local install") with { Next = command }),
        ]);
        var run = await harness.RunAsync(["status"]);
        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Install the store client, then run: rl forest status")
            .And.Contain(command).And.NotContain("/example/path");
        var json = await harness.RunAsync(["--json", "status"]);
        json.Written.Should().Contain("/example/path");
    }

    [Fact]
    public async Task Status_JsonCarriesTheFourColumnsPerGame()
    {
        var harness = await BuildAsync(
        [
            Game(
                "eco:forest",
                "Forest",
                ready: true,
                "all set",
                new ReadinessStep("Account", true, "rl account login")),
            Game(
                "eco:ocean",
                "Ocean",
                ready: false,
                "account still missing",
                new ReadinessStep("Account", false, "rl account login")),
        ]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
        var payload = data.GetProperty("payload");
        var games = payload.GetProperty("games").EnumerateArray().ToArray();
        games.Select(game => game.GetProperty("id").GetString()).Should()
            .Equal("eco:forest", "eco:ocean");
        games[1].GetProperty("next").GetString().Should().Be("rl account login");
        games[1].GetProperty("steps").EnumerateArray().Single()
            .GetProperty("done").GetBoolean().Should().BeFalse();
        var fields = data.GetProperty("fields").EnumerateArray()
            .Select(field => (field.GetProperty("label").GetString(), field.GetProperty("value").GetString()))
            .ToArray();

        fields.Should().Equal(
            ("Ecosystem", "Forest"),
            ("Ready", "ready"),
            ("Summary", "all set"),
            ("Next", "rl account login"),
            ("Ecosystem", "Ocean"),
            ("Ready", "not ready"),
            ("Summary", "account still missing"),
            ("Next", "rl account login"));
    }

    [Fact]
    public async Task Status_AddsPlayTimeFromTheSharedLedger()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        await stats.BeginAsync(new PlaySessionStart(
            "eco:forest", "Forest", SessionId: "forest-1"));
        await stats.FinishAsync("forest-1", new PlaySessionFinish(
            PlaySessionStates.Exited,
            Duration: TimeSpan.FromMinutes(90),
            Started: true,
            Successful: true));
        var harness = await BuildAsync(
            [Game("eco:forest", "Forest", true, "all set")],
            stats);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("games")[0];
        game.GetProperty("stats").GetProperty("totalSeconds").GetInt64().Should().Be(5400);
        game.GetProperty("stats").GetProperty("lastPlayedAt").GetString().Should().NotBeNull();

        var text = await harness.RunAsync(["status"]);
        text.Written.Should().Contain("1h 30m").And.NotContain("Playtime");
    }

    [Fact]
    public async Task Status_CarriesAGamesLocalImage()
    {
        var image = new ImageRef(ImageRole.Emblem, "/tmp/game.png");
        var harness = await BuildAsync([new FakeGameStatus("eco:alone", "Alone", image)]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games")[0];
        game.GetProperty("image").GetProperty("source").GetString().Should().Be("/tmp/game.png");
        game.GetProperty("image").GetProperty("role").GetString().Should().Be("Emblem");
    }

    [Fact]
    public async Task Status_ReadsTheLiveRegistryOnEveryRun()
    {
        var registry = new GameStatusRegistry();
        registry.Add(Game("eco:forest", "Forest", ready: true, "all set"));
        var harness = await BuildAsync(registry);

        var first = await harness.RunAsync(["--json", "status"]);

        first.Exit.Should().Be(0);
        using (var document = JsonDocument.Parse(first.Written.Trim()))
        {
            document.RootElement.GetProperty("data").GetProperty("payload")
                .GetProperty("games").EnumerateArray()
                .Select(game => game.GetProperty("id").GetString()).Should()
                .Equal("eco:forest");
        }

        // The plugin graph was built once; a status registered afterwards must still appear.
        registry.Add(Game("eco:ocean", "Ocean", ready: false, "account still missing"));

        var second = await harness.RunAsync(["--json", "status"]);

        second.Exit.Should().Be(0);
        using var updated = JsonDocument.Parse(second.Written.Trim());
        updated.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("games").EnumerateArray()
            .Select(game => game.GetProperty("id").GetString()).Should()
            .Equal("eco:forest", "eco:ocean");
    }

    [Fact]
    public async Task Status_ProjectsInstancesInstallStateAndCapabilities()
    {
        var status = new GameStatus("eco:forest", "Forest", false, "needs setup", [])
        {
            Instances =
            [
                new LauncherInstanceView(
                    "inst:one", "Survival", "eco:forest", "1.21",
                    Selected: true, Installed: true, PendingInstall: false, AccountId: "acc"),
            ],
            SelectedInstanceId = "inst:one",
            SelectedAccountId = "acc",
            SelectedIdentity = new LauncherIdentityView(
                LauncherIdentityKinds.Account, "acc", "Ada"),
            NextCommand = new LauncherNextCommand(
                "forest play", ["--allow-launch"]),
            Capabilities = new GameCapabilities
            {
                ContributesInstances = true,
                UsesAccounts = true,
                ManagesInstall = true,
            },
            InstallState = LauncherGameInstallState.Installed,
            InstallDetail = "manifest complete",
        };
        var harness = await BuildAsync([new FakeGameStatus(status)]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games")[0];
        game.GetProperty("selectedInstanceId").GetString().Should().Be("inst:one");
        game.GetProperty("selectedAccountId").GetString().Should().Be("acc");
        var identity = game.GetProperty("selectedIdentity");
        identity.GetProperty("kind").GetString().Should().Be(LauncherIdentityKinds.Account);
        identity.GetProperty("id").GetString().Should().Be("acc");
        identity.GetProperty("displayName").GetString().Should().Be("Ada");
        var next = game.GetProperty("nextCommand");
        next.GetProperty("route").GetString().Should().Be("forest play");
        next.GetProperty("arguments")[0].GetString().Should().Be("--allow-launch");
        game.GetProperty("next").GetString().Should().Be("rl forest play --allow-launch");
        game.GetProperty("installState").GetString().Should().Be("installed");
        game.GetProperty("capabilities").GetProperty("contributesInstances").GetBoolean()
            .Should().BeTrue();
        var instance = game.GetProperty("instances").EnumerateArray().Single();
        instance.GetProperty("id").GetString().Should().Be("inst:one");
        instance.GetProperty("selected").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Status_HidesNotInstalledStorefrontRowsAndCountsThem()
    {
        var installed = Status("steam:repo", "Repo", ready: true, "all set") with
        {
            InstallState = LauncherGameInstallState.Installed,
            Capabilities = new GameCapabilities { ExternalStores = ["steam"], HasMods = true },
        };
        var local = Status("eco:hytale", "Hytale", ready: false, "Hytale was not found");
        var harness = await BuildAsync(
            [new FakeGameStatus(installed), .. Missing(3), new FakeGameStatus(local)]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Repo").And.Contain("Hytale")
            .And.Contain("Not installed (3)")
            .And.Contain("Install one in Steam to add it here.");
        run.Written.Should().NotContain("Missing");
    }

    [Fact]
    public async Task Status_WithOnlyStorefrontRowsShowsTheCountInsteadOfTheCatalogue()
    {
        var harness = await BuildAsync(Missing(3));

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Not installed (3)")
            .And.Contain("Install one in Steam to add it here.")
            .And.NotContain("Missing")
            .And.NotContain("Needs attention");
    }

    [Fact]
    public async Task Status_KeepsALoneNotInstalledCardActionable()
    {
        var harness = await BuildAsync([new FakeGameStatus(MissingStatus(1))]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Missing 1")
            .And.Contain("Needs attention (1)")
            .And.NotContain("Not installed (");
    }

    [Fact]
    public async Task Status_CollapsesPassiveStorefrontGames()
    {
        GameStatus Passive(int index) => Status(
            $"steam:{index}", $"Store game {index}", ready: true,
            "Installed (build 1); Steam owns updates.") with
        {
            InstallState = LauncherGameInstallState.Installed,
            Capabilities = new GameCapabilities { ExternalStores = ["steam"] },
            Next = $"rl steam play {index} --allow-launch",
        };
        var managed = Game("eco:forest", "Forest", ready: true, "Ready; mods active");
        var harness = await BuildAsync(
            [new FakeGameStatus(Passive(1)), new FakeGameStatus(Passive(2)), managed]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Ready (1)")
            .And.Contain("Forest")
            .And.Contain("Steam library (2)")
            .And.Contain("Launch these from Steam")
            .And.NotContain("Store game 1")
            .And.NotContain("Store game 2");
    }

    [Fact]
    public async Task Status_ProjectsStoreSourceKindAndExternalIdentity()
    {
        var status = Status("steam:100", "Identity Game", ready: true, "all set") with
        {
            InstallState = LauncherGameInstallState.Installed,
            OwningStore = "steam",
            Source = GameCardSources.Store,
            Kind = "steam-app",
            ExternalIdentity = new GameExternalIdentity(
                GameExternalIdentityKinds.SteamApp, "100"),
            Capabilities = new GameCapabilities { ExternalStores = ["steam"] },
        };
        var harness = await BuildAsync([new FakeGameStatus(status)]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games")[0];
        game.GetProperty("owningStore").GetString().Should().Be("steam");
        game.GetProperty("source").GetString().Should().Be(GameCardSources.Store);
        game.GetProperty("kind").GetString().Should().Be("steam-app");
        var identity = game.GetProperty("externalIdentity");
        identity.GetProperty("kind").GetString().Should().Be(GameExternalIdentityKinds.SteamApp);
        identity.GetProperty("value").GetString().Should().Be("100");
    }

    [Fact]
    public async Task Status_CollapsesPassiveStoreCardsOnlyWhenTheyCannotLaunch()
    {
        GameStatus Passive(string id, string name, bool canLaunch) => Status(
            id, name, ready: true, "Installed; store owns updates.") with
        {
            InstallState = LauncherGameInstallState.Installed,
            Capabilities = new GameCapabilities
            {
                ExternalStores = ["steam"],
                CanLaunch = canLaunch,
            },
        };
        var harness = await BuildAsync([
            new FakeGameStatus(Passive("steam:1", "Passive One", canLaunch: false)),
            new FakeGameStatus(Passive("steam:2", "Passive Two", canLaunch: false)),
            new FakeGameStatus(Passive("steam:3", "Launchable Store Game", canLaunch: true)),
        ]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Steam library (2)")
            .And.Contain("Launchable Store Game")
            .And.NotContain("Passive One")
            .And.NotContain("Passive Two");
    }

    [Fact]
    public async Task Status_StoreGroupingPrefersOwningStoreThenFirstDeclaredStore()
    {
        var owned = Status("steam:1", "Owned Game", ready: true, "Installed") with
        {
            InstallState = LauncherGameInstallState.Installed,
            OwningStore = "hoyoplay",
            Capabilities = new GameCapabilities { ExternalStores = ["steam"] },
        };
        var declared = Status("steam:2", "Declared Game", ready: true, "Installed") with
        {
            InstallState = LauncherGameInstallState.Installed,
            Capabilities = new GameCapabilities { ExternalStores = ["Hoyoplay", "steam"] },
        };
        var harness = await BuildAsync([
            new FakeGameStatus(owned),
            new FakeGameStatus(declared),
        ]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Hoyoplay library (2)")
            .And.NotContain("Owned Game")
            .And.NotContain("Declared Game");
    }

    [Fact]
    public async Task Status_MergesCardsSharingAnExternalIdentityBySourcePrecedence()
    {
        var store = Status("steam:100", "Store Name", ready: true, "Store card") with
        {
            OwningStore = "steam",
            Source = GameCardSources.Store,
            ExternalIdentity = new GameExternalIdentity(
                GameExternalIdentityKinds.SteamApp, "100"),
            Capabilities = new GameCapabilities { ExternalStores = ["steam"] },
        };
        var module = Status("eco:app", "Module Name", ready: true, "Module card") with
        {
            Source = GameCardSources.Module,
            ExternalIdentity = new GameExternalIdentity(
                GameExternalIdentityKinds.SteamApp, "100"),
        };
        var harness = await BuildAsync([
            new FakeGameStatus(store),
            new FakeGameStatus(module),
        ]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var games = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games").EnumerateArray().ToArray();
        games.Should().ContainSingle();
        games[0].GetProperty("id").GetString().Should().Be("eco:app");
        games[0].GetProperty("summary").GetString().Should().Be("Module card");
    }

    [Fact]
    public async Task Status_MergesExternalIdentityTiesDeterministicallyBySourceThenGameId()
    {
        var second = Status("steam:b", "Beta Card", ready: true, "Beta") with
        {
            Source = GameCardSources.Store,
            ExternalIdentity = new GameExternalIdentity(
                GameExternalIdentityKinds.SteamApp, "900"),
        };
        var first = Status("steam:a", "Alpha Card", ready: true, "Alpha") with
        {
            Source = GameCardSources.Store,
            ExternalIdentity = new GameExternalIdentity(
                GameExternalIdentityKinds.SteamApp, "900"),
        };
        var harness = await BuildAsync([
            new FakeGameStatus(second),
            new FakeGameStatus(first),
        ]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games").EnumerateArray().Single();
        game.GetProperty("id").GetString().Should().Be("steam:a");
        game.GetProperty("summary").GetString().Should().Be("Alpha");
    }

    [Fact]
    public async Task Status_KeepsLegacyDisplayNameDedupeWhenNoExternalIdentityExists()
    {
        var store = Status("steam:1", "Same Name", ready: true, "Store card") with
        {
            OwningStore = "steam",
            Source = GameCardSources.Store,
            Capabilities = new GameCapabilities { ExternalStores = ["steam"] },
        };
        var module = Status("eco:same", "Same Name", ready: true, "Module card") with
        {
            Source = GameCardSources.Module,
        };
        var harness = await BuildAsync([
            new FakeGameStatus(store),
            new FakeGameStatus(module),
        ]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games").EnumerateArray().Single();
        game.GetProperty("id").GetString().Should().Be("eco:same");
        game.GetProperty("summary").GetString().Should().Be("Module card");
    }

    [Fact]
    public async Task Status_ProjectsLedgerActivityOntoInstancesAndTargetsWithOneRead()
    {
        var started = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
        var lastPlayed = new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero);
        var current = new PlaySession(
            "live-1", "eco:forest", "Forest", "inst:one", "Survival", null, "1.21", null,
            PlaySessionSources.External, PlayTrackingModes.External,
            PlaySessionStates.Running, started, null, 0, null, null, started, null, null);
        var stats = new FakePlayStats
        {
            Games =
            [
                new GameStats(
                    "eco:forest", "Forest", 300, 2, started, lastPlayed, 120, 180,
                    [new PlayInstanceStats("inst:one", "Survival", 300, 2, lastPlayed)])
                {
                    CurrentSession = current,
                },
            ],
        };
        var status = Status("eco:forest", "Forest", ready: true, "all set") with
        {
            Instances =
            [
                new LauncherInstanceView(
                    "inst:one", "Survival", "eco:forest", "1.21",
                    Selected: true, Installed: true, PendingInstall: false, AccountId: null),
            ],
            Targets =
            [
                new GameTarget(
                    "eco:forest", "Forest", "inst:one", "Survival",
                    GameTargetKind.Instance, GameTargetIsolation.Isolated,
                    "1.21", 0, Active: true),
            ],
            SelectedInstanceId = "inst:one",
        };
        var harness = await BuildAsync([new FakeGameStatus(status)], stats);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        stats.ListCalls.Should().Be(1);
        stats.GetCalls.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games")[0];
        var instanceActivity = game.GetProperty("instances")[0].GetProperty("activity");
        instanceActivity.GetProperty("playedSeconds").GetInt64().Should().Be(300);
        instanceActivity.GetProperty("running").GetBoolean().Should().BeTrue();
        instanceActivity.GetProperty("sessionId").GetString().Should().Be("live-1");
        instanceActivity.GetProperty("lastPlayedAt").GetString().Should().NotBeNull();
        var targetActivity = game.GetProperty("targets")[0].GetProperty("activity");
        targetActivity.GetProperty("playedSeconds").GetInt64().Should().Be(300);
        targetActivity.GetProperty("running").GetBoolean().Should().BeTrue();
        targetActivity.GetProperty("sessionId").GetString().Should().Be("live-1");
    }

    [Fact]
    public async Task Status_SurvivesABrokenPlayStatsLedger()
    {
        var stats = new FakePlayStats { Failure = new InvalidOperationException("ledger down") };
        var harness = await BuildAsync(
            [Game("eco:forest", "Forest", ready: true, "all set")],
            stats);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        stats.ListCalls.Should().Be(1);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games")[0];
        game.GetProperty("id").GetString().Should().Be("eco:forest");
        game.GetProperty("stats").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Status_IncludesEveryContributedGame()
    {
        var harness = await BuildAsync([new FakeGameStatus("eco:alone", "Alone")]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Alone").And.Contain("rl alone setup");
    }

    [Fact]
    public async Task Status_OneBrokenInspectionDoesNotHideTheOthers()
    {
        var harness = await BuildAsync(
        [
            new ThrowingGameStatus("eco:broken", "Broken"),
            Game(
                "eco:forest",
                "Forest",
                ready: false,
                "account still missing",
                new ReadinessStep("Account", false, "rl account login")),
        ]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Broken")
            .And.Contain("inspection failed")
            .And.Contain("Forest")
            .And.Contain("rl account login");
    }

    [Fact]
    public void Next_PrefersTheStatusSuppliedCommand()
    {
        var status = new GameStatus(
            "eco:forest", "Forest", false, "not ready",
            [new ReadinessStep("Account", false, "rl account login")],
            Next: "rl forest play");

        PlatformStatusCommand.Next(status).Should().Be("rl forest play");
    }

    [Fact]
    public void Next_IsTheFirstUndoneStepThatNamesACommand()
    {
        var status = Status(
            "eco:forest",
            "Forest",
            ready: false,
            "two steps left",
            new ReadinessStep("Account", true, "rl account login"),
            new ReadinessStep("Java", false, null),
            new ReadinessStep("Mods", false, "rl mods add"),
            new ReadinessStep("Instance", false, "rl instance create"));

        PlatformStatusCommand.Next(status).Should().Be("rl mods add");
    }

    [Fact]
    public void Next_ForAReadyGame_IsTheLastStepThatNamesACommand()
    {
        var status = Status(
            "eco:forest",
            "Forest",
            ready: true,
            "all set",
            new ReadinessStep("Account", true, "rl account login"),
            new ReadinessStep("Java", true, "rl java install"),
            new ReadinessStep("Launch", true, "rl forest launch"));

        PlatformStatusCommand.Next(status).Should().Be("rl forest launch");
    }

    [Fact]
    public void Next_WithNoCommands_IsReady()
    {
        var status = Status(
            "eco:forest",
            "Forest",
            ready: true,
            "all set",
            new ReadinessStep("Account", true, null));

        PlatformStatusCommand.Next(status).Should().Be("ready");
    }

    [Fact]
    public async Task RootHelp_NamesStatusAndItsNewcomerHint()
    {
        var harness = await BuildAsync([]);

        var run = await harness.RunAsync(["--help"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("New here? Run 'rl status'")
            .And.Contain("names the next command for each installed game")
            .And.Contain("Use --json")
            .And.Contain("machine-readable results")
            .And.Contain("status")
            .And.Contain("Show what to do next across installed games");
    }

    [Fact]
    public async Task Catalog_MountsStatusAsARootCommand()
    {
        var harness = await BuildAsync([]);

        var catalog = await harness.App.Registry.GetCatalogAsync();

        catalog.TryGetRoot("status", out var status).Should().BeTrue();
        status!.Name.Should().Be("status");
        catalog.Diagnostics.Should().BeEmpty();
    }

    private static IGameStatus Game(
        string id,
        string displayName,
        bool ready,
        string summary,
        params ReadinessStep[] steps) =>
        new FakeGameStatus(Status(id, displayName, ready, summary, steps));

    private static GameStatus Status(
        string id,
        string displayName,
        bool ready,
        string summary,
        params ReadinessStep[] steps) =>
        new(id, displayName, ready, summary, steps);

    private static IGameStatus[] Missing(int count) =>
        Enumerable.Range(1, count)
            .Select(index => (IGameStatus)new FakeGameStatus(MissingStatus(index)))
            .ToArray();

    private static GameStatus MissingStatus(int index) =>
        Status(
            $"steam:missing-{index}",
            $"Missing {index}",
            ready: false,
            $"Steam found; Missing {index} is not installed") with
        {
            InstallState = LauncherGameInstallState.NotInstalled,
            Capabilities = new GameCapabilities { ExternalStores = ["steam"] },
        };

    private static Task<SurfaceFixture.CliHarness> BuildAsync(
        IReadOnlyList<IGameStatus> games,
        IPlayStats? stats = null)
    {
        var registry = new GameStatusRegistry();
        foreach (var game in games)
            registry.Add(game);
        return BuildAsync(registry, stats);
    }

    private static Task<SurfaceFixture.CliHarness> BuildAsync(
        IGameStatusRegistry registry,
        IPlayStats? stats = null)
    {
        var plugin = new StatusPlugin(registry, stats);
        return SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (StatusPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private sealed class StatusPlugin(IGameStatusRegistry games, IPlayStats? stats) : IPlugin
    {
        public static readonly PluginId Id = new("test.platform.status");

        public void Configure(IPluginBuilder builder)
        {
            builder.Export<IGameStatusRegistry>(_ => games);
            builder.Export(_ => new PlatformStatusSource(games, stats));
            builder.AddCommand<PlatformStatusCommand, PlatformStatusInput, ProductCommandResult>();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeGameStatus : IGameStatus
    {
        private readonly GameStatus _status;

        public FakeGameStatus(GameStatus status) => _status = status;

        public FakeGameStatus(string id, string displayName, ImageRef? image = null) =>
            _status = new GameStatus(
                id,
                displayName,
                false,
                "needs setup",
                [new ReadinessStep("Setup", false, "rl alone setup")])
            {
                Image = image,
            };

        public string Id => _status.Id;

        public string DisplayName => _status.DisplayName;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(_status);
    }

    private sealed class ThrowingGameStatus(string id, string displayName) : IGameStatus
    {
        public string Id => id;

        public string DisplayName => displayName;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("probe exploded");
    }

    private sealed class FakePlayStats : IPlayStats
    {
        public int ListCalls { get; private set; }
        public int GetCalls { get; private set; }
        public IReadOnlyList<GameStats> Games { get; init; } = [];
        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default)
        {
            ListCalls++;
            return Failure is null
                ? Task.FromResult(Games)
                : Task.FromException<IReadOnlyList<GameStats>>(Failure);
        }

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default)
        {
            GetCalls++;
            return Failure is null
                ? Task.FromResult<GameStats?>(
                    Games.FirstOrDefault(game => game.GameId == gameId))
                : Task.FromException<GameStats?>(Failure);
        }

        public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlaySession?> RunningForAsync(
            string gameId, string? instanceId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlaySession?> GetSessionAsync(
            string sessionId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlaySessionList> SessionsAsync(
            PlaySessionQuery query, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ReconcileAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ClearAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
