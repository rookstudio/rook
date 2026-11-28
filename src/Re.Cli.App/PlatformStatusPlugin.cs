using Re.Abi;
using Re.Cli.Commands;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Surfaces the platform-wide first-run status: the core's one game-agnostic answer to
/// "what do I run next?". Every installed game contributes an <see cref="IEcosystemReadiness"/>
/// through its startup module; this plugin hands the collected reports to the <c>status</c>
/// command without knowing which game produced one.</summary>
internal sealed class PlatformStatusPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.platform");

    private readonly IReadOnlyList<IEcosystemReadiness> _readiness;
    private readonly IReadOnlyList<ILauncherGame> _games;

    /// <summary>Creates the status surface over every readiness and launcher-game contribution the
    /// loaded modules supplied, in load order.</summary>
    internal PlatformStatusPlugin(
        IReadOnlyList<IEcosystemReadiness> readiness,
        IReadOnlyList<ILauncherGame> games)
    {
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _games = games ?? throw new ArgumentNullException(nameof(games));
    }

    public void Configure(IPluginBuilder builder)
    {
        // The command is resolved from this plugin's own container, so its constructor dependence
        // is the same object the loader collected — no second registration path.
        builder.Export<IReadOnlyList<IEcosystemReadiness>>(_ => _readiness);
        builder.Export<IReadOnlyList<ILauncherGame>>(_ => _games);
        builder.AddCommand<PlatformStatusCommand, PlatformStatusInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
