using System.Text.Json;
using FluentAssertions;
using Re.Application.ContentUpdates;
using Re.Product;

namespace Re.Application.Tests.Updates;

public sealed class UpdateWorkflowTests
{
    [Fact]
    public async Task PolicyRoundTripAndWindowControlDue()
    {
        var settings = new FakeSettings { [ContentUpdateSettingKeys.MaxConcurrency] = "2" };
        var game = new FakeUpdate("eco:test");
        var registry = Registry(game);
        var atNight = new FixedTime(new DateTimeOffset(2026, 12, 7, 3, 0, 0, TimeSpan.Zero));
        var workflow = new ContentUpdateWorkflow(registry, settings, atNight);

        var policy = await workflow.SetPolicyAsync(
            game.GameId, new ContentUpdatePolicy(ContentUpdateModes.Always, "02:00", "06:00"));

        policy.Should().Be(new ContentUpdatePolicy(ContentUpdateModes.Always, "02:00", "06:00"));
        (await workflow.GetPolicyAsync("eco:test")).Should().Be(policy);
        (await workflow.ListAsync(check: false)).Single().Due.Should().BeTrue();

        var daytime = new ContentUpdateWorkflow(
            registry, settings, new FixedTime(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
        (await daytime.ListAsync(check: false)).Single().Due.Should().BeFalse();
        (await daytime.GetMaxConcurrencyAsync()).Should().Be(2);
    }

    [Fact]
    public async Task InvalidPolicyAndConfirmationAreStableRefusals()
    {
        var workflow = new ContentUpdateWorkflow(
            Registry(new FakeUpdate("eco:test")), new FakeSettings());

        var invalidMode = await FluentActions.Awaiting(() =>
                workflow.SetPolicyAsync(
                    "eco:test", new ContentUpdatePolicy("sometimes")))
            .Should().ThrowAsync<ContentUpdateException>();
        invalidMode.Which.Code.Should().Be(ContentUpdateErrorCodes.InvalidPolicy);

        var incompleteWindow = await FluentActions.Awaiting(() =>
                workflow.SetPolicyAsync(
                    "eco:test", new ContentUpdatePolicy(ContentUpdateModes.Always, "02:00")))
            .Should().ThrowAsync<ContentUpdateException>();
        incompleteWindow.Which.Code.Should().Be(ContentUpdateErrorCodes.InvalidPolicy);

        var unconfirmed = await FluentActions.Awaiting(() =>
                workflow.ApplyAsync("eco:test"))
            .Should().ThrowAsync<ContentUpdateException>();
        unconfirmed.Which.Code.Should().Be(ContentUpdateErrorCodes.ConfirmationRequired);
    }

    [Fact]
    public async Task RepeatedChecksUseTheDurableCacheAndRefreshOrApplyBypassIt()
    {
        var settings = new FakeSettings();
        var game = new FakeUpdate("eco:test");
        var workflow = new ContentUpdateWorkflow(
            Registry(game),
            settings,
            new FixedTime(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));

        await workflow.ListAsync(check: true);
        game.Checks.Should().Be(1);
        await workflow.ListAsync(check: true);
        game.Checks.Should().Be(1, "a five-minute cached answer is still evidence");

        await workflow.ListAsync(check: true, refresh: true);
        game.Checks.Should().Be(2);

        await workflow.ApplyAsync("eco:test", confirmed: true);
        await workflow.ListAsync(check: true);
        game.Checks.Should().Be(3, "an apply invalidates the cached pre-apply answer");
    }

    [Fact]
    public async Task AMalformedCheckCacheIsDiscardedInsteadOfRefusing()
    {
        var settings = new FakeSettings
        {
            [ContentUpdateSettingKeys.CheckCache] = "{not-json",
        };
        var game = new FakeUpdate("eco:test");
        var workflow = new ContentUpdateWorkflow(Registry(game), settings);

        var rows = await workflow.ListAsync(check: true);

        rows.Should().ContainSingle();
        game.Checks.Should().Be(1);
    }

    [Fact]
    public async Task ExpiredCheckCacheEntriesAreDroppedOnReadAndNotPersisted()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var game = new FakeUpdate("eco:test");
        var settings = new FakeSettings
        {
            [ContentUpdateSettingKeys.CheckCache] = JsonSerializer.Serialize(
                new Dictionary<string, object>
                {
                    ["eco:test\0"] = CacheEntry(now.AddMinutes(-1), "eco:test", available: true),
                    ["eco:stale\0"] = CacheEntry(now.AddMinutes(-10), "eco:stale", available: true),
                }),
        };
        var workflow = new ContentUpdateWorkflow(Registry(game), settings, new FixedTime(now));

        var cached = await workflow.ListCachedAsync();

        cached.Should().ContainSingle();
        cached[0].Available.Should().BeTrue("a fresh cached check is still evidence");
        settings.WriteCalls.Should().Be(0, "the cached query stays read-only");

        var listed = await workflow.ListAsync(check: true);

        listed.Should().ContainSingle();
        listed[0].Available.Should().BeTrue();
        game.Checks.Should().Be(0, "the fresh entry is reused without calling the adapter");
        using var stored = JsonDocument.Parse(
            await settings.ReadAsync(ContentUpdateSettingKeys.CheckCache));
        stored.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().ContainSingle().Which.Should().Be("eco:test\0");
    }

    [Fact]
    public async Task ExpiredCheckCacheEntryIsNotTrustedAndTheAdapterRunsAgain()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var game = new FakeUpdate("eco:test");
        var settings = new FakeSettings
        {
            [ContentUpdateSettingKeys.CheckCache] = JsonSerializer.Serialize(
                new Dictionary<string, object>
                {
                    ["eco:test\0"] = CacheEntry(now.AddMinutes(-6), "eco:test", available: true),
                }),
        };
        var workflow = new ContentUpdateWorkflow(Registry(game), settings, new FixedTime(now));

        var cached = await workflow.ListCachedAsync();

        cached.Should().ContainSingle();
        cached[0].Available.Should().BeFalse("an expired check is no longer trusted evidence");

        var listed = await workflow.ListAsync(check: true);

        listed.Should().ContainSingle();
        game.Checks.Should().Be(1, "the expired entry forces a fresh adapter check");
        using var stored = JsonDocument.Parse(
            await settings.ReadAsync(ContentUpdateSettingKeys.CheckCache));
        DateTimeOffset.Parse(
                stored.RootElement.GetProperty("eco:test\0")
                    .GetProperty("CheckedAtUtc")
                    .GetString()!)
            .Should().Be(now);
    }

