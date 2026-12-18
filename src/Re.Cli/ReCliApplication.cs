using System.Collections.Immutable;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.Cli.UiKit;
using Respect.CommandLine;
using RespectCommandId = Respect.CommandLine.CommandId;
using RespectDescriptor = Respect.CommandLine.CommandDescriptor;

namespace Re.Cli;

/// <summary>A root command group described by the composition that owns it, not by the CLI. An
/// installed game module can therefore add its own root without editing the surface.</summary>
public sealed record ReCliGroup(string Name, string Summary, int Rank = 0);

/// <summary>One command admitted to the CLI surface: its plugin, its declaration and the route
/// the handler is registered under.</summary>
public sealed record ReCliCommand(
    PluginId PluginId,
    Re.Abi.CommandId CommandId,
    CommandDeclaration Declaration,
    ImmutableArray<string> Path,
    RespectCommandId RespectId);

/// <summary>One command admitted to the CLI surface from a dynamic source: the source that owns
/// it, the declaration it was admitted under, the contribution registered for it and its route.</summary>
public sealed record ReCliDynamicCommand(
    IDynamicCommandSource Source,
    CommandDeclaration Declaration,
    CommandContribution Contribution,
    ImmutableArray<string> Path,
    RespectCommandId RespectId);

/// <summary>What one pass over a host admits: the commands that earned a live handler, and the
/// registration diagnostics the run must report whether or not it invokes them.</summary>
public sealed record ReCliSurface(
    ImmutableArray<ReCliCommand> Commands,
    ImmutableArray<Diagnostic> Diagnostics,
    ImmutableArray<ReCliDynamicCommand> DynamicCommands = default);

/// <summary>Builds a Respect.CommandLine application over a live <see cref="PluginHost"/>: the one
/// place a plugin surface becomes a command line, used by both the app and the test fixture.</summary>
public static class ReCliApplication
{
    /// <summary>Source the synthesized groups are attributed to — not a plugin id, so a diagnostic
    /// about one does not blame a plugin.</summary>
    private const string GroupSourceId = "re.cli.groups";

    /// <summary>The worker name for isolated module commands. The host invoker and the worker's
    /// <see cref="CommandWorker"/> share this name through Respect's process target.</summary>
    public const string IsolatedWorkerName = "rl-isolated";

    /// <summary>Separates path words in a set key; a control character, so it cannot collide with a
    /// command name.</summary>
    private const char PathKeySeparator = '\u001f';

    /// <summary>Creates an application serving every command the host's plugins declare, with
    /// handlers and shell completion wired up.</summary>
    /// <param name="host">A built host; its declarations are read once, here.</param>
    /// <param name="options">Application options, or null for the framework defaults; handlers go
    /// into the application's own registry, leaving <see cref="ApplicationOptions.Handlers"/> free
    /// for the caller.</param>
    /// <param name="groups">Root help groups declared by the composition that owns the commands;
    /// omitted groups fall back to a mechanical summary and first-seen order.</param>
    /// <param name="isolatedPluginIds">Plugins whose commands are declared here but executed by
    /// another process. Their handlers are deliberately not registered locally; the caller must
    /// supply an invoker for <see cref="ProcessInvocationTargets.For"/> using
    /// <see cref="IsolatedWorkerName"/>.</param>
    /// <param name="isolatedInvoker">The invoker that executes those commands, or null when no
    /// isolated plugins are present.</param>
    /// <param name="dynamicSources">Live command sources queried once while the surface is built;
    /// their admitted declarations join the same tree as the plugins' static commands.</param>
    /// <remarks>One module's malformed id or rejected descriptor is a diagnostic, never an
    /// exception: the rest of the surface still runs.</remarks>
    public static CommandLineApplication Create(
        PluginHost host,
        ApplicationOptions? options = null,
        IEnumerable<ReCliGroup>? groups = null,
        IReadOnlySet<string>? isolatedPluginIds = null,
        ICommandInvoker? isolatedInvoker = null,
        IReadOnlyList<IDynamicCommandSource>? dynamicSources = null) =>
        CreateWithSurface(
            host,
            out _,
            options,
            groups,
            isolatedPluginIds,
            isolatedInvoker,
            dynamicSources);

    /// <summary>Creates the application and exposes the admitted surface it was built from so a
    /// host can publish a read model without building the surface a second time.</summary>
    internal static CommandLineApplication CreateWithSurface(
        PluginHost host,
        out ReCliSurface admittedSurface,
        ApplicationOptions? options = null,
        IEnumerable<ReCliGroup>? groups = null,
        IReadOnlySet<string>? isolatedPluginIds = null,
        ICommandInvoker? isolatedInvoker = null,
        IReadOnlyList<IDynamicCommandSource>? dynamicSources = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        var built = BuildSurface(host, dynamicSources, captureContributions: true);
        var surface = built.Surface;
        admittedSurface = surface;
        var declaredGroups = (groups ?? [])
            .GroupBy(group => group.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        ApplicationOptions? effectiveOptions = options;
        if (options is not null)
        {
            effectiveOptions = options with
            {
                InitialDiagnostics = [.. options.InitialDiagnostics, .. surface.Diagnostics],
            };
        }
        else
        {
            effectiveOptions = surface.Diagnostics.IsEmpty
                ? null
                : new ApplicationOptions { InitialDiagnostics = surface.Diagnostics };
        }

        var baseOptions = effectiveOptions ?? new ApplicationOptions();
        if (baseOptions.Help.Renderer is null)
        {
            effectiveOptions = baseOptions with
            {
                Help = baseOptions.Help with { Renderer = CommandManual.Render },
            };
        }

        var app = new CommandLineApplication(new CommandRegistry(), effectiveOptions);
        if (isolatedInvoker is not null)
            app.AddInvoker(isolatedInvoker);
        var providers = new List<ICompletionProvider>();
        var routes = new List<RespectAdapter.CommandRoute>();
        var claimedIds = new HashSet<RespectCommandId>();
        var presenters = CliPresenterRegistry.CreateDefault();
        var nextActions = NextActionResolver.ForCommands(surface.Commands, surface.DynamicCommands);

        var isolatedTarget = ProcessInvocationTargets.For(IsolatedWorkerName);
        foreach (var plugin in built.Plugins)
        {
            built.Contributions.TryGetValue(plugin.Id, out var contributions);
            if (contributions is null || contributions.Count == 0)
                continue;

            if (isolatedPluginIds?.Contains(plugin.Id.Value) == true)
                contributions = [.. contributions.Select(contribution => contribution with
                    { InvocationTarget = isolatedTarget })];

            // The surface already validated each descriptor and holds the snapshot in memory;
            // registering it directly avoids a provider that re-copies target strings per build.
            app.Registry.Register(contributions);
        }

        foreach (var admission in built.StaticCommands)
        {
            var command = admission.Command;
            var route = admission.Route;
            if (isolatedPluginIds?.Contains(command.PluginId.Value) != true)
            {
                app.Handlers.Add(
                    route.Id,
                    new RespectAdapter.PluginHandler(
                        host,
                        command.PluginId,
                        command.CommandId,
                        command.Declaration,
                        admission.Binder,
                        app.Options,
                        presenters,
                        nextActions));
            }

            routes.Add(route);
            claimedIds.Add(route.Id);
        }

        foreach (var admission in built.DynamicCommands)
        {
            var command = admission.Command;
            var route = admission.Route;
            app.Registry.Register(command.Contribution);
            app.Handlers.Add(
                route.Id,
                new RespectAdapter.DynamicCommandHandler(
                    command.Source,
                    command.Declaration,
                    app.Options,
                    presenters,
                    nextActions));

            routes.Add(route);
            claimedIds.Add(route.Id);
        }

        AddCompletionProviders(host, built.StaticCommands, providers);
        AddDynamicCompletionProviders(built.DynamicCommands, providers);

        // Groups are synthesized once over all routes, not per plugin: contributions are
        // re-attributed to the provider's own SourceId, so per-plugin groups would shadow each other.
        foreach (var group in SynthesizeGroups(routes, claimedIds, declaredGroups))
        {
            app.Registry.Register(group);
            // Embedders can supply their own resolver for a group, even after creation.
            if (app.Options.Handlers is null)
                app.Handlers.Add(group.Descriptor.Id, context => ShowGroup(context, app.Options));
        }

        // Shell completion: bash/zsh/fish/powershell via `<name> completion <shell>`.
        app.AddCompletion(providers);
        return app;
    }

    /// <summary>
    /// Builds the worker side of <see cref="IsolatedWorkerName"/>: the same admitted descriptors
    /// the host routes, with handlers that execute the isolated plugins locally.
    /// </summary>
    /// <param name="host">The built host whose isolated plugin commands the worker serves.</param>
    /// <param name="isolatedPluginIds">Plugin ids whose commands execute in this worker.</param>
    /// <param name="options">Options used when rendering a handler result, or <see langword="null"/> for defaults.</param>
    /// <param name="dynamicSources">Live command sources, or <see langword="null"/> when none are admitted.</param>
    /// <returns>A worker that speaks Respect's stdio protocol for the isolated commands.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="host"/> or <paramref name="isolatedPluginIds"/> is <see langword="null"/>.</exception>
    public static CommandWorker CreateIsolatedWorker(
        PluginHost host,
        IReadOnlySet<string> isolatedPluginIds,
        ApplicationOptions? options = null,
        IReadOnlyList<IDynamicCommandSource>? dynamicSources = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(isolatedPluginIds);

        var built = BuildSurface(host, dynamicSources, captureContributions: true);
        var effectiveOptions = options ?? new ApplicationOptions();
        var commands = new List<RespectDescriptor>();
        var handlers = new CommandHandlerRegistry();
        var presenters = CliPresenterRegistry.CreateDefault();
        var nextActions = NextActionResolver.ForCommands(
            built.Surface.Commands, built.Surface.DynamicCommands);

        foreach (var admission in built.StaticCommands)
        {
            var command = admission.Command;
            if (!isolatedPluginIds.Contains(command.PluginId.Value))
                continue;

            var contribution = RespectAdapter.ToContribution(
                command.PluginId, command.Declaration, admission.Route);
            commands.Add(contribution.Descriptor);
            handlers.Add(
                admission.Route.Id,
                new RespectAdapter.PluginHandler(
                    host,
                    command.PluginId,
                    command.CommandId,
                    command.Declaration,
                    admission.Binder,
                    effectiveOptions,
                    presenters,
                    nextActions));
        }

        return new CommandWorker(commands, handlers);
    }

    /// <summary>Admits commands from the host's installed plugins: an id that does not route, a
    /// descriptor the engine rejects, or a second claim on an id leaves that declaration out with a
    /// diagnostic, and every other command stays live.</summary>
    /// <param name="host">A built host whose static declarations are read once, here.</param>
    /// <param name="dynamicSources">Live sources queried once, here; each admitted declaration
    /// follows the same route and descriptor validation as a static command.</param>
    /// <remarks>A duplicate id is left to the catalog's own <c>RCL2002</c> report; this pass only
    /// keeps the first handler so the two cannot disagree about which source executes.</remarks>
    public static ReCliSurface Surface(
        PluginHost host, IReadOnlyList<IDynamicCommandSource>? dynamicSources = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        return BuildSurface(host, dynamicSources, captureContributions: false).Surface;
    }

    /// <summary>Builds the admitted surface once and keeps the parsed routes, descriptors and
    /// per-plugin contributions when <see cref="Create"/> needs them, so handlers, registration
    /// and completion providers do not parse or validate a declaration a second time.</summary>
    private static SurfaceBuild BuildSurface(
        PluginHost host,
        IReadOnlyList<IDynamicCommandSource>? dynamicSources,
        bool captureContributions)
    {
        var commands = ImmutableArray.CreateBuilder<ReCliCommand>();
        var dynamicCommands = ImmutableArray.CreateBuilder<ReCliDynamicCommand>();
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var staticAdmissions = ImmutableArray.CreateBuilder<StaticAdmission>();
        var dynamicAdmissions = ImmutableArray.CreateBuilder<DynamicAdmission>();
        var contributionsByPlugin = new Dictionary<PluginId, IReadOnlyList<CommandContribution>>();
        var claimed = new HashSet<RespectCommandId>();
        var plugins = host.InstalledPlugins;

        foreach (var plugin in plugins)
        {
            List<CommandContribution>? pluginContributions =
                captureContributions ? [] : null;
            foreach (var commandId in host.CommandIds(plugin.Id))
            {
                var descriptor = host.CommandDescriptor(plugin.Id, commandId);

                if (!RespectAdapter.TryRoute(commandId, out var route, out var error))
                {
                    diagnostics.Add(Diagnostic.Error(
                        DiagnosticCodes.InvalidDescriptor,
                        $"plugin '{plugin.Id.Value}' declares command '{commandId.Value}', whose id is invalid: {error}",
                        commandId.Value));
                    continue;
                }

                var contribution = RespectAdapter.ToContribution(
                    plugin.Id, descriptor.Declaration, route);
                var validation = DescriptorValidator.Validate(contribution.Descriptor);
                if (!validation.IsValid)
                {
                    // Reported here, once: the command provider filters the same descriptor out,
                    // so the catalog has nothing left to report a second time.
                    diagnostics.AddRange(validation.Diagnostics);
                    continue;
                }

                if (!PluginInputBinder.TryCreate(
                        commandId,
                        descriptor.Declaration,
                        descriptor.TIn,
                        out var inputBinder,
                        out var binderError))
                {
                    diagnostics.Add(Diagnostic.Error(
                        DiagnosticCodes.InvalidDescriptor,
                        $"plugin '{plugin.Id.Value}' declares command '{commandId.Value}', whose "
                        + $"input type '{descriptor.TIn.Name}' cannot be bound: {binderError}",
                        commandId.Value));
                    continue;
                }

                pluginContributions?.Add(contribution);
                if (!claimed.Add(route.Id))
                    continue;

                var command = new ReCliCommand(
                    plugin.Id, commandId, descriptor.Declaration, route.Path, route.Id);
                commands.Add(command);
                if (captureContributions)
                    staticAdmissions.Add(new StaticAdmission(command, route, descriptor, inputBinder));
            }

            if (captureContributions)
            {
                IReadOnlyList<CommandContribution> pluginSnapshot =
                    pluginContributions is { Count: > 0 }
                        ? pluginContributions
                        : Array.Empty<CommandContribution>();
                contributionsByPlugin[plugin.Id] = pluginSnapshot;
            }
        }

        AdmitDynamicCommands(
            dynamicSources,
            claimed,
            dynamicCommands,
            diagnostics,
            captureContributions ? dynamicAdmissions : null);

        return new SurfaceBuild(
            new ReCliSurface([.. commands], [.. diagnostics], [.. dynamicCommands]),
            [.. staticAdmissions],
            [.. dynamicAdmissions],
            plugins,
            contributionsByPlugin);
    }

    /// <summary>Admits each source's declarations through the same route and descriptor checks a
    /// static command gets, in source order. A source that fails to list its commands is one
    /// diagnostic; the remaining sources and the static surface stay live.</summary>
    private static void AdmitDynamicCommands(
        IReadOnlyList<IDynamicCommandSource>? sources,
        HashSet<RespectCommandId> claimed,
        ImmutableArray<ReCliDynamicCommand>.Builder admitted,
        ImmutableArray<Diagnostic>.Builder diagnostics,
        ImmutableArray<DynamicAdmission>.Builder? admissions = null)
    {
        if (sources is null)
            return;

        foreach (var source in sources)
        {
            if (source is null)
                continue;

            IReadOnlyList<CommandDeclaration> declarations;
            try
            {
                declarations = QueryDynamicSourceAsync(ct => source.GetCommandsAsync(ct), CancellationToken.None)
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                diagnostics.Add(Diagnostic.Error(
                    DiagnosticCodes.ProviderFailed,
                    $"dynamic command source '{source.Id}' failed to list its commands: {ex.Message}",
                    source.Id));
                continue;
            }

            var sourceId = new PluginId(source.Id);
            if (declarations is null)
            {
                diagnostics.Add(Diagnostic.Error(
                    DiagnosticCodes.ProviderFailed,
                    $"dynamic command source '{source.Id}' returned no command list.",
                    source.Id));
                continue;
            }

            foreach (var declaration in declarations)
            {
                if (declaration is null || declaration.Params is null
                    || declaration.Params.Any(param => param is null))
                {
                    diagnostics.Add(Diagnostic.Error(
                        DiagnosticCodes.InvalidDescriptor,
                        $"dynamic command source '{source.Id}' returned a malformed command declaration.",
                        source.Id));
                    continue;
                }

                if (!RespectAdapter.TryRoute(declaration.Id, out var route, out var error))
                {
                    diagnostics.Add(Diagnostic.Error(
                        DiagnosticCodes.InvalidDescriptor,
                        $"dynamic command source '{source.Id}' declares command '{declaration.Id.Value}', whose id is invalid: {error}",
                        declaration.Id.Value));
                    continue;
                }

                var root = source.CommandRoot;
                if (string.IsNullOrWhiteSpace(root)
                    || !declaration.Id.Value.StartsWith(root + "/", StringComparison.Ordinal))
                {
                    diagnostics.Add(Diagnostic.Error(
                        DiagnosticCodes.InvalidDescriptor,
                        $"dynamic command source '{source.Id}' declares command '{declaration.Id.Value}' outside its command root '{root}'.",
                        declaration.Id.Value));
                    continue;
                }

                var contribution = RespectAdapter.ToContribution(sourceId, declaration, route);
                var validation = DescriptorValidator.Validate(contribution.Descriptor);
                if (!validation.IsValid)
                {
                    diagnostics.AddRange(validation.Diagnostics);
                    continue;
                }

                if (!claimed.Add(route.Id))
                {
                    // First claim wins: a static command was admitted above, or an earlier dynamic
                    // source (or earlier declaration) took this route. The loser is reported, not
                    // registered, so the catalog never has to choose between two handlers.
                    diagnostics.Add(Diagnostic.Error(
                        DiagnosticCodes.DuplicateCommandId,
                        $"dynamic command source '{source.Id}' declares command '{declaration.Id.Value}', which another command already claims; the first claim wins.",
                        declaration.Id.Value));
                    continue;
                }

                var command = new ReCliDynamicCommand(
                    source, declaration, contribution, route.Path, route.Id);
                admitted.Add(command);
                admissions?.Add(new DynamicAdmission(command, route));
            }
        }
    }

    internal static async Task<T> QueryDynamicSourceAsync<T>(
        Func<CancellationToken, ValueTask<T>> query, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        var token = deadline.Token;
        // A provider can block before returning its ValueTask. Do not let that pin the caller.
        try
        {
            return await Task.Run(async () => await query(token).ConfigureAwait(false), token)
                .WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (token.IsCancellationRequested
            && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("query exceeded the dynamic source time limit", exception);
        }
    }

    // A bare group is still a usage error. Show its actual children immediately so the
    // caller can choose a command without a second trip through --help.
    private static int ShowGroup(CommandContext context, ApplicationOptions options)
    {
        var path = string.Join(' ', context.CommandPath);
        context.Output.WriteDiagnostic(Diagnostic.Error(DiagnosticCodes.MissingSubcommand,
            $"'{path}' requires a subcommand.", context.Descriptor.Name));
        if (!context.Output.IsMachineReadable)
        {
            var request = new HelpRequest
            {
                Syntax = CommandSyntax.Create(context.Descriptor),
                InvocationPath = [options.Name, .. context.CommandPath],
            };
            var color = context.Output.SupportsColor && (options.Terminal is not null || !Console.IsErrorRedirected);
            var console = PageChrome.ConsoleFor(options.StandardError ?? Console.Error, context.Output.Width, color);
            context.Output.WriteErrorLine();
            CommandManual.Draw(
                console, HelpModel.For(request), context.Descriptor, options.Help, menuOnly: true);
        }
        return ExitCodes.UsageError;
    }

    /// <summary>Yields a navigation group for every path a command mounts under that no command
    /// of its own occupies. Without them the catalog drops the children with a stderr diagnostic; a
    /// bare group answers <c>MissingSubcommand</c> and exit 2. A group's summary and rank come from
    /// the composition that owns its commands; the CLI only supplies a mechanical fallback.</summary>
    internal static IEnumerable<CommandContribution> SynthesizeGroups(
        IReadOnlyList<RespectAdapter.CommandRoute> routes,
        IReadOnlySet<RespectCommandId> claimedIds,
        IReadOnlyDictionary<string, ReCliGroup> declaredGroups)
    {
        var occupied = routes
            .Select(route => PathKey(route.Path))
            .ToHashSet(StringComparer.Ordinal);
        var synthesized = new HashSet<string>(StringComparer.Ordinal);
        var reservedIds = new HashSet<RespectCommandId>(claimedIds);
        var groups = new List<CommandContribution>();

        foreach (var route in routes)
        {
            for (var depth = 1; depth < route.Path.Length; depth++)
            {
                var path = route.Path.Take(depth).ToArray();
                var key = PathKey(path);

                if (occupied.Contains(key) || !synthesized.Add(key))
                {
                    continue;
                }

                var name = path[^1];
                var summary = depth == 1 && declaredGroups.TryGetValue(name, out var declared)
                    ? declared.Summary
                    : GroupSummary(name);
                var id = route.Ancestor(depth);
                // Namespace/path splits can flatten to the same id. A group must never borrow
                // a real command's handler or displace that command from the catalog.
                while (!reservedIds.Add(id))
                    id = new RespectCommandId($"{GroupSourceId}.{id.Value}");

                groups.Add(new CommandContribution
                {
                    Descriptor = new RespectDescriptor
                    {
                        Id = id,
                        Name = name,
                        Summary = summary,
                    },
                    SourceId = GroupSourceId,
                    ParentPath = [.. path[..^1]],
                    Priority = CommandContribution.BuiltInPriority,
                });
            }
        }

        // Root rank is declared by the owner. Undeclared roots keep first-seen order after every
        // ranked root, so a module cannot move platform groups by accident.
        return groups
            .Select((group, index) => (group, index))
            .OrderBy(item => Rank(item.group, declaredGroups))
            .ThenBy(item => item.index)
            .Select(item => item.group);
    }

    private static int Rank(
        CommandContribution group,
        IReadOnlyDictionary<string, ReCliGroup> declaredGroups)
    {
        var root = group.ParentPath.Length > 0 ? group.ParentPath[0] : group.Descriptor.Name;
        return declaredGroups.TryGetValue(root, out var declared)
            ? declared.Rank
            : int.MaxValue;
    }

    internal static string GroupSummary(string name) =>
        $"{char.ToUpperInvariant(name[0])}{name[1..]} subcommands";

    /// <summary>Adds one provider per parameter that declares a completer, under the same key the
    /// adapter writes into that parameter's completion hint; the completer type itself is resolved
    /// by the host, not here.</summary>
    private static void AddCompletionProviders(
        PluginHost host,
        ImmutableArray<StaticAdmission> commands,
        List<ICompletionProvider> providers)
    {
        foreach (var admission in commands)
        {
            var command = admission.Command;
            foreach (var param in command.Declaration.Params)
            {
                if (string.IsNullOrEmpty(param.CompleterTypeName))
                    continue;

                providers.Add(new RespectAdapter.CompletionProviderAdapter(
                    host, command.PluginId, command.CommandId, param.Name, admission.Route.Id));
            }
        }
    }

    /// <summary>Adds one provider per dynamic parameter that declares a completer. The key is the
    /// same string the derived descriptor wrote into the parameter's completion hint.</summary>
    private static void AddDynamicCompletionProviders(
        ImmutableArray<DynamicAdmission> commands, List<ICompletionProvider> providers)
    {
        foreach (var admission in commands)
        {
            var command = admission.Command;
            foreach (var param in command.Declaration.Params)
            {
                if (string.IsNullOrEmpty(param.CompleterTypeName))
                    continue;

                providers.Add(new RespectAdapter.DynamicCompletionProvider(
                    command.Source, command.Declaration.Id, param, admission.Route.Id));
            }
        }
    }

    private sealed record StaticAdmission(
        ReCliCommand Command,
        RespectAdapter.CommandRoute Route,
        Re.Host.CommandDescriptor Descriptor,
        PluginInputBinder Binder);

    private sealed record DynamicAdmission(
        ReCliDynamicCommand Command,
        RespectAdapter.CommandRoute Route);

    private sealed record SurfaceBuild(
        ReCliSurface Surface,
        ImmutableArray<StaticAdmission> StaticCommands,
        ImmutableArray<DynamicAdmission> DynamicCommands,
        IReadOnlyList<PluginDescriptor> Plugins,
        IReadOnlyDictionary<PluginId, IReadOnlyList<CommandContribution>> Contributions);

    /// <summary>The set key for a command path: the words it is reached by, in order.</summary>
    private static string PathKey(IEnumerable<string> path) => string.Join(PathKeySeparator, path);
}
