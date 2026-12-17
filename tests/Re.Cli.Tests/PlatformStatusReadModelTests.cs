using Re.LauncherHost;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class PlatformStatusReadModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rook-status-model-").FullName;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void StoreRoundTripsRichSnapshotAtomicallyOutsideProductDb()
    {
        var paths = Paths();
        var store = StaticReadModelStore.ForPaths(paths);
        var expected = Expected(paths, catalogGeneration: null);
        store.TryReadPlatformStatus(expected, out var missing, out var missingError).Should().BeFalse();
        missing.Should().BeNull();
        missingError.Should().Contain("No status snapshot");
        Directory.Exists(Path.GetDirectoryName(store.PlatformStatusPath)).Should().BeFalse();
        File.Exists(paths.Store).Should().BeFalse();

        var observed = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var snapshot = Snapshot(paths, observed, observed.AddMinutes(15));

        store.WritePlatformStatus(snapshot);

        Directory.EnumerateFiles(store.Root).Select(Path.GetFileName).Should()
            .Equal(StaticReadModelStore.PlatformStatusFileName);
        store.PlatformStatusPath.Should().StartWith(Path.Combine(paths.Data, "catalog", "v1", "read-models"));
        File.Exists(paths.Store).Should().BeFalse();

        store.TryReadPlatformStatus(expected, out var loaded, out var error).Should().BeTrue(error);
        loaded.Should().NotBeNull();
        loaded!.SchemaVersion.Should().Be(StaticReadModelStore.PlatformStatusSchemaVersion);
        loaded.Origin.Should().Be(PlatformStatusReadModelPublisher.ActiveStatusOrigin);
        loaded.Scope.Should().Be(StaticReadModelStore.ScopeFor(paths));
        loaded.ObservedAt.Should().Be(observed);
        loaded.ExpiresAt.Should().Be(observed.AddMinutes(15));
        loaded.ValidationContext.ProductVersion.Should()
            .Be(ReadModelCompatibilityRules.ProductVersion());
        loaded.ValidationContext.ModuleContractVersion.Should()
            .Be(ReadModelCompatibilityRules.ModuleContractVersion());
        loaded.ValidationContext.CatalogGeneration.Should().Be("gen-1");
        loaded.ValidationContext.TrustMode.Should()
            .Be(ReadModelCompatibilityContext.CurrentTrustMode(paths));
        loaded.Games.Should().HaveCount(2);

        var game = loaded.Games[0];
        game.Id.Should().Be("eco:forest");
        game.DisplayName.Should().Be("Forest");
        game.Error.Should().BeNull();
        game.Status.Should().NotBeNull();
        var status = game.Status!;
        status.Ready.Should().BeFalse();
        status.Summary.Should().Be("needs setup");
        status.Steps.Should().ContainSingle(step =>
            step.Label == "Account" && !step.Done && step.Command == "rl account login");
        status.NextCommand!.Route.Should().Be("forest play");
        status.NextCommand.Arguments.Should().Equal("--allow-launch");
        status.SelectedInstanceId.Should().Be("inst:one");
        status.SelectedAccountId.Should().Be("acc");
        status.SelectedIdentity!.DisplayName.Should().Be("Ada");
        status.SelectedSubject!.Id.Should().Be("srv");
        status.Image!.Role.Should().Be(ImageRole.Emblem);
        status.Image.Source.Should().Be("/tmp/game.png");
        status.Image.Crop.Should().Be(new ImageCrop(1, 2, 3, 4));
        status.InstallState.Should().Be(LauncherGameInstallState.Installed);
        status.InstallDetail.Should().Be("manifest complete");
        status.InstallEvidence!.BuildId.Should().Be("build-1");
        status.Capabilities.ContributesInstances.Should().BeTrue();
        status.Capabilities.ExternalStores.Should().Equal("steam");
        status.Capabilities.RequiresCurrentVersion.Should().BeTrue();
        status.Facts.Should().ContainKey("engine").WhoseValue.Should().Be("java");
        status.OwningStore.Should().Be("steam");
        status.Source.Should().Be(GameCardSources.Store);
        status.Kind.Should().Be("store-app");
        status.ExternalIdentity!.Value.Should().Be("100");
        status.Instances.Should().ContainSingle();
        status.Instances[0].Facts["loader"].Should().Be("fabric");
        status.Instances[0].Image!.Source.Should().Be("/tmp/icon.png");
        status.Instances[0].Activity!.SessionId.Should().Be("s1");
        status.Instances[0].Metadata!.Order.Should().Be(2);
        status.Targets.Should().ContainSingle();
        status.Targets[0].Kind.Should().Be(GameTargetKind.Instance);
        status.Targets[0].Isolation.Should().Be(GameTargetIsolation.Isolated);
        status.Targets[0].Capabilities.Should().Equal("launch");
        status.Targets[0].Rules.RequiresClosedGame.Should().BeTrue();
        status.Targets[0].CheckpointSets.Should().Equal("set");

        loaded.Games[1].Id.Should().Be("eco:broken");
        loaded.Games[1].Status.Should().BeNull();
        loaded.Games[1].Error.Should().Be("probe exploded");
        loaded.Stats.Should().ContainSingle();
        loaded.Stats[0].TotalSeconds.Should().Be(5400);
        loaded.Stats[0].Instances.Should().ContainSingle(instance => instance.InstanceId == "inst:one");
        loaded.Stats[0].CurrentSession!.SessionId.Should().Be("s1");
        loaded.Stats[0].CurrentSession!.Running.Should().BeTrue();

        // A replacement is one atomic destination update; no sibling temporary files survive.
        var refreshed = snapshot with
        {
            Origin = "refresh",
            ObservedAt = observed.AddMinutes(1),
            ExpiresAt = observed.AddMinutes(16),
        };
        store.WritePlatformStatus(refreshed);
        store.TryReadPlatformStatus(expected, out var updated, out error).Should().BeTrue(error);
        updated!.Origin.Should().Be("refresh");
        updated.ObservedAt.Should().Be(observed.AddMinutes(1));
        Directory.EnumerateFiles(store.Root).Select(Path.GetFileName).Should()
            .Equal(StaticReadModelStore.PlatformStatusFileName);
    }

    [Fact]
    public void StoreRejectsCorruptInvalidAndOversizedSnapshots()
    {
        var paths = Paths();
        var store = StaticReadModelStore.ForPaths(paths);
        var expected = Expected(paths, catalogGeneration: null);
        var observed = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var snapshot = Snapshot(paths, observed, observed.AddMinutes(15));
        store.WritePlatformStatus(snapshot);

        var badExpiry = snapshot with { ExpiresAt = snapshot.ObservedAt };
        Action invalidWrite = () => store.WritePlatformStatus(badExpiry);
        invalidWrite.Should().Throw<ArgumentException>();
        store.TryReadPlatformStatus(expected, out var intact, out _).Should().BeTrue();
        intact!.ObservedAt.Should().Be(observed);

        var neither = snapshot with
        {
            Games = [new PlatformStatusGameSnapshot("eco:none", "None", null, null)],
        };
        Action invalidGame = () => store.WritePlatformStatus(neither);
        invalidGame.Should().Throw<ArgumentException>();

        File.WriteAllText(store.PlatformStatusPath, "{ not json");
        store.TryReadPlatformStatus(expected, out var corrupt, out var corruptError).Should().BeFalse();
        corrupt.Should().BeNull();
        corruptError.Should().Contain("corrupt");

        store.WritePlatformStatus(snapshot);
        var incompatibleJson = File.ReadAllText(store.PlatformStatusPath)
            .Replace("\"schemaVersion\":1", "\"schemaVersion\":99", StringComparison.Ordinal);
        File.WriteAllText(store.PlatformStatusPath, incompatibleJson);
        store.TryReadPlatformStatus(expected, out var incompatible, out var incompatibleError).Should().BeFalse();
        incompatible.Should().BeNull();
        incompatibleError.Should().Contain("schema");

        using (var stream = File.Open(store.PlatformStatusPath, FileMode.OpenOrCreate, FileAccess.Write))
            stream.SetLength(StaticReadModelStore.MaximumSnapshotBytes + 1);
        store.TryReadPlatformStatus(expected, out var oversized, out var oversizedError).Should().BeFalse();
        oversized.Should().BeNull();
        oversizedError.Should().Contain("could not be read");
    }

    [Fact]
    public void CompatibilityRejectsMismatchedScopeVersionContractTrustAndGeneration()
    {
        var paths = Paths();
        var store = StaticReadModelStore.ForPaths(paths);
        var observed = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var snapshot = Snapshot(paths, observed, observed.AddMinutes(15));
        var expected = Expected(paths, catalogGeneration: "gen-1");
        store.WritePlatformStatus(snapshot);

        store.TryReadPlatformStatus(expected, out _, out _).Should().BeTrue();
        store.TryReadPlatformStatus(expected with { Scope = "profile:/other" }, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("scope");

        store.WritePlatformStatus(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ProductVersion = "other" },
        });
        store.TryReadPlatformStatus(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("product version");

        store.WritePlatformStatus(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ModuleContractVersion = "999" },
        });
        store.TryReadPlatformStatus(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("module contract version");

        store.WritePlatformStatus(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { TrustMode = "Pinned" },
        });
        store.TryReadPlatformStatus(expected with { TrustMode = "Permissive" }, out _, out error)
            .Should().BeFalse();
        error.Should().Contain("trust mode");

        store.WritePlatformStatus(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { TrustMode = null },
        });
        store.TryReadPlatformStatus(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("trust mode");

        store.WritePlatformStatus(snapshot);
        store.TryReadPlatformStatus(expected with { CatalogGeneration = "gen-2" }, out _, out error)
            .Should().BeFalse();
        error.Should().Contain("catalog generation");

        var incompatible = PlatformStatusReadModelSource.Create(
            snapshot,
            null,
            observed,
            expected with { Scope = "profile:/other" });
        incompatible.State.Kind.Should().Be(PlatformStatusSnapshotKind.Unknown);
        incompatible.State.Snapshot.Should().BeNull();
        incompatible.State.Reason.Should().Contain("scope");
    }

    [Fact]
    public void ExpiryAgeAndFormattingAreExplicit()
    {
        var now = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var observed = now.AddMinutes(-10);
        var snapshot = new PlatformStatusSnapshot(
            StaticReadModelStore.PlatformStatusSchemaVersion,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            "user",
            observed,
            now.AddMinutes(-5),
            ReadModelValidationContext.Current(
                null, ReadModelCompatibilityContext.CurrentTrustMode(
                    new ProductPaths(_root, _root, _root, _root))),
            [],
            []);

        StaticReadModelStore.IsPlatformStatusStale(snapshot, now).Should().BeTrue();
        StaticReadModelStore.PlatformStatusAge(snapshot, now).Should().Be(TimeSpan.FromMinutes(10));
        StaticReadModelStore.PlatformStatusAge(snapshot, observed.AddMinutes(-1)).Should()
            .Be(TimeSpan.Zero);
        StaticReadModelStore.IsPlatformStatusStale(snapshot with
        {
            ObservedAt = now,
            ExpiresAt = now.AddMinutes(15),
        }, now).Should().BeFalse();

        StaticReadModelStore.FormatAge(TimeSpan.Zero).Should().Be("just now");
        StaticReadModelStore.FormatAge(TimeSpan.FromSeconds(30)).Should().Be("30s ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromMinutes(5)).Should().Be("5m ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromMinutes(125)).Should()
            .Be("2h 5m ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromHours(2)).Should().Be("2h ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromDays(2) + TimeSpan.FromHours(4))
            .Should().Be("2d 4h ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromDays(3)).Should().Be("3d ago");
    }

    [Fact]
    public void SnapshotSourceReplaysWithoutProvidersAndRefusesRegistration()
    {
        var now = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var paths = new ProductPaths(
            Path.Combine(_root, "data"),
            Path.Combine(_root, "config"),
            Path.Combine(_root, "cache"),
            Path.Combine(_root, "run"));
        var snapshot = Snapshot(paths, now, now.AddMinutes(15));
        var expected = Expected(paths, catalogGeneration: null);

        var fresh = PlatformStatusReadModelSource.Create(snapshot, null, now.AddMinutes(1), expected);
        fresh.State.Kind.Should().Be(PlatformStatusSnapshotKind.Fresh);
        var registry = fresh.Source.Games;
        registry.StaticIds.Should().Equal("eco:forest", "eco:broken");
        Action addProvider = () => registry.AddProvider(new NeverProvider());
        addProvider.Should().Throw<NotSupportedException>();
        Action addGame = () => registry.Add(new ValueErrorGameStatus());
        addGame.Should().Throw<NotSupportedException>();

        var games = registry.ListAsync().GetAwaiter().GetResult();
        games.Should().HaveCount(2);
        games[0].InspectAsync().GetAwaiter().GetResult().Id.Should().Be("eco:forest");
        Action broken = () => games[1].InspectAsync().GetAwaiter().GetResult();
        broken.Should().Throw<InvalidOperationException>().WithMessage("*probe exploded*");
        fresh.Source.Stats!.ListGamesAsync().GetAwaiter().GetResult().Should().ContainSingle();

        var stale = PlatformStatusReadModelSource.Create(snapshot, null, snapshot.ExpiresAt, expected);
        stale.State.Kind.Should().Be(PlatformStatusSnapshotKind.Stale);
        stale.State.Snapshot.Should().BeSameAs(snapshot);

        var unknown = PlatformStatusReadModelSource.Create(null, "No status snapshot.", now, expected);
        unknown.State.Kind.Should().Be(PlatformStatusSnapshotKind.Unknown);
        unknown.Source.Games.ListAsync().GetAwaiter().GetResult().Should().BeEmpty();
        unknown.Source.Stats!.ListGamesAsync().GetAwaiter().GetResult().Should().BeEmpty();
    }

    [Fact]
    public async Task ActiveStatusPublishesAndRefreshesSnapshotAsSideEffect()
    {
        var paths = Paths();
        var store = StaticReadModelStore.ForPaths(paths);
        var clock = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var publisher = new PlatformStatusReadModelPublisher(
            store,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            StaticReadModelStore.ScopeFor(paths),
            ReadModelValidationContext.Current(
                "gen-1", ReadModelCompatibilityContext.CurrentTrustMode(paths)),
            TimeSpan.FromMinutes(15),
            () => clock);
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGameStatus(Status("eco:forest", "Forest")));
        var harness = await BuildActiveAsync(registry, publisher);

        File.Exists(store.PlatformStatusPath).Should().BeFalse(
            "publication happens only when the live status read runs");
        var expected = Expected(paths, catalogGeneration: null);
        var first = await harness.RunAsync("--json", "status");
        first.Exit.Should().Be(0, first.Error);
        store.TryReadPlatformStatus(expected, out var snapshot, out var error).Should().BeTrue(error);
        snapshot!.Origin.Should().Be(PlatformStatusReadModelPublisher.ActiveStatusOrigin);
        snapshot.ObservedAt.Should().Be(clock);
        snapshot.Games.Select(game => game.Id).Should().Equal("eco:forest");
        snapshot.ValidationContext.ProductVersion.Should()
            .Be(ReadModelCompatibilityRules.ProductVersion());
        snapshot.ValidationContext.CatalogGeneration.Should().Be("gen-1");

        registry.Add(new FakeGameStatus(Status("eco:ocean", "Ocean")));
        clock = clock.AddMinutes(1);
        var second = await harness.RunAsync("--json", "status");
        second.Exit.Should().Be(0, second.Error);
        store.TryReadPlatformStatus(expected, out var refreshed, out error).Should().BeTrue(error);
        refreshed!.ObservedAt.Should().Be(clock);
        refreshed.Games.Select(game => game.Id).Should().Equal("eco:forest", "eco:ocean");
    }

    private static ReadModelCompatibility Expected(ProductPaths paths, string? catalogGeneration) =>
        ReadModelCompatibilityContext.ForProfile(
            paths, catalogGeneration, requireCatalogGeneration: false);

    private ProductPaths Paths() => new(
        Path.Combine(_root, "data"),
        Path.Combine(_root, "config"),
        Path.Combine(_root, "cache"),
        Path.Combine(_root, "run"));

    private static Task<SurfaceFixture.CliHarness> BuildActiveAsync(
        IGameStatusRegistry registry,
        PlatformStatusReadModelPublisher publisher) =>
        SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (
                PlatformStatusPlugin.Id,
                new PlatformStatusPlugin(registry, stats: null, snapshotPublisher: publisher),
                TrustLevel.Signed));

    private static PlatformStatusSnapshot Snapshot(
        ProductPaths paths,
        DateTimeOffset observed,
        DateTimeOffset expires)
    {
        var status = new GameStatus(
            "eco:forest",
            "Forest",
            false,
            "needs setup",
            [new ReadinessStep("Account", false, "rl account login")],
            Next: "rl forest play")
        {
            Instances =
            [
                new LauncherInstanceView(
                    "inst:one", "Survival", "eco:forest", "1.21",
                    Selected: true, Installed: true, PendingInstall: false, AccountId: "acc")
                {
                    Facts = new Dictionary<string, string> { ["loader"] = "fabric" },
                    Image = new ImageRef(ImageRole.Icon, "/tmp/icon.png"),
                    Activity = new LauncherInstanceActivity(true, "s1", observed, 120, observed),
                    Metadata = new LauncherInstanceMetadata(
                        "desc", 2, new Dictionary<string, string> { ["KEY"] = "VALUE" }),
                },
            ],
            Targets =
            [
                new GameTarget(
                    "eco:forest", "Forest", "inst:one", "Survival",
                    GameTargetKind.Instance, GameTargetIsolation.Isolated,
                    "1.21", 2, Active: true)
                {
                    Detail = "detail",
                    Facts = new Dictionary<string, string> { ["target"] = "fact" },
                    Capabilities = ["launch"],
                    Activity = new LauncherInstanceActivity(true, "s1", observed, 120, observed),
                    Rules = new GameTargetRules(
                        CanSelect: true, CanCreate: true, RequiresClosedGame: true),
                    CheckpointSets = ["set"],
                },
            ],
            SelectedInstanceId = "inst:one",
            SelectedAccountId = "acc",
            Capabilities = new GameCapabilities
            {
                ContributesInstances = true,
                UsesAccounts = true,
                HasMods = true,
                ManagesInstall = true,
                CanLaunch = true,
                SupervisesProcess = true,
                ExternalStores = ["steam"],
                RequiresCurrentVersion = true,
            },
            InstallState = LauncherGameInstallState.Installed,
            InstallDetail = "manifest complete",
            InstallEvidence = new LauncherGameInstallEvidence("steam", "build-1", observed),
            Image = new ImageRef(ImageRole.Emblem, "/tmp/game.png")
            {
                FallbackSeed = "seed",
                Caption = "caption",
                Crop = new ImageCrop(1, 2, 3, 4),
            },
            SelectedSubject = new GameSubjectRef("server", "srv", "Server"),
            SelectedIdentity = new LauncherIdentityView(LauncherIdentityKinds.Account, "acc", "Ada"),
            NextCommand = new LauncherNextCommand("forest play", ["--allow-launch"]),
            Facts = new Dictionary<string, string> { ["engine"] = "java" },
            OwningStore = "steam",
            Source = GameCardSources.Store,
            Kind = "store-app",
            ExternalIdentity = new GameExternalIdentity("store-app", "100"),
        };
        var stats = new GameStats(
            "eco:forest",
            "Forest",
            5400,
            3,
            observed.AddDays(-2),
            observed.AddDays(-1),
            1200,
            1800,
            [new PlayInstanceStats("inst:one", "Survival", 5400, 3, observed.AddDays(-1))])
        {
            CurrentSession = new PlaySession(
                "s1",
                "eco:forest",
                "Forest",
                "inst:one",
                "Survival",
                "acc",
                "1.21",
                "fabric",
                PlaySessionSources.External,
                PlayTrackingModes.External,
                PlaySessionStates.Running,
                observed.AddMinutes(-3),
                null,
                180,
                1234,
                observed.AddMinutes(-3),
                observed.AddMinutes(-2),
                null,
                null),
        };
        return new PlatformStatusSnapshot(
            StaticReadModelStore.PlatformStatusSchemaVersion,
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            StaticReadModelStore.ScopeFor(paths),
            observed,
            expires,
            ReadModelValidationContext.Current(
                "gen-1", ReadModelCompatibilityContext.CurrentTrustMode(paths)),
            [
                new PlatformStatusGameSnapshot("eco:forest", "Forest", status, null),
                new PlatformStatusGameSnapshot("eco:broken", "Broken", null, "probe exploded"),
            ],
            [stats]);
    }

    private static GameStatus Status(string id, string displayName) =>
        new(id, displayName, true, "all set", [new ReadinessStep("Setup", true, null)]);

    private sealed class FakeGameStatus(GameStatus status) : IGameStatus
    {
        public string Id => status.Id;

        public string DisplayName => status.DisplayName;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(status);
    }

    private sealed class ValueErrorGameStatus : IGameStatus
    {
        public string Id => "eco:value";

        public string DisplayName => "Value";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(Status(Id, DisplayName));
    }

    private sealed class NeverProvider : IGameStatusProvider
    {
        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("A passive status read must never invoke a provider.");
    }
}
