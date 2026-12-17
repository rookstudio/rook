using Re.LauncherHost;
using System.Text.Json;
using FluentAssertions;
using Re.Cli.App;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.Tests;

public sealed class PassiveLibraryReadTests
{
    private const string Version = "test-version";

    [Fact]
    public void StoreRoundTripsRichSnapshotAtomicallyOutsideProductDb()
    {
        using var layout = new Layout();
        var store = LibraryReadModelStore.ForDataRoot(layout.Paths.Data);
        var expected = Expected(layout.Paths);
        store.TryRead(expected, out var missing, out var missingError).Should().BeFalse();
        missing.Should().BeNull();
        missingError.Should().Contain("No library snapshot");
        Directory.Exists(Path.GetDirectoryName(store.SnapshotPath)).Should().BeFalse();

        var observed = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var row = RichEntry();
        var snapshot = Snapshot(layout.Paths, observed, observed.AddMinutes(15), [row],
            new Dictionary<string, string> { ["old:game"] = row.GameId });
        store.Write(snapshot);

        Directory.EnumerateFiles(store.Root).Select(Path.GetFileName).Should()
            .Equal(LibraryReadModelStore.SnapshotFileName);
        store.SnapshotPath.Should().StartWith(
            Path.Combine(layout.Paths.Data, "catalog", "v1", "read-models"));
        File.Exists(layout.Paths.Store).Should().BeFalse();

        store.TryRead(expected, out var loaded, out var error).Should().BeTrue(error);
        loaded.Should().NotBeNull();
        loaded!.SchemaVersion.Should().Be(LibraryReadModelStore.CurrentSchemaVersion);
        loaded.Origin.Should().Be(LibraryReadModelPublisher.ActiveLibraryOrigin);
        loaded.Scope.Should().Be("user");
        loaded.Generation.Should().NotBeNullOrWhiteSpace();
        loaded.ObservedAt.Should().Be(observed);
        loaded.ExpiresAt.Should().Be(observed.AddMinutes(15));
        loaded.ValidationContext.ProductVersion.Should()
            .Be(ReadModelCompatibilityRules.ProductVersion());
        loaded.ValidationContext.ModuleContractVersion.Should()
            .Be(ReadModelCompatibilityRules.ModuleContractVersion());
        loaded.ValidationContext.CatalogGeneration.Should().Be("gen-1");
        loaded.ValidationContext.TrustMode.Should()
            .Be(ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths));
        loaded.Entries.Should().ContainSingle();
        var storedRow = loaded.Entries[0];
        storedRow.Id.Should().Be("eco:forest");
        storedRow.OwningStore.Should().Be("steam");
        storedRow.ExternalIdentity!.Value.Should().Be("100");
        storedRow.Targets.Single().Activity!.SessionId.Should().Be("s1");
        storedRow.Instances.Single().Facts["loader"].Should().Be("fabric");
        storedRow.Instances.Single().Metadata!.Order.Should().Be(2);
        storedRow.Facts["engine"].Should().Be("java");
        loaded.Aliases!["old:game"].Should().Be("eco:forest");

