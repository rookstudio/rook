using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Sample.Game;

/// <summary>The complete copyable game-module example. It owns its game status (so the launcher's
/// overview lists the game without knowing it), its declared command with a typed payload, and its
/// own art. It references no launcher app, CLI or GUI assembly.</summary>
public sealed class GameModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "sample-game";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("sample", "Re.Sample.Game commands", 500),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        // Required for kind "game": the overview lists this game without the core knowing it.
        builder.AddGame(new SampleGameStatus());
        builder.AddPlugin(new PluginId("re.sample"), new GamePlugin());
    }
}

internal sealed class SampleGameStatus : IGameStatus
{
    public string Id => "eco:sample";

    public string DisplayName => "Re.Sample.Game";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "Ready to play",
            [
                new ReadinessStep("Engine found", true, null),
                new ReadinessStep("Play", true, "rl sample play"),
            ],
            "rl sample play")
        {
            Capabilities = new GameCapabilities
            {
                ContributesInstances = true,
                ManagesInstall = true,
                CanLaunch = true,
                SupervisesProcess = true,
            },
            Instances =
            [
                new LauncherInstanceView(
                    "default",
                    "Re.Sample.Game",
                    Id,
                    "0.1",
                    Selected: true,
                    Installed: true,
                    PendingInstall: false,
                    AccountId: null)
                {
                    Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["engine"] = "SampleEngine 0.1",
                        ["home"] = "~/.local/share/sample",
                    },
                },
            ],
            SelectedInstanceId = "default",
            InstallState = LauncherGameInstallState.Installed,
            InstallDetail = "local sample",
        });
}

internal sealed class GamePlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IGameOperations>(_ => new GameOperations());
        builder.AddCommand<StatusCommand, StatusInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The module's use cases; a real game would read its own install and saves here.</summary>
internal interface IGameOperations : IProductOperations;

internal sealed class GameOperations : IGameOperations
{
    public Task<ProductCommandResult> ExecuteAsync(
        string operation, object input, IExecutionContext context, CancellationToken ct)
    {
        if (operation != "sample.status")
            return Task.FromResult(ProductCommandResult.Failure($"Unknown operation '{operation}'."));

        var fields = new List<ResultField>
        {
            new("Engine", "SampleEngine 0.1"),
            new("Installed", "yes"),
            new("Next", "rl sample play"),
        };
        var view = ProductPresentation.Fetch(
            "sample @ Re.Sample.Game",
            new FetchEmblem("Re.Sample.Game", "sample"),
            [
                new FetchSection(
                    "Re.Sample.Game",
                    [
                        ProductPresentation.Fact(FetchIcon.Version, "Engine", "0.1"),
                        ProductPresentation.Fact(
                            FetchIcon.Installed, "Installed", "yes", Emphasis.Positive),
                        ProductPresentation.Fact(
                            FetchIcon.Path, "Home", "~/.local/share/sample"),
                    ]),
            ],
            "rl sample play",
            GameLogo.Art);
        return Task.FromResult<ProductCommandResult>(
            new FetchProductResult(
                true,
                fields,
                view,
                new SampleStatus("0.1", true, "rl sample play")));
    }
}

/// <summary>The status page's typed payload; its name matches the declared <c>PayloadType</c>.</summary>
internal sealed record SampleStatus(string Engine, bool Installed, string Next);

[Payload(typeof(SampleStatus))]
[Command("re.product/sample.status", Summary = "Show Re.Sample.Game status",
    Examples = new[] { "rl sample status" })]
internal sealed class StatusCommand(IGameOperations service)
    : ProductCommand<IGameOperations, StatusInput>(service, "sample.status");

internal sealed record StatusInput();

/// <summary>The game's own ASCII art; the surface draws it without knowing the game.</summary>
internal static class GameLogo
{
    public static FetchArt Art { get; } = new(
    [
        new FetchArtLine([new FetchArtRun(" ▄▄▄▄ ", "#4fc3f7")]),
        new FetchArtLine([new FetchArtRun("█    █", "#4fc3f7")]),
        new FetchArtLine([new FetchArtRun("█    █", "#29b6f6")]),
        new FetchArtLine([new FetchArtRun(" ▀▀▀▀ ", "#0288d1")]),
    ]);
}