    private static object CacheEntry(DateTimeOffset checkedAt, string gameId, bool available) =>
        new
        {
            CheckedAtUtc = checkedAt,
            Check = new
            {
                GameId = gameId,
                InstanceId = "main",
                CurrentVersion = "old",
                AvailableVersion = available ? "new" : "old",
                Available = available,
                Summary = available ? "update available" : "current",
                Changes = Array.Empty<string>(),
            },
        };

    [Fact]
    public async Task ExternalStoresAreNotSchedulable()
    {
        var game = new FakeUpdate("eco:external") { Managed = false };
        var workflow = new ContentUpdateWorkflow(Registry(game), new FakeSettings());

        var failure = await FluentActions.Awaiting(() =>
                workflow.ListAsync(check: true))
            .Should().ThrowAsync<ContentUpdateException>();
        failure.Which.Code.Should().Be(ContentUpdateErrorCodes.NotOwned);
    }

    [Fact]
    public async Task AStoreOwnedGameWithAModSurfaceIsSchedulable()
    {
        // IContentUpdate mutates content, not the install. A game whose binary Steam owns still
        // schedules its own mod updates through the same surface.
        var game = new FakeUpdate("eco:external") { Managed = false, Mods = true };
        var workflow = new ContentUpdateWorkflow(Registry(game), new FakeSettings());

        var rows = await workflow.ListAsync(check: true);

        rows.Should().ContainSingle();
        rows[0].GameId.Should().Be("eco:external");
        rows[0].Available.Should().BeFalse();
        game.Applied.Should().Be(0);
    }