        var refreshed = snapshot with
        {
            ObservedAt = observed.AddMinutes(1),
            ExpiresAt = observed.AddMinutes(16),
            Generation = "gen-2",
        };
        store.Write(refreshed);
        store.TryRead(expected, out var updated, out error).Should().BeTrue(error);
        updated!.Generation.Should().Be("gen-2");
        updated.ObservedAt.Should().Be(observed.AddMinutes(1));
        Directory.EnumerateFiles(store.Root).Select(Path.GetFileName).Should()
            .Equal(LibraryReadModelStore.SnapshotFileName);
    }

    [Fact]
    public void StoreRejectsInvalidCorruptOversizedAndTooManyRows()
    {
        using var layout = new Layout();
        var store = LibraryReadModelStore.ForDataRoot(layout.Paths.Data);
        var expected = Expected(layout.Paths);
        var observed = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var snapshot = Snapshot(layout.Paths, observed, observed.AddMinutes(15), [Entry("eco:one", "One")]);
        store.Write(snapshot);

        Action badExpiry = () => store.Write(snapshot with { ExpiresAt = snapshot.ObservedAt });
        badExpiry.Should().Throw<ArgumentException>();
        var tooMany = Enumerable.Repeat(Entry("eco:one", "One"), LibraryReadModelStore.MaximumEntries + 1)
            .ToArray();
        Action overLimit = () => store.Write(snapshot with { Entries = tooMany });
        overLimit.Should().Throw<ArgumentException>();
        store.TryRead(expected, out var intact, out _).Should().BeTrue();
        intact!.ObservedAt.Should().Be(observed);

        File.WriteAllText(store.SnapshotPath, "{ not json");
        store.TryRead(expected, out var corrupt, out var corruptError).Should().BeFalse();
        corrupt.Should().BeNull();
        corruptError.Should().Contain("corrupt");

        store.Write(snapshot);
        var incompatibleJson = File.ReadAllText(store.SnapshotPath)
            .Replace("\"schemaVersion\":1", "\"schemaVersion\":99", StringComparison.Ordinal);
        File.WriteAllText(store.SnapshotPath, incompatibleJson);
        store.TryRead(expected, out var incompatible, out var schemaError).Should().BeFalse();
        incompatible.Should().BeNull();
        schemaError.Should().Contain("schema");

        using (var stream = File.Open(store.SnapshotPath, FileMode.OpenOrCreate, FileAccess.Write))
            stream.SetLength(LibraryReadModelStore.MaximumSnapshotBytes + 1);
        store.TryRead(expected, out var oversized, out var oversizeError).Should().BeFalse();
        oversized.Should().BeNull();
        oversizeError.Should().Contain("could not be read");
    }

    [Fact]
    public void CompatibilityRejectsMismatchedScopeVersionContractTrustAndGeneration()
    {
        using var layout = new Layout();
        var store = LibraryReadModelStore.ForDataRoot(layout.Paths.Data);
        var observed = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var snapshot = Snapshot(layout.Paths, observed, observed.AddMinutes(15), [Entry("eco:one", "One")]);
        var expected = Expected(layout.Paths);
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
            ValidationContext = snapshot.ValidationContext with { TrustMode = null },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("trust mode");

        store.Write(snapshot);
        store.TryRead(expected with { CatalogGeneration = "gen-2" }, out _, out error)
            .Should().BeFalse();
        error.Should().Contain("catalog generation");

        var incompatible = PassiveLibraryReadSource.Create(
            snapshot,
            null,
            expected with { Scope = "profile:/other" },
            observed);
        incompatible.State.Kind.Should().Be(PassiveLibrarySnapshotKind.Unknown);
        incompatible.State.Snapshot.Should().BeNull();
        incompatible.State.Reason.Should().Contain("scope");
    }

    [Fact]
    public void ExpiryAgeAndFormattingAreExplicit()
    {
        var now = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var observed = now.AddMinutes(-10);
        using var layout = new Layout();
        var snapshot = Snapshot(layout.Paths, observed, now.AddMinutes(-5), []);
        LibraryReadModelStore.IsStale(snapshot, now).Should().BeTrue();
        LibraryReadModelStore.Age(snapshot, now).Should().Be(TimeSpan.FromMinutes(10));
        LibraryReadModelStore.Age(snapshot, observed.AddMinutes(-1)).Should().Be(TimeSpan.Zero);
        LibraryReadModelStore.IsStale(snapshot with
        {
            ObservedAt = now,
            ExpiresAt = now.AddMinutes(15),
        }, now).Should().BeFalse();
        StaticReadModelStore.FormatAge(TimeSpan.Zero).Should().Be("just now");
        StaticReadModelStore.FormatAge(TimeSpan.FromSeconds(30)).Should().Be("30s ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromMinutes(5)).Should().Be("5m ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromMinutes(125)).Should().Be("2h 5m ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromHours(2)).Should().Be("2h ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromDays(2) + TimeSpan.FromHours(4))
            .Should().Be("2d 4h ago");
        StaticReadModelStore.FormatAge(TimeSpan.FromDays(3)).Should().Be("3d ago");
    }

    [Fact]
    public void PublisherUpdatesSnapshotAndFailsBestEffort()
    {
        using var layout = new Layout();
        var store = LibraryReadModelStore.ForDataRoot(layout.Paths.Data);
        var clock = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var publisher = new LibraryReadModelPublisher(
            store,
            LibraryReadModelPublisher.ActiveLibraryOrigin,
            LibraryReadModelStore.ScopeFor(layout.Paths.ProfileRoot, layout.Paths.PortableRoot),
            ReadModelValidationContext.Current(
                null, ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths)),
            TimeSpan.FromMinutes(5),
            () => clock);
        var expected = Expected(layout.Paths);

        var first = Entry("eco:one", "One");
        publisher.Publish([first]).Should().BeTrue();
        store.TryRead(expected, out var snapshot, out var error).Should().BeTrue(error);
        snapshot!.ObservedAt.Should().Be(clock);
        snapshot.ExpiresAt.Should().Be(clock.AddMinutes(5));
        snapshot.Entries.Select(entry => entry.Id).Should().Equal("eco:one");
        var firstGeneration = snapshot.Generation;

        clock = clock.AddMinutes(1);
        var second = Entry("eco:two", "Two");
        publisher.Publish([first, second]).Should().BeTrue();
        store.TryRead(expected, out var updated, out error).Should().BeTrue(error);
        updated!.ObservedAt.Should().Be(clock);
        updated.ExpiresAt.Should().Be(clock.AddMinutes(5));
        updated.Entries.Select(entry => entry.Id).Should().Equal("eco:one", "eco:two");
        updated.Generation.Should().NotBe(firstGeneration);

        var blocked = Path.Combine(layout.Root, "blocked-store");
        File.WriteAllText(blocked, "not a directory");
        var failing = new LibraryReadModelPublisher(
            new LibraryReadModelStore(blocked),
            LibraryReadModelPublisher.ActiveLibraryOrigin,
            "user",
            ReadModelValidationContext.Current(
                null, ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths)),
            TimeSpan.FromMinutes(5),
            () => clock);
        failing.Publish([first]).Should().BeFalse(
            "a write fault is an optimization miss and must not throw");
    }

    [Fact]
    public async Task PassiveListFiltersSortsLimitsAndPreservesJsonShape()
    {
        using var layout = new Layout();
        var store = LibraryReadModelStore.ForDataRoot(layout.Paths.Data);
        var now = DateTimeOffset.UtcNow;
        var alpha = Entry("eco:alpha", "Alpha", sortName: "Aaa", category: "rpg",
            tag: "favorite", favorite: true, playtimeSeconds: 120, year: 2020);
        var beta = Entry("eco:beta", "Beta", sortName: "Alpha", category: "strategy",
            tag: "classic", hidden: true, playtimeSeconds: 3600, year: 2022);
        var local = Entry("demo", "Demo", gameId: "library:demo", sortName: "Beta",
            source: "local", runnerKind: "native", playtimeSeconds: 60, year: null);
        var snapshot = Snapshot(layout.Paths, now, now.AddMinutes(15), [alpha, beta, local],
            new Dictionary<string, string> { ["legacy:alpha"] = alpha.GameId });
        store.Write(snapshot);

        var all = await RunPassiveAsync(layout.Paths, now, "--json", "library", "list");
        all.Exit.Should().Be(0, all.Error);
        all.Error.Should().BeEmpty();
        using (var document = JsonDocument.Parse(all.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("payloadType").GetString().Should().Be("LibraryEntryList");
            var payload = data.GetProperty("payload");
            payload.GetProperty("total").GetInt32().Should().Be(2);
            var games = payload.GetProperty("games").EnumerateArray().ToArray();
            games.Should().HaveCount(2);
            games.Select(game => game.GetProperty("id").GetString()).Should()
                .Equal("eco:alpha", "demo");
            var row = games[0];
            foreach (var field in new[]
            {
                "id", "gameId", "name", "sortName", "year", "developer", "platform",
                "genres", "categories", "tags", "runner", "runnerKind", "profileCount",
                "launchCount", "favorite", "hidden", "ready", "summary", "lastLaunchedAt",
                "playtimeSeconds", "artworkPath", "source", "kind", "installState",
                "installDetail", "targets", "selectedTargetId", "steps", "next", "instances",
                "selectedInstanceId", "capabilities", "facts", "addedAt", "notes", "stale",
                "owningStore", "externalIdentity",
            })
            {
                row.TryGetProperty(field, out _).Should().BeTrue($"active library JSON has '{field}'");
            }
            var fields = data.GetProperty("fields").EnumerateArray()
                .Select(item => (
                    item.GetProperty("label").GetString(),
                    item.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Games", "2")).And.Contain(("Total", "2"));
        }

        var hidden = await RunPassiveAsync(layout.Paths, now, "--json", "library", "list",
            "--include-hidden");
        hidden.Exit.Should().Be(0, hidden.Error);
        using (var document = JsonDocument.Parse(hidden.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data").GetProperty("payload");
            payload.GetProperty("total").GetInt32().Should().Be(3);
            payload.GetProperty("games").EnumerateArray().Select(game => game.GetProperty("id").GetString())
                .Should().Equal("eco:alpha", "eco:beta", "demo");
        }

        var filtered = await RunPassiveAsync(layout.Paths, now, "--json", "library", "list",
            "--query", "alpha", "--favorite", "--sort", "playtime", "--descending", "--limit", "1");
        filtered.Exit.Should().Be(0, filtered.Error);
        using (var document = JsonDocument.Parse(filtered.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data").GetProperty("payload");
            payload.GetProperty("total").GetInt32().Should().Be(1);
            payload.GetProperty("games").EnumerateArray().Single()
                .GetProperty("id").GetString().Should().Be("eco:alpha");
        }

        var invalidLimit = await RunPassiveAsync(layout.Paths, now, "--json", "library", "list",
            "--limit", "0");
        invalidLimit.Exit.Should().NotBe(0);
        invalidLimit.Output.Should().Contain("library.invalid");
        var invalidSort = await RunPassiveAsync(layout.Paths, now, "--json", "library", "list",
            "--sort", "nope");
        invalidSort.Exit.Should().NotBe(0);
        invalidSort.Output.Should().Contain("library.invalid");
    }

    [Fact]
    public async Task PassiveShowReadsExactEntryAliasAndRefusalShapes()
    {
        using var layout = new Layout();
        var store = LibraryReadModelStore.ForDataRoot(layout.Paths.Data);
        var now = DateTimeOffset.UtcNow;
        var alpha = RichEntry();
        var local = Entry("demo", "Demo", gameId: "library:demo", source: "local");
        store.Write(Snapshot(layout.Paths, now, now.AddMinutes(15), [alpha, local],
            new Dictionary<string, string> { ["old:alpha"] = alpha.GameId }));

        var show = await RunPassiveAsync(layout.Paths, now, "--json", "library", "show", "eco:forest");
        show.Exit.Should().Be(0, show.Error);
        using (var document = JsonDocument.Parse(show.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("payloadType").GetString().Should().Be("LibraryEntryDetail");
            var entry = data.GetProperty("payload").GetProperty("entry");
            entry.GetProperty("id").GetString().Should().Be("eco:forest");
            entry.GetProperty("owningStore").GetString().Should().Be("steam");
            entry.GetProperty("externalIdentity").GetProperty("value").GetString().Should().Be("100");
            entry.GetProperty("targets").EnumerateArray().Single()
                .GetProperty("activity").GetProperty("sessionId").GetString().Should().Be("s1");
            var fields = data.GetProperty("fields").EnumerateArray()
                .Select(item => (
                    item.GetProperty("label").GetString(),
                    item.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Id", "eco:forest")).And.Contain(("Ready", "yes"));
        }

        var shortId = await RunPassiveAsync(layout.Paths, now, "--json", "library", "show", "demo");
        shortId.Exit.Should().Be(0, shortId.Error);
        shortId.Output.Should().Contain("\"id\":\"demo\"");
        var fullId = await RunPassiveAsync(layout.Paths, now, "--json", "library", "show",
            "library:demo");
        fullId.Exit.Should().Be(0, fullId.Error);
        fullId.Output.Should().Contain("\"gameId\":\"library:demo\"");
        var alias = await RunPassiveAsync(layout.Paths, now, "--json", "library", "show", "old:alpha");
        alias.Exit.Should().Be(0, alias.Error);
        alias.Output.Should().Contain("\"id\":\"eco:forest\"");

        var missing = await RunPassiveAsync(layout.Paths, now, "--json", "library", "show", "nope");
        missing.Exit.Should().NotBe(0);
        missing.Output.Should().Contain("No library entry matches");
    }

    [Fact]
    public async Task PassiveStaleAndUnknownMarkAgeAndCreateNoProductState()
    {
        using var layout = new Layout();
        var store = LibraryReadModelStore.ForDataRoot(layout.Paths.Data);
        var now = DateTimeOffset.UtcNow;
        var snapshot = Snapshot(layout.Paths, now.AddMinutes(-10), now.AddMinutes(-5),
            [Entry("eco:forest", "Forest")]);
        store.Write(snapshot);
        var before = File.ReadAllBytes(store.SnapshotPath);

        var staleList = await RunPassiveAsync(layout.Paths, now, "--json", "library", "list");
        staleList.Exit.Should().Be(0, staleList.Error);
        using (var document = JsonDocument.Parse(staleList.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            var fields = data.GetProperty("fields").EnumerateArray()
                .Select(item => (
                    item.GetProperty("label").GetString(),
                    item.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Status", "stale"));
            fields.Should().Contain(field => field.Item1 == "Age"
                && field.Item2!.EndsWith("ago", StringComparison.Ordinal));
            data.GetProperty("payload").GetProperty("games").EnumerateArray().Single()
                .GetProperty("stale").GetBoolean().Should().BeTrue();
        }
        File.ReadAllBytes(store.SnapshotPath).Should().Equal(before);
        var staleShow = await RunPassiveAsync(layout.Paths, now, "--json", "library", "show",
            "eco:forest");
        staleShow.Exit.Should().Be(0, staleShow.Error);
        using (var document = JsonDocument.Parse(staleShow.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("payload").GetProperty("entry").GetProperty("stale")
                .GetBoolean().Should().BeTrue();
            data.GetProperty("fields").EnumerateArray()
                .Select(item => (
                    item.GetProperty("label").GetString(),
                    item.GetProperty("value").GetString()))
                .Should().Contain(("Status", "stale"));
        }

        File.WriteAllText(store.SnapshotPath, "{ corrupt");
        var corrupt = await RunPassiveAsync(layout.Paths, now, "--json", "library", "list");
        corrupt.Exit.Should().Be(0, corrupt.Error);
        using (var document = JsonDocument.Parse(corrupt.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            var fields = data.GetProperty("fields").EnumerateArray()
                .Select(item => (
                    item.GetProperty("label").GetString(),
                    item.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Status", "unknown"));
            fields.Should().Contain(("Age", "unknown"));
            fields.Should().Contain(field => field.Item1 == "Reason"
                && field.Item2!.Contains("corrupt", StringComparison.Ordinal));
            data.GetProperty("payload").GetProperty("games").GetArrayLength().Should().Be(0);
            data.GetProperty("payload").GetProperty("total").GetInt32().Should().Be(0);
        }

        using var fresh = new Layout();
        var missing = await RunPassiveAsync(fresh.Paths, now, "--json", "library", "list");
        missing.Exit.Should().Be(0, missing.Error);
        missing.Output.Should().Contain("unknown");
        missing.Output.Should().Contain("No library snapshot");
        Directory.Exists(fresh.Paths.Data).Should().BeFalse(
            "a passive read must not create the data or catalog store");
        Directory.Exists(fresh.Paths.Config).Should().BeFalse();
        Directory.Exists(fresh.Paths.Cache).Should().BeFalse();

        File.Exists(layout.Paths.Store).Should().BeFalse();
        Directory.Exists(Path.Combine(layout.Paths.Data, "user-modules")).Should().BeFalse();
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();
    }

    [Fact]
    public void MatchesListAndShowOnlyAndExcludesRefreshHelpAndWriteCommands()
    {
        PassiveLibraryRead.Matches(["library", "list"]).Should().BeTrue();
        PassiveLibraryRead.Matches(["--json", "library", "list", "--favorite", "--limit", "2"])
            .Should().BeTrue();
        PassiveLibraryRead.Matches(["--no-color", "library", "show", "demo"]).Should().BeTrue();
        PassiveLibraryRead.Matches(["--profile", "/tmp/p", "library", "list"]).Should().BeTrue();
        PassiveLibraryRead.Matches(["--root", "/tmp/r", "--query", "x", "library", "list"])
            .Should().BeTrue();
        PassiveLibraryRead.MatchesLibraryList(["library", "list"]).Should().BeTrue();
        PassiveLibraryRead.MatchesLibraryShow(["library", "show", "demo"]).Should().BeTrue();

        PassiveLibraryRead.Matches(["library", "organize", "demo", "--favorite"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "play", "demo"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "running"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "sessions"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "stop", "demo", "--yes"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "list", "--refresh"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["--json", "library", "show", "demo", "--refresh"]).Should()
            .BeFalse();
        PassiveLibraryRead.Matches(["library", "list", "--help"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "show", "demo", "-h"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "list", "--version"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "show"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library", "list", "extra"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["library"]).Should().BeFalse();
        PassiveLibraryRead.Matches(["--", "library", "list"]).Should().BeFalse();
    }

    private static LibraryReadModelEntryView RichEntry() =>
        new(
            "eco:forest",
            "eco:forest",
            "Forest",
            "Forest",
            2024,
            "Studio",
            "PC",
            ["sim"],
            ["survival"],
            ["favorite"],
            "java",
            "java",
            1,
            3,
            true,
            false,
            true,
            "all set",
            new DateTimeOffset(2026, 6, 30, 12, 0, 0, TimeSpan.Zero),
            5400,
            "/tmp/art.png",
            "module",
            "game",
            "installed",
            "manifest complete",
            [
                new LibraryReadModelTargetView(
                    "inst:one", "Survival", "instance", "isolated", "1.21", 2,
                    true, true, "detail", ["launch"],
                    new Dictionary<string, string> { ["target"] = "fact" })
                {
                    Activity = new LauncherInstanceActivity(
                        true, "s1", new DateTimeOffset(2026, 6, 30, 11, 0, 0, TimeSpan.Zero),
                        120, new DateTimeOffset(2026, 6, 30, 11, 2, 0, TimeSpan.Zero)),
                },
            ],
            "inst:one",
            [new LibraryReadModelStepView("Setup", true, "rl fire")],
            "rl fire",
            [
                new LauncherInstanceView(
                    "inst:one", "Survival", "eco:forest", "1.21", true, true, false, "acc")
                {
                    Facts = new Dictionary<string, string> { ["loader"] = "fabric" },
                    Activity = new LauncherInstanceActivity(
                        true, "s1", new DateTimeOffset(2026, 6, 30, 11, 0, 0, TimeSpan.Zero),
                        120, new DateTimeOffset(2026, 6, 30, 11, 2, 0, TimeSpan.Zero)),
                    Metadata = new LauncherInstanceMetadata(
                        "desc", 2, new Dictionary<string, string> { ["KEY"] = "VALUE" }),
                },
            ],
            "inst:one",
            ["instances", "launch"],
            new Dictionary<string, string> { ["engine"] = "java" },
            new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            "notes",
            false)
        {
            OwningStore = "steam",
            ExternalIdentity = new GameExternalIdentity("store-app", "100"),
        };

    private static LibraryReadModelEntryView Entry(
        string id,
        string name,
        string? gameId = null,
        string? sortName = null,
        string? category = null,
        string? tag = null,
        bool favorite = false,
        bool hidden = false,
        string source = "module",
        string runnerKind = "native",
        long playtimeSeconds = 0,
        int? year = null) =>
        new(
            id,
            gameId ?? id,
            name,
            sortName,
            year,
            null,
            null,
            [],
            category is null ? [] : [category],
            tag is null ? [] : [tag],
            "native",
            runnerKind,
            1,
            0,
            favorite,
            hidden,
            true,
            "ready",
            null,
            playtimeSeconds,
            null,
            source,
            source == "local" ? "local" : "game",
            "installed",
            null,
            [new LibraryReadModelTargetView(
                "main", name, "instance", "none", null, 0, false, true, null, [], new Dictionary<string, string>())],
            null,
            [],
            "rl play",
            [new LauncherInstanceView("main", name, gameId ?? id, null, true, true, false, null)],
            null,
            [],
            new Dictionary<string, string>());

    private static LibraryReadModelSnapshot Snapshot(
        ProductPaths paths,
        DateTimeOffset observed,
        DateTimeOffset expires,
        IReadOnlyList<LibraryReadModelEntryView> entries,
        IReadOnlyDictionary<string, string>? aliases = null) =>
        new(
            LibraryReadModelStore.CurrentSchemaVersion,
            LibraryReadModelPublisher.ActiveLibraryOrigin,
            LibraryReadModelStore.ScopeFor(paths.ProfileRoot, paths.PortableRoot),
            "gen-test",
            observed,
            expires,
            ReadModelValidationContext.Current(
                "gen-1", ReadModelCompatibilityContext.CurrentTrustMode(paths)),
            entries,
            aliases);

    private static ReadModelCompatibility Expected(ProductPaths paths) =>
        ReadModelCompatibilityContext.ForProfile(
            paths, catalogGeneration: null, requireCatalogGeneration: false);

    private static Task<Captured> RunPassiveAsync(
        ProductPaths paths,
        DateTimeOffset now,
        params string[] args) =>
        CaptureAsync(() => PassiveHost.RunAsync(args, paths, Version, now));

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

    private sealed record Captured(int Exit, string Output, string Error);

    private sealed class Layout : IDisposable
    {
        internal Layout()
        {
            Root = Directory.CreateTempSubdirectory("rook-passive-library-").FullName;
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
