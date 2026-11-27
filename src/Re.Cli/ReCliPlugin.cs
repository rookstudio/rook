using Re.Abi;
using Re.Application.Inspection;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Application.Snapshotting;
using Re.Cli.Commands;
using Re.Host;
using Re.Kernel;

namespace Re.Cli;

/// <summary>The built-in CLI plugin: registers the platform's own commands through the same
/// <see cref="IPluginBuilder.AddCommand{TCommand,TIn,TOut}"/> a third-party plugin uses, so
/// built-ins are indistinguishable to the host.</summary>
public sealed class ReCliPlugin : IPlugin
{
    /// <summary>Identity of the built-in CLI plugin; the source of every built-in command.</summary>
    public static readonly PluginId PluginId = new("re.cli");

    private readonly PluginHost _host;
    private readonly GameContextResolver _context;
    private readonly KernelWorkspace? _workspace;
    private readonly IFetcher? _fetcher;

    /// <summary>Creates the plugin over the given host and context resolver, with the kernel
    /// commands finding their own workspace and transport.</summary>
    public ReCliPlugin(PluginHost host, GameContextResolver context)
        : this(host, context, null, null)
    {
    }

    /// <summary>Creates the plugin over substituted kernel surroundings. Where the world lives and
    /// how bytes come from outside are a deployment's decisions, not a command's: a command that
    /// reaches for <see cref="KernelWorkspace.Default"/> on its own can only ever be run against
    /// this machine's real data directory.</summary>
    /// <param name="host">The host the commands dispatch through.</param>
    /// <param name="context">The game-context resolver.</param>
    /// <param name="workspace">Where the journal, world and store live; null uses the default.</param>
    /// <param name="fetcher">How bytes come from outside; null lets each command own one.</param>
    public ReCliPlugin(
        PluginHost host,
        GameContextResolver context,
        KernelWorkspace? workspace,
        IFetcher? fetcher)
    {
        _host = host;
        _context = context;
        _workspace = workspace;
        _fetcher = fetcher;
    }

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<GameContextResolver>(_ => _context);
        builder.Export<PluginHost>(_ => _host);
        builder.Export<ReconciliationWorkflow>(_ =>
            new ReconciliationWorkflow(_host, _workspace, _fetcher));
        builder.Export<LaunchWorkflow>(_ => new LaunchWorkflow(_host, _workspace));
        builder.Export<SnapshotWorkflow>(_ => new SnapshotWorkflow(_host));
        builder.Export<PresentationWorkflow>(_ => new PresentationWorkflow(_host));
        builder.Export<EnumerationWorkflow>(_ => new EnumerationWorkflow(_host));
        builder.Export<ContainmentWorkflow>(_ => new ContainmentWorkflow(_host));

        // Backs the --kind completers on the kernel plan/launch surfaces: it reads the host's live
        // subject-kind registry, so Tab offers only the kinds a verb can route to, never a network.
        builder.Export<IKindListing>(_ => new HostKindListing(_host));

        // Exported only when chosen: an absent registration leaves each command's optional
        // parameter at its default, which is exactly what a plain deployment wants.
        if (_workspace is not null)
            builder.Export<KernelWorkspace>(_ => _workspace);
        if (_fetcher is not null)
            builder.Export<IFetcher>(_ => _fetcher);

        builder.AddCommand<GameShowCommand, GameShowInput, GameShowOutput>();
        builder.AddCommand<GameSelectCommand, GameSelectInput, GameSelectOutput>();
        builder.AddCommand<PluginListCommand, PluginListInput, PluginListOutput>();

        // The kernel commands ride the same dispatcher as every other command — no private route to
        // the convergence engine.
        builder.AddCommand<PlanShowCommand, PlanShowInput, PlanShowOutput>();
        builder.AddCommand<PlanApplyCommand, PlanApplyInput, PlanApplyOutput>();
        builder.AddCommand<LaunchCommand, LaunchInput, LaunchOutput>();
        builder.AddCommand<SnapshotDescribeCommand, SnapshotDescribeInput, SnapshotDescribeOutput>();
        builder.AddCommand<PresentCommand, PresentInput, PresentOutput>();
        builder.AddCommand<EnumerateCommand, EnumerateInput, EnumerateOutput>();
        builder.AddCommand<ContainCommand, ContainInput, ContainOutput>();
        builder.AddCommand<KindsCommand, KindsInput, KindsOutput>();
        builder.AddCommand<JournalShowCommand, JournalShowInput, JournalShowOutput>();
        builder.AddCommand<KernelRecoverCommand, KernelRecoverInput, KernelRecoverOutput>();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}