using Re.Abi;
using Re.Cli;
using Re.Contracts.Commands;
using Re.Product;
using Respect.CommandLine;
using RespectCommandId = Respect.CommandLine.CommandId;

namespace Re.LauncherHost;

/// <summary>The non-command roots the launcher renders with the manual: game roots for home help
/// grouping, the module count shown on the landing page and the command roots that carry admitted
/// dynamic commands (help for those falls through to the active composition).</summary>
internal sealed record CommandSurfaceRoots(
    IReadOnlyList<string> GameCommandRoots,
    int LoadedModuleCount,
    IReadOnlyList<string> DynamicCommandRoots);

/// <summary>One root group summary and rank declared by the composition.</summary>
internal sealed record CommandSurfaceGroup(
    string Name,
    string Summary,
    int Rank);

/// <summary>One admitted static command: its source identity and its data-only declaration. No
/// handler, CLR type or load context is part of it.</summary>
internal sealed record CommandSurfaceCommand(
    string SourceId,
    CommandDeclaration Declaration);

/// <summary>A host-owned observation of the static command surface. It carries origin, scope,
/// generation, observation time and validation context beside the declarations and group/root
/// metadata the launcher manual renders. It is never authority for invocation or routing a live
/// command.</summary>
internal sealed record CommandSurfaceSnapshot(
    int SchemaVersion,
    string Origin,
    string Scope,
    string Generation,
    DateTimeOffset ObservedAt,
    ReadModelValidationContext ValidationContext,
    CommandSurfaceRoots Roots,
    IReadOnlyList<CommandSurfaceGroup> Groups,
    IReadOnlyList<CommandSurfaceCommand> Commands);

/// <summary>Reconstructs a minimal help application from stored declarations and groups and
/// renders it through the same manual, guide and JSON help paths the active launcher uses. It
/// registers no handlers, providers, host or module code.</summary>
internal static class CommandSurfaceReadModel
{
    /// <summary>Whether the request asks for help rather than running a command. A command's own
    /// short <c>-h</c> spelling shadows the global help alias; tokens after <c>--</c> are always
    /// literal input.</summary>
    internal static bool IsHelpRequest(
        IReadOnlyList<string> remaining, CommandSurfaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(snapshot);
        var positionals = new List<string>(4);
        foreach (var token in remaining)
        {
            if (string.Equals(token, "--", StringComparison.Ordinal))
                return false;
            if (string.Equals(token, "--help", StringComparison.Ordinal))
                return true;
            if (string.Equals(token, "-h", StringComparison.Ordinal))
            {
                if (!ShortHelpShadowed(positionals, snapshot))
                    return true;
                continue;
            }
            if (token.Length == 0 || token[0] == '-')
                continue;
            positionals.Add(token);
        }
        return false;
    }

    /// <summary>True when the stored static snapshot cannot answer for the request because an
    /// admitted dynamic source contributes commands under the requested root (or to root help).
    /// The caller falls through to the active composition, which queries the live sources.</summary>
    internal static bool RequiresActiveFallback(
        IReadOnlyList<string> remaining, CommandSurfaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Roots.DynamicCommandRoots.Count == 0)
            return false;
        string? root = null;
        foreach (var token in remaining)
        {
            if (string.Equals(token, "--", StringComparison.Ordinal))
                break;
            if (token.Length == 0 || token[0] == '-')
                continue;
            root = token;
            break;
        }
        return root is null
            || snapshot.Roots.DynamicCommandRoots.Contains(root, StringComparer.Ordinal);
    }

    /// <summary>Builds the passive help application from stored data alone. Declarations become
    /// the same Respect contributions and synthesized groups the active composition would create;
    /// the framework completion surface is registered by the same extension the active app uses.</summary>
    internal static CommandLineApplication CreateApplication(
        CommandSurfaceSnapshot snapshot, string version)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var gameRoots = snapshot.Roots.GameCommandRoots.ToHashSet(StringComparer.Ordinal);
        var app = new CommandLineApplication(
            new CommandRegistry(),
            LauncherApplicationOptions.Create(
                version, gameRoots, snapshot.Roots.LoadedModuleCount));
        var routes = new List<RespectAdapter.CommandRoute>(snapshot.Commands.Count);
        var claimedIds = new HashSet<RespectCommandId>();
        foreach (var command in snapshot.Commands)
        {
            if (!RespectAdapter.TryRoute(command.Declaration.Id, out var route, out _))
                continue;
            var contribution = RespectAdapter.ToContribution(
                new PluginId(command.SourceId), command.Declaration, route);
            app.Registry.Register(contribution);
            routes.Add(route);
            claimedIds.Add(route.Id);
        }

        var declaredGroups = new Dictionary<string, ReCliGroup>(StringComparer.Ordinal);
        foreach (var group in snapshot.Groups)
            declaredGroups.TryAdd(group.Name, new ReCliGroup(group.Name, group.Summary, group.Rank));
        foreach (var group in ReCliApplication.SynthesizeGroups(routes, claimedIds, declaredGroups))
            app.Registry.Register(group);

        app.AddCompletion();
        return app;
    }

    internal static Task<int> RunHelpAsync(
        string[] args, CommandSurfaceSnapshot snapshot, string version)
    {
        ArgumentNullException.ThrowIfNull(args);
        var app = CreateApplication(snapshot, version);
        return app.RunAsync(args).AsTask();
    }

    /// <summary>Without a snapshot no route can be trusted: render the built-in root help (keeping
    /// the machine-readable and colour switches the parser accepts) instead of composing a host.</summary>
    internal static Task<int> RunFallbackHelpAsync(
        IReadOnlyList<string> remaining, string version)
    {
        ArgumentNullException.ThrowIfNull(remaining);
        var app = new CommandLineApplication(
            new CommandRegistry(),
            LauncherApplicationOptions.Create(version));
        var args = new List<string>(3);
        if (ContainsBeforeTerminator(remaining, "--json"))
            args.Add("--json");
        if (ContainsBeforeTerminator(remaining, "--no-color"))
            args.Add("--no-color");
        args.Add("--help");
        return app.RunAsync(args).AsTask();
    }

    private static bool ShortHelpShadowed(
        IReadOnlyList<string> positionals, CommandSurfaceSnapshot snapshot)
    {
        if (positionals.Count == 0)
            return false;
        foreach (var command in snapshot.Commands)
        {
            if (!RespectAdapter.TryRoute(command.Declaration.Id, out var route, out _))
                continue;
            if (route.Path.Length > positionals.Count)
                continue;
            var matches = true;
            for (var index = 0; index < route.Path.Length; index++)
            {
                if (!string.Equals(route.Path[index], positionals[index], StringComparison.Ordinal))
                {
                    matches = false;
                    break;
                }
            }
            if (!matches)
                continue;
            foreach (var param in command.Declaration.Params)
            {
                if (param.ShortName is { } shortName
                    && string.Equals(shortName.TrimStart('-'), "h", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool ContainsBeforeTerminator(IReadOnlyList<string> args, string flag)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--", StringComparison.Ordinal))
                return false;
            if (string.Equals(arg, flag, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
