using Re.Abi;
using Re.Cli.Commands;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Surfaces the platform-wide first-run status: the core's one game-agnostic answer to
/// "what do I run next?". Every installed game contributes an <see cref="IGameStatus"/> through
/// its startup module; this plugin hands the collected statuses to the <c>status</c> command
/// without knowing which game produced one.</summary>
internal sealed class PlatformStatusPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.platform");

    private readonly IReadOnlyList<IGameStatus> _games;
    private readonly IPlayStats? _stats;

    /// <summary>Creates the status surface over every game contribution the loaded modules
    /// supplied, in load order.</summary>
    internal PlatformStatusPlugin(IReadOnlyList<IGameStatus> games, IPlayStats? stats = null)
    {
        _games = games ?? throw new ArgumentNullException(nameof(games));
        _stats = stats;
    }

    public void Configure(IPluginBuilder builder)
    {
        // The command is resolved from this plugin's own container, so its constructor dependence
        // is the same object the loader collected — no second registration path.
        builder.Export(_ => new PlatformStatusSource(_games, _stats));
        builder.AddCommand<PlatformStatusCommand, PlatformStatusInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
