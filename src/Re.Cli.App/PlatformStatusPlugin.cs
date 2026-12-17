using Re.LauncherHost;
using Re.Abi;
using Re.Cli.Commands;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Surfaces the platform-wide first-run status: the core's one game-agnostic answer to
/// "what do I run next?". Every installed game contributes an <see cref="IGameStatus"/> through a
/// module; the plugin reads the live <see cref="IGameStatusRegistry"/> so a card added, removed or
/// re-discovered at runtime is visible on the next read without a reload.</summary>
internal sealed class PlatformStatusPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.platform");

    private readonly IGameStatusRegistry _games;
    private readonly IPlayStats? _stats;
    private readonly PlatformStatusReadModelPublisher? _snapshotPublisher;

    /// <summary>Creates the status surface over the composition's live game registry. When a
    /// snapshot publisher is supplied, each live read records its observations as a side effect;
    /// the snapshot is never read by this active path and never used as launch/apply authority.</summary>
    internal PlatformStatusPlugin(
        IGameStatusRegistry games,
        IPlayStats? stats = null,
        PlatformStatusReadModelPublisher? snapshotPublisher = null)
    {
        _games = games ?? throw new ArgumentNullException(nameof(games));
        _stats = stats;
        _snapshotPublisher = snapshotPublisher;
    }

    public void Configure(IPluginBuilder builder)
    {
        // The command is resolved from this plugin's own container, so its constructor dependence
        // is the same registry the loader seeded — no second registration path.
        builder.Export(_ => _snapshotPublisher is null
            ? new PlatformStatusSource(_games, _stats)
            : PlatformStatusReadCapture.CreateSource(_games, _stats, _snapshotPublisher));
        builder.AddCommand<PlatformStatusCommand, PlatformStatusInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
