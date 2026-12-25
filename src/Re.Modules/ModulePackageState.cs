using Re.GameKit;
using Re.Modules.Management;
using Re.Product.Api;

namespace Re.Modules;

// A registry describes the next release, not the constraints of the packages on disk.
// Share this snapshot between offline inventory, preflight and the commit guard.
internal sealed class ModulePackageState
{
    private readonly Dictionary<string, ModuleTrustAuditEntry> _installed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<ModuleRequirement>> _requirements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SortedSet<string>> _dependents = new(StringComparer.Ordinal);
    private readonly HashSet<string> _disabled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ambiguous = new(StringComparer.Ordinal);
    private readonly string _root;
    private readonly IReadOnlyList<string> _errors;

    internal ModulePackageState(ModuleDeployment deployment, IReadOnlyList<ModuleTrustAuditResult>? audits = null)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(deployment.Root));
        audits ??= deployment.LoadRoots.Select(root => ModuleTrustAudit.Inspect(root, deployment.TrustPolicy)).ToArray();
        foreach (var audit in audits)
        foreach (var entry in audit.Modules)
        {
            if (!_installed.TryAdd(entry.Id, entry)) _ambiguous.Add(entry.Id);
            foreach (var requirement in entry.Requirements)
                if (!requirement.Optional) Add(entry.Id, requirement);
        }
        var recorded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var receipt in ModuleReceiptStore.ReadAll(_root, out _errors))
        {
            if (!_installed.ContainsKey(receipt.Id)) continue;
            if (_installed[receipt.Id].Version == receipt.Version) recorded.Add(receipt.Id);
            foreach (var dependency in receipt.Dependencies)
                Add(receipt.Id, new ModuleRequirement(dependency.Id, dependency.Range));
        }
        foreach (var entry in audits[^1].Modules)
        {
            if (_ambiguous.Contains(entry.Id) || !ModuleManagementOperations.IsSafeModuleId(entry.Id)) continue;
            var official = OfficialAddonStore.TryReadActive(_root, entry.Id, out var record, out _)
                && record is not null;
            if (!official && !recorded.Contains(entry.Id)) continue;
            var path = official ? OfficialAddonStore.TreePath(_root, record!.TreeDigest, entry.Id) : Path.Combine(_root, entry.Id);
            if (!string.Equals(path, entry.Directory, StringComparison.Ordinal)) continue;
            if (IsDisabled(_root, entry.Id)) _disabled.Add(entry.Id);
            Managed.Add(entry.Id, entry);
        }
    }

    internal Dictionary<string, ModuleTrustAuditEntry> Managed { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, string> Versions() =>
        _installed.ToDictionary(pair => pair.Key, pair => pair.Value.Version, StringComparer.Ordinal);

    private void Add(string owner, ModuleRequirement requirement)
    {
        if (!_requirements.TryGetValue(owner, out var set)) _requirements.Add(owner, set = []);
        if (!set.Add(requirement)) return;
        if (!_dependents.TryGetValue(requirement.Id, out var owners))
            _dependents.Add(requirement.Id, owners = new(StringComparer.Ordinal));
        owners.Add(owner);
    }

    internal ModuleMaintenance Describe(string id, bool active, string? rollbackVersion)
    {
        var requirements = _requirements.GetValueOrDefault(id);
        var requiredBy = _dependents.GetValueOrDefault(id)?.ToArray() ?? [];
        return new ModuleMaintenance(_disabled.Contains(id), active,
            requirements?.Select(r => r.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() ?? [],
            requiredBy, requiredBy.Where(owner => !_disabled.Contains(owner)).ToArray(),
            requirements?.Where(Unavailable).Select(r => r.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() ?? [],
            rollbackVersion);
    }

    // A user can decline a dependency's access during install. Retrying the
    // parent must review that dependency too, without enabling disabled packages.
    internal IEnumerable<ModuleTrustAuditEntry> RequiredPackages(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        var pending = new Queue<string>();
        pending.Enqueue(id);
        while (pending.TryDequeue(out var owner))
        {
            if (!_requirements.TryGetValue(owner, out var requirements)) continue;
            foreach (var requirement in requirements)
            {
                if (!seen.Add(requirement.Id) || !Managed.TryGetValue(requirement.Id, out var package)) continue;
                pending.Enqueue(requirement.Id);
                yield return package;
            }
        }
    }

    private bool Unavailable(ModuleRequirement requirement) => _disabled.Contains(requirement.Id)
        || !_installed.TryGetValue(requirement.Id, out var installed) || !Matches(installed.Version, requirement.Range);

    private static bool Matches(string version, string? constraint) => string.IsNullOrWhiteSpace(constraint)
        || constraint == "*" || ModuleVersionRange.TryParse(constraint, out var range, out _)
        && ModuleVersion.TryParse(version, out var parsed, out _) && range!.Contains(parsed);

    internal string? ValidateChange(string id, ModulePackageAction action, string? version = null,
        IEnumerable<ModuleRequirement>? restored = null)
    {
        if (_errors.Count != 0) return "Cannot verify installed dependencies: " + _errors[0];
        if (!Managed.TryGetValue(id, out var current)) return $"'{id}' is not a unique user-installed package.";
        var info = Describe(id, false, null);
        if (action is ModulePackageAction.Disable or ModulePackageAction.Remove)
        {
            var blockers = action == ModulePackageAction.Remove ? info.RequiredBy : info.ActiveDependents;
            if (blockers.Count != 0) return $"'{id}' is required by {string.Join(", ", blockers)}.";
            if (action == ModulePackageAction.Disable && info.Disabled) return $"'{id}' is already disabled.";
        }
        if (action == ModulePackageAction.Enable && info.UnavailableRequirements.Count != 0)
            return $"Enable compatible versions of {string.Join(", ", info.UnavailableRequirements)} first.";
        if (action == ModulePackageAction.Rollback)
        {
            if (restored is null || version is null) return $"No retained version of '{id}' is available.";
            foreach (var r in restored)
                if (!r.Optional && Unavailable(r)) return $"'{id}' {version} requires '{r.Id}' {r.Range}.";
            foreach (var owner in info.RequiredBy)
            foreach (var r in _requirements[owner])
                if (r.Id == id && !Matches(version, r.Range)) return $"'{owner}' requires '{id}' {r.Range}.";
        }
        if (action is ModulePackageAction.Enable or ModulePackageAction.Disable or ModulePackageAction.Remove
            && current.Version != version) return $"The installed version of '{id}' changed. Refresh and retry.";
        return null;
    }

    internal string? ValidateResolution(ModuleRegistryResolution resolution)
    {
        if (_errors.Count != 0) return "Cannot verify installed dependencies: " + _errors[0];
        var changed = resolution.Packages.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var selection in resolution.Packages)
        {
            if (_disabled.Contains(selection.Id)) return $"Enable '{selection.Id}' before changing its version.";
            foreach (var dependency in selection.Entry.Dependencies ?? [])
                if (_disabled.Contains(dependency.Id)) return $"Enable '{dependency.Id}' before installing '{selection.Id}'.";
            if (!_dependents.TryGetValue(selection.Id, out var owners)) continue;
            foreach (var owner in owners)
            {
                if (changed.Contains(owner)) continue;
                foreach (var r in _requirements[owner])
                    if (r.Id == selection.Id && !Matches(selection.Version, r.Range))
                        return $"'{owner}' requires '{selection.Id}' {r.Range}; cannot switch to {selection.Version}.";
            }
        }
        return null;
    }

    private static string Marker(string root, string id) => Path.Combine(root, ".disabled-" + id);
    internal static bool IsDisabled(string root, string id) => ModuleManagementOperations.IsSafeModuleId(id)
        && File.Exists(Marker(root, id));

    internal static void SetDisabled(string root, string id, bool disabled)
    {
        if (!ModuleManagementOperations.IsSafeModuleId(id)) throw new ArgumentException("Invalid module id.", nameof(id));
        if (disabled) AtomicFile.Write(Marker(root, id), "disabled\n"u8);
        else File.Delete(Marker(root, id));
    }
}
