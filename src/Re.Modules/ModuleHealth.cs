using System.Text.RegularExpressions;
using Re.Abi;
using Re.Host;

namespace Re.Modules;

/// <summary>One module's health as the current process observed it. Load errors are attributed by
/// the manifest id in the loader message; plugin states are attributed through the module that
/// registered the plugin.</summary>
public sealed record ModuleHealth(
    string ModuleId,
    string State,
    IReadOnlyList<string> Errors,
    IReadOnlyDictionary<string, string> Plugins);

/// <summary>A process-local snapshot of module load and plugin activation health. It is not a
/// durable record and never claims a module is healthy when the loader reported an error. A
/// surface reads it through <c>rl module list --health</c>; a daemon can rebuild it after a
/// generation swap.</summary>
public sealed class ModuleHealthRegistry
{
    private static readonly Regex ModuleId = new(
        @"(?:Game module|Module) '([^']+)'",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly Dictionary<string, MutableHealth> _modules = new(StringComparer.Ordinal);

    /// <summary>Records a loaded module and every plugin it registered.</summary>
    public void Observe(LauncherModuleSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        lock (_gate)
        {
            foreach (var module in set.Modules)
            {
                var id = module.Module.Id;
                var entry = Get(id);
                entry.State = "loaded";
                foreach (var (pluginId, _) in module.Plugins)
                    entry.Plugins[pluginId.Value] = "resolved";
            }

            foreach (var error in set.Errors)
            {
                var match = ModuleId.Match(error);
                var id = match.Success ? match.Groups[1].Value : string.Empty;
                var entry = Get(id);
                entry.Errors.Add(error);
                if (id.Length == 0)
                    continue;
                if (entry.State == "loaded")
                    entry.State = "degraded";
                else if (entry.State != "degraded")
                    entry.State = "failed";
            }
        }
    }

    /// <summary>Copies the live plugin states from a composed host onto the modules that declared
    /// them. A plugin activation failure therefore surfaces next to its owning module.</summary>
    public void ObserveHost(PluginHost host, LauncherModuleSet set)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(set);
        var owners = Owners(set);

        lock (_gate)
        {
            foreach (var descriptor in host.InstalledPlugins)
            {
                if (!owners.TryGetValue(descriptor.Id, out var moduleId))
                    continue;
                var entry = Get(moduleId);
                var state = descriptor.State.ToString().ToLowerInvariant();
                // A module plugin the host refused was never installed. A host-owned plugin with
                // the same id may be active, but it is not the module's rejected instance.
                if (entry.Plugins.TryGetValue(descriptor.Id.Value, out var observed)
                    && observed == "rejected")
                    continue;
                entry.Plugins[descriptor.Id.Value] = state;
                if (state is "failed" or "quarantined")
                    entry.State = state;
            }
        }
    }

    /// <summary>Copies refused extension-point verdicts from the broker onto the module that
    /// declared the contributing plugin. Honored and superseded verdicts stay quiet; a trust,
    /// conflict, unknown-point or type error degrades the owning module's health.</summary>
    public void ObserveDiagnostics(PluginHost host, LauncherModuleSet set)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(set);
        var owners = Owners(set);

        lock (_gate)
        {
            foreach (var descriptor in host.InstalledPlugins)
            {
                if (!owners.TryGetValue(descriptor.Id, out var moduleId))
                    continue;
                var entry = Get(moduleId);
                foreach (var status in host.Diagnostics(descriptor.Id))
                {
                    if (status.Verdict is ContributionVerdict.Honored
                        or ContributionVerdict.Superseded)
                    {
                        continue;
                    }

                    var reason = string.IsNullOrWhiteSpace(status.Reason)
                        ? string.Empty
                        : $" — {status.Reason}";
                    var diagnostic = $"Point '{status.Point.Value}' {status.Verdict}"
                        + (string.IsNullOrWhiteSpace(status.ReasonCode)
                            ? string.Empty
                            : $" ({status.ReasonCode})")
                        + reason;
                    if (entry.Errors.Contains(diagnostic))
                        continue;
                    entry.Errors.Add(diagnostic);
                    if (entry.State == "loaded")
                        entry.State = "degraded";
                }
            }
        }
    }

    /// <summary>Records a plugin the host refused to register, so health does not keep claiming
    /// the loader-resolved plugin is active.</summary>
    public void RecordPluginRejection(
        LauncherModuleSet set, PluginId pluginId, string error)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(error);
        var owner = set.Modules.FirstOrDefault(module =>
            module.Plugins.Any(plugin => plugin.Id == pluginId));
        if (owner is null)
            return;

        lock (_gate)
        {
            var entry = Get(owner.Module.Id);
            entry.Plugins[pluginId.Value] = "rejected";
            entry.Errors.Add($"Plugin '{pluginId.Value}' rejected: {error}");
            if (entry.State is "loaded" or "unknown")
                entry.State = "degraded";
        }
    }

    /// <summary>Returns a stable snapshot ordered by module id.</summary>
    public IReadOnlyList<ModuleHealth> Snapshot()
    {
        lock (_gate)
        {
            return _modules
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new ModuleHealth(
                    entry.Key,
                    entry.Value.State,
                    entry.Value.Errors.ToArray(),
                    new Dictionary<string, string>(entry.Value.Plugins, StringComparer.Ordinal)))
                .ToArray();
        }
    }

    private static Dictionary<PluginId, string> Owners(LauncherModuleSet set)
    {
        var owners = new Dictionary<PluginId, string>();
        foreach (var module in set.Modules)
            foreach (var (pluginId, _) in module.Plugins)
                owners.TryAdd(pluginId, module.Module.Id);
        return owners;
    }

    private MutableHealth Get(string id)
    {
        if (!_modules.TryGetValue(id, out var entry))
            _modules[id] = entry = new MutableHealth();
        return entry;
    }

    private sealed class MutableHealth
    {
        public string State { get; set; } = "unknown";
        public List<string> Errors { get; } = [];
        public Dictionary<string, string> Plugins { get; } = new(StringComparer.Ordinal);
    }
}
