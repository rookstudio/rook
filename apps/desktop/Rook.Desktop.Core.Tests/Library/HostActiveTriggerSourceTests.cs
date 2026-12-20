using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

public sealed class HostActiveTriggerSourceTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Refresh_reads_host_snapshot_passes_refresh_flag_and_replaces_immutable_set()
    {
        var calls = new List<(bool Refresh, CancellationToken Token)>();
        var response = new ApplicationInstallTriggerSnapshot(
            ["app-installed:discord", "app-installed:steam"],
            At,
            FromCache: false);
        var api = new ScriptedApplicationApi
        {
            QueryApplicationInstallTriggers = (refresh, ct) =>
            {
                calls.Add((refresh, ct));
                return Task.FromResult(response);
            },
        };
        var source = new HostActiveTriggerSource(api);

        source.GetActiveTriggers().Should().BeEmpty();

        var first = await source.RefreshAsync();

        first.Should().BeSameAs(response);
        calls.Should().ContainSingle().Which.Refresh.Should().BeFalse();
        var initialSet = source.GetActiveTriggers();
        initialSet.Should().BeEquivalentTo(["app-installed:discord", "app-installed:steam"]);

        var updated = new ApplicationInstallTriggerSnapshot(
            ["app-installed:epic"],
            At.AddMinutes(1),
            FromCache: true);
        api.QueryApplicationInstallTriggers = (refresh, ct) =>
        {
            calls.Add((refresh, ct));
            return Task.FromResult(updated);
        };

        var second = await source.RefreshAsync(refresh: true);

        second.Should().BeSameAs(updated);
        calls.Should().HaveCount(2);
        calls[1].Refresh.Should().BeTrue();
        source.GetActiveTriggers().Should().BeEquivalentTo(["app-installed:epic"]);
        initialSet.Should().BeEquivalentTo(
            ["app-installed:discord", "app-installed:steam"],
            "the previously read snapshot is immutable");
    }

    [Fact]
    public async Task Refresh_failures_and_cancellation_propagate_without_fabricating_triggers()
    {
        var response = new ApplicationInstallTriggerSnapshot(
            ["app-installed:steam"],
            At,
            FromCache: false);
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            QueryApplicationInstallTriggers = (_, _) =>
            {
                calls++;
                return Task.FromResult(response);
            },
        };
        var source = new HostActiveTriggerSource(api);
        await source.RefreshAsync();

        var failure = new ApiException(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "triggers unavailable",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "application-triggers",
            }));
        api.QueryApplicationInstallTriggers = (_, _) => Task.FromException<ApplicationInstallTriggerSnapshot>(failure);
        var failed = () => source.RefreshAsync();

        (await failed.Should().ThrowAsync<ApiException>()).Which.Should().BeSameAs(failure);
        source.GetActiveTriggers().Should().BeEquivalentTo(["app-installed:steam"]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = () => source.RefreshAsync(ct: cts.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        source.GetActiveTriggers().Should().BeEquivalentTo(["app-installed:steam"]);
        calls.Should().Be(1);

        var cancelledApi = new ScriptedApplicationApi
        {
            QueryApplicationInstallTriggers = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(response);
            },
        };
        using var secondCts = new CancellationTokenSource();
        secondCts.Cancel();
        var second = new HostActiveTriggerSource(cancelledApi);
        var before = () => second.RefreshAsync(ct: secondCts.Token);
        await before.Should().ThrowAsync<OperationCanceledException>();
        second.GetActiveTriggers().Should().BeEmpty();
    }

    [Fact]
    public async Task Refreshed_host_triggers_drive_library_suggestions_and_keep_last_snapshot_on_error()
    {
        var script = new ScriptedLibraryApi(
            [],
            [],
            [
                LibraryTestData.GameOffer("steam-game", triggers: ["app-installed:steam"]),
                LibraryTestData.GameOffer("discord-game", triggers: ["app-installed:discord"]),
            ]);
        var hostTriggers = new[] { "app-installed:steam" };
        var hostError = false;
        var refreshCalls = new List<bool>();
        script.Api.QueryApplicationInstallTriggers = (refresh, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            refreshCalls.Add(refresh);
            if (hostError)
            {
                return Task.FromException<ApplicationInstallTriggerSnapshot>(
                    new ApiException(new ApiError(
                        ApiErrorCodes.CapabilityUnavailable,
                        "triggers unavailable")));
            }
            return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                hostTriggers,
                At,
                FromCache: false));
        };
        var source = new HostActiveTriggerSource(script.Api);
        using var library = new LibraryViewModel(
            script.Api,
            activeTriggerSource: source);

        await source.RefreshAsync();
        await library.EnsureLoadedAsync();

        library.ActiveTriggers.Should().Equal("app-installed:steam");
        library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .Suggested.Should().BeTrue();
        library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .MatchedTriggers.Should().Equal("app-installed:steam");
        library.AvailableGames.Single(row => row.OfferId == "discord-game")
            .Suggested.Should().BeFalse();

        hostTriggers = ["app-installed:discord"];
        await source.RefreshAsync(refresh: true);
        library.RefreshTriggers();

        library.ActiveTriggers.Should().Equal("app-installed:discord");
        library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .Suggested.Should().BeFalse();
        library.AvailableGames.Single(row => row.OfferId == "discord-game")
            .Suggested.Should().BeTrue();
        library.AvailableGames.Single(row => row.OfferId == "discord-game")
            .MatchedTriggers.Should().Equal("app-installed:discord");

        hostError = true;
        var failed = () => source.RefreshAsync(refresh: true);
        await failed.Should().ThrowAsync<ApiException>();
        library.RefreshTriggers();

        library.ActiveTriggers.Should().Equal("app-installed:discord");
        library.AvailableGames.Single(row => row.OfferId == "discord-game")
            .Suggested.Should().BeTrue(
                "a failed host refresh must not fabricate active triggers");
        refreshCalls.Should().Equal(false, true, true);
    }
}