    [Fact]
    public async Task LaunchGateAppliesAnAvailableUpdateAndReportsARefusalAsWarning()
    {
        var settings = new FakeSettings();
        var game = new FakeUpdate("eco:test") { Available = true };
        var workflow = new ContentUpdateWorkflow(
            Registry(game),
            settings,
            new FixedTime(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
        await workflow.SetPolicyAsync(
            game.GameId, new ContentUpdatePolicy(ContentUpdateModes.OnLaunch));

        var gate = await workflow.PrepareLaunchAsync(game.GameId, "main");

        gate.Attempted.Should().BeTrue();
        gate.Updated.Should().BeTrue();
        game.Applied.Should().Be(1);

        game.Available = true;
        game.FailApply = true;
        var failure = await workflow.PrepareLaunchAsync(game.GameId, "main");
        failure.Attempted.Should().BeTrue();
        failure.Updated.Should().BeFalse();
        failure.Warning.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ManualPolicySkipsTheLaunchGateAndRunDueOnlyUsesAutomaticModes()
    {
        var settings = new FakeSettings();
        var manual = new FakeUpdate("eco:manual");
        var always = new FakeUpdate("eco:always") { Available = true };
        var onLaunch = new FakeUpdate("eco:on-launch") { Available = true };
        var registry = Registry(manual, always, onLaunch);
        var workflow = new ContentUpdateWorkflow(
            registry,
            settings,
            new FixedTime(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
        await workflow.SetPolicyAsync(always.GameId, new ContentUpdatePolicy(ContentUpdateModes.Always));
        await workflow.SetPolicyAsync(
            onLaunch.GameId, new ContentUpdatePolicy(ContentUpdateModes.OnLaunch));

        (await workflow.PrepareLaunchAsync(manual.GameId, "main")).Attempted.Should().BeFalse();
        (await workflow.PrepareLaunchAsync(onLaunch.GameId, "main")).Updated.Should().BeTrue();

        var results = await workflow.RunDueAsync(confirmed: true);
        results.Should().ContainSingle().Which.GameId.Should().Be(always.GameId);
        always.Applied.Should().Be(1);
        onLaunch.Applied.Should().Be(1);
    }

    private static GameStatusRegistry Registry(params IContentUpdate[] games)
    {
        var registry = new GameStatusRegistry();
        foreach (var game in games)
            registry.Add((IGameStatus)game);
        return registry;
    }

    private sealed class FakeUpdate(string gameId) : IGameStatus, IContentUpdate
    {
        public string Id => gameId;
        public string DisplayName => gameId;
        public string GameId => gameId;
        public bool Managed { get; init; } = true;
        public bool Mods { get; init; }
        public bool Available { get; set; }
        public bool FailApply { get; set; }

        public bool NullCapabilities { get; init; }
        public int Applied { get; private set; }
        public int Checks { get; private set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(NullCapabilities
                ? new GameStatus(Id, DisplayName, true, "ready", []) { Capabilities = null! }
                : new GameStatus(Id, DisplayName, true, "ready", [])
                {
                    Capabilities = new GameCapabilities
                    {
                        ManagesInstall = Managed,
                        HasMods = Mods,
                    },
                });

        public Task<ContentUpdateCheck> CheckAsync(
            string? instanceId,
            CancellationToken ct = default)
        {
            Checks++;
            return Task.FromResult(new ContentUpdateCheck(
                GameId, instanceId ?? "main", "old", Available ? "new" : "old",
                Available, Available ? "update available" : "current", []));
        }

        public Task<ContentUpdateResult> ApplyAsync(
            ContentUpdateApplyRequest request,
            IProgress<ContentUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (FailApply)
                throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, "adapter failed");
            Applied++;
            return Task.FromResult(new ContentUpdateResult(
                GameId, request.InstanceId ?? "main", true, "old", "new", 1, "updated",
                ["mod:change"]));
        }
    }

    [Fact]
    public async Task ANullInspectionDoesNotHideAnotherUpdateSource()
    {
        var workflow = new ContentUpdateWorkflow(
            Registry(new NullInspectUpdate("eco:null"), new FakeUpdate("eco:valid")),
            new FakeSettings());

        var rows = await workflow.ListAsync(check: false);

        rows.Should().ContainSingle().Which.GameId.Should().Be("eco:valid");
    }

    private sealed class NullInspectUpdate(string gameId) : IGameStatus, IContentUpdate
    {
        public string Id => gameId;
        public string DisplayName => gameId;
        public string GameId => gameId;
        public bool Managed => true;
        public bool Mods => false;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult<GameStatus>(null!);

        public Task<ContentUpdateCheck> CheckAsync(
            string? instanceId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ContentUpdateResult> ApplyAsync(
            ContentUpdateApplyRequest request,
            IProgress<ContentUpdateProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task NullCapabilitiesAndNullCacheEntriesAreSkipped()
    {
        var nullCapabilities = new FakeUpdate("eco:null-cap") { NullCapabilities = true };
        var workflow = new ContentUpdateWorkflow(
            Registry(nullCapabilities), new FakeSettings());
        var skipped = await FluentActions.Awaiting(() => workflow.ListAsync(check: false))
            .Should().ThrowAsync<ContentUpdateException>();
        skipped.Which.Code.Should().Be(ContentUpdateErrorCodes.NotOwned);

        var settings = new FakeSettings
        {
            [ContentUpdateSettingKeys.CheckCache] = JsonSerializer.Serialize(
                new Dictionary<string, object?> { ["eco:test\0"] = null }),
        };
        var game = new FakeUpdate("eco:test");
        var cached = await new ContentUpdateWorkflow(Registry(game), settings)
            .ListAsync(check: true);
        cached.Should().ContainSingle();
        game.Checks.Should().Be(1);
    }

    private sealed class FakeSettings : IContentUpdatePolicySettings
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal)
        {
            [ContentUpdateSettingKeys.Policies] = "{}",
            [ContentUpdateSettingKeys.MaxConcurrency] = "1",
        };

        public int WriteCalls { get; private set; }

        public string this[string key]
        {
            set => _values[key] = value;
        }

        public Task<string> ReadAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_values.TryGetValue(key, out var value) ? value : string.Empty);

        public Task WriteAsync(string key, string value, CancellationToken ct = default)
        {
            _values[key] = value;
            WriteCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
