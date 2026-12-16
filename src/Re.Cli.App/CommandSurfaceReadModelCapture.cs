using Re.Cli;
using Re.Host;
using Re.Platform.Local;

namespace Re.Cli.App;

/// <summary>Projects the active launcher composition's admitted static command surface into one
/// data-only observation. Publication is best effort: a failed capture or write leaves the active
/// startup and its existing snapshot untouched.</summary>
internal static class CommandSurfaceReadModelCapture
{
    internal const string ActiveSurfaceOrigin = "active-command-surface";

    internal static CommandSurfaceSnapshot Create(
        PluginHost host,
        IReadOnlyList<ReCliGroup> groups,
        IEnumerable<string> gameRoots,
        int loadedModules,
        string productVersion,
        string moduleContractVersion,
        string? catalogGeneration,
        string? trustMode,
        string scope,
        long generation = 1,
        DateTimeOffset? observedAt = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(gameRoots);
        ArgumentException.ThrowIfNullOrWhiteSpace(productVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleContractVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        var surface = ReCliApplication.Surface(host);
        var commands = surface.Commands
            .Select(command => new CommandSurfaceCommand(
                command.PluginId.Value, command.Declaration))
            .ToArray();
        var storedGroups = groups
            .Select(group => new CommandSurfaceGroup(group.Name, group.Summary, group.Rank))
            .ToArray();
        var roots = gameRoots
            .Distinct(StringComparer.Ordinal)
            .OrderBy(root => root, StringComparer.Ordinal)
            .ToArray();
        return new CommandSurfaceSnapshot(
            CommandSurfaceReadModelStore.CurrentSchemaVersion,
            ActiveSurfaceOrigin,
            scope,
            Math.Max(1, generation),
            (observedAt ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            new CommandSurfaceValidationContext(
                productVersion,
                moduleContractVersion,
                catalogGeneration,
                trustMode),
            new CommandSurfaceRoots(roots, loadedModules),
            storedGroups,
            commands);
    }

    /// <summary>Captures and atomically publishes the current static surface. Any failure is a
    /// miss for passive help, never a reason to disturb the command that is already running.</summary>
    internal static bool Publish(
        ProductPaths paths,
        PluginHost host,
        IReadOnlyList<ReCliGroup> groups,
        IEnumerable<string> gameRoots,
        int loadedModules,
        string productVersion,
        string moduleContractVersion,
        string? catalogGeneration,
        string? trustMode)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(paths);
            var store = CommandSurfaceReadModelStore.ForPaths(paths);
            var scope = CommandSurfaceReadModelStore.ScopeFor(paths);
            long generation = 1;
            if (store.TryRead(out var previous, out _)
                && previous is not null
                && string.Equals(previous.Scope, scope, StringComparison.Ordinal)
                && previous.Generation < long.MaxValue)
            {
                generation = previous.Generation + 1;
            }
            var snapshot = Create(
                host,
                groups,
                gameRoots,
                loadedModules,
                productVersion,
                moduleContractVersion,
                catalogGeneration,
                trustMode,
                scope,
                generation);
            store.Write(snapshot);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }
}
