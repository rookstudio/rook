using Re.Cli;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>Temporary static descriptor source for Slice S1: projects the active launcher
/// composition's already-built admitted static command surface into one data-only observation.
/// Owner: CliHost. Removal: Slice S5, when generated descriptors replace the active-capture source.
/// Publication is best effort: a failed capture or write leaves the active startup and its existing
/// snapshot untouched.</summary>
internal static class ActiveCompositionCapture
{
    internal const string ActiveSurfaceOrigin = "active-command-surface";

    internal static CommandSurfaceSnapshot Create(
        ReCliSurface surface,
        IReadOnlyList<ReCliGroup> groups,
        IEnumerable<string> gameRoots,
        int loadedModules,
        string catalogGeneration,
        string? trustMode,
        string scope,
        DateTimeOffset? observedAt = null,
        string? catalogRevision = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(gameRoots);
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogGeneration);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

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
        var dynamicRoots = surface.DynamicCommands
            .Where(command => !command.Path.IsDefaultOrEmpty)
            .Select(command => command.Path[0])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(root => root, StringComparer.Ordinal)
            .ToArray();
        return new CommandSurfaceSnapshot(
            StaticReadModelStore.CommandSurfaceSchemaVersion,
            ActiveSurfaceOrigin,
            scope,
            catalogGeneration,
            (observedAt ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            ReadModelValidationContext.Current(catalogGeneration, trustMode, catalogRevision),
            new CommandSurfaceRoots(roots, loadedModules, dynamicRoots),
            storedGroups,
            commands);
    }

    /// <summary>Captures and atomically publishes the current static surface. The snapshot is
    /// bound to the published catalog generation; any failure is a miss for passive help, never a
    /// reason to disturb the command that is already running.</summary>
    internal static bool Publish(
        ProductPaths paths,
        ReCliSurface surface,
        IReadOnlyList<ReCliGroup> groups,
        IEnumerable<string> gameRoots,
        int loadedModules,
        string? catalogGeneration,
        string? trustMode)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(paths);
            ArgumentNullException.ThrowIfNull(surface);
            if (string.IsNullOrWhiteSpace(catalogGeneration)
                || !ModuleCatalogStore.IsSafeGeneration(catalogGeneration))
            {
                return false;
            }
            var store = StaticReadModelStore.ForPaths(paths);
            var snapshot = Create(
                surface,
                groups,
                gameRoots,
                loadedModules,
                catalogGeneration,
                trustMode,
                StaticReadModelStore.ScopeFor(paths),
                catalogRevision: ReadModelCompatibilityContext.CurrentCatalogRevision(paths));
            store.WriteCommandSurface(snapshot);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }
}
