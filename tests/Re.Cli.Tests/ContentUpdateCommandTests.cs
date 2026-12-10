using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.ContentUpdates;
using Re.Cli.App;
using Re.Kernel;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>The content-update surface reads one policy store and discovers IContentUpdate from the
/// same game registration. A store-owned game appears only when it also declares a mod surface,
/// because the capability mutates content and never the install.</summary>
public sealed class ContentUpdateCommandTests
{
    [Fact]
    public async Task ListPolicyAndApplyUseTheSharedWorkflow()
    {
        var games = new GameStatusRegistry();
        var game = new FakeUpdate();
        games.Add(game);
        var workflow = new ContentUpdateWorkflow(games, new FakeSettings());
        var operations = new UpdatePolicyProductOperations(
            new UpdatePolicyProductPluginService(workflow));
        var context = new NoContext();

        var listed = await operations.ExecuteAsync(
            "content.update.list", new ContentUpdateListInput(Check: true), context, CancellationToken.None);
        listed.Succeeded.Should().BeTrue();
        listed.Payload.Should().BeOfType<LauncherContentUpdateList>()
            .Which.Updates.Should().ContainSingle(row => row.GameId == "eco:test");

        var policy = await operations.ExecuteAsync(
            "content.update.policy",
            new ContentUpdatePolicyInput("eco:test", ContentUpdateModes.OnLaunch, "02:00-06:00"),
            context, CancellationToken.None);
        policy.Succeeded.Should().BeTrue();

        var refused = await operations.ExecuteAsync(
            "content.update.apply", new ContentUpdateApplyInput("eco:test"), context, CancellationToken.None);
        refused.Succeeded.Should().BeFalse();
        refused.Error!.Code.Should().Be(ContentUpdateErrorCodes.ConfirmationRequired);

        var applied = await operations.ExecuteAsync(
            "content.update.apply", new ContentUpdateApplyInput("eco:test", Confirmed: true),
            context, CancellationToken.None);
        applied.Succeeded.Should().BeTrue();
        applied.Payload.Should().BeOfType<LauncherContentUpdateApplyView>()
            .Which.Updated.Should().BeTrue();
        game.Applied.Should().Be(1);
    }

    private sealed class FakeUpdate : IGameStatus, IContentUpdate
    {
        public string Id => "eco:test";
        public string DisplayName => "Test";
        public string GameId => Id;
        public int Applied { get; private set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", [])
            {
                Capabilities = new GameCapabilities { ManagesInstall = true },
            });

        public Task<ContentUpdateCheck> CheckAsync(
            string? instanceId,
            CancellationToken ct = default) =>
            Task.FromResult(new ContentUpdateCheck(
                GameId, instanceId, "old", "new", true, "update available", ["mod:change"]));

        public Task<ContentUpdateResult> ApplyAsync(
            ContentUpdateApplyRequest request,
            IProgress<ContentUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            Applied++;
            return Task.FromResult(new ContentUpdateResult(
                GameId, request.InstanceId, true, "old", "new", 1, "updated", ["mod:change"]));
        }
    }

    private sealed class FakeSettings : IContentUpdatePolicySettings
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal)
        {
            [ContentUpdateSettingKeys.Policies] = "{}",
            [ContentUpdateSettingKeys.MaxConcurrency] = "1",
        };

        public Task<string> ReadAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_values.TryGetValue(key, out var value) ? value : string.Empty);

        public Task WriteAsync(string key, string value, CancellationToken ct = default)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
