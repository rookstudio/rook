using Re.Product.Api;
using Rook.Desktop.Core.Modules;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One signed alternative to the default release.</summary>
public sealed record ModuleVersionChoice(string Version, string Label, RelayCommand Apply);

/// <summary>Installed package inspector. All blockers come from the full local inventory, not
/// the visible page of offers. Only the host can approve or execute a change.</summary>
public sealed class ModuleMaintenanceViewModel
{
    internal ModuleMaintenanceViewModel(ModuleInfo module, ModuleMaintenance state, string name, ModuleCatalog? catalog,
        Action<ModuleInstallRequest, string> change, Action<string> select)
    {
        string Name(string id) => catalog?.Name(id) ?? id;
        RelayCommand Command(ModulePackageAction action, string? version = null, bool enabled = true) =>
            new(() => change(new ModuleInstallRequest(module.Id, version ?? module.Version) { Action = action }, name), () => enabled);
        var enable = state.Disabled || !state.Active;
        State = state.Disabled ? "Disabled" : state.Active ? "Enabled" : "Not active";
        ToggleLabel = enable ? "Enable" : "Disable";
        var blockers = enable ? state.UnavailableRequirements : state.ActiveDependents;
        Toggle = Command(enable ? ModulePackageAction.Enable : ModulePackageAction.Disable, enabled: blockers.Count == 0);
        Remove = Command(ModulePackageAction.Remove, enabled: state.RequiredBy.Count == 0);
        Hint = blockers.Count != 0 ? (enable ? "Enable compatible versions first: " : "Disable these first: ")
                + string.Join(", ", blockers.Select(Name))
            : state.Disabled ? "Kept on disk. Enable to use it again."
            : !state.Active ? "Try enabling this package to check access and start it."
            : null;
        RequiredBy = state.RequiredBy.Select(id => new ModuleLink(Name(id), new RelayCommand(() => select(id)))).ToArray();
        Requires = state.Requires.Select(id => new ModuleLink(Name(id), new RelayCommand(() => select(id)))).ToArray();
        RollbackVersion = state.RollbackVersion;
        Rollback = Command(ModulePackageAction.Rollback, RollbackVersion, RollbackVersion is not null);
        var offer = catalog?.Find(module.Id);
        Versions = state.Disabled || offer is null ? [] : offer.Versions
            .Where(version => version != module.Version && (!offer.UpdateAvailable || version != offer.Version))
            .Select(version => new ModuleVersionChoice(version, "Switch", Command(ModulePackageAction.SwitchVersion, version))).ToArray();
    }

    public string State { get; }
    public string ToggleLabel { get; }
    public string? Hint { get; }
    public RelayCommand Toggle { get; }
    public RelayCommand Remove { get; }
    public RelayCommand Rollback { get; }
    public string? RollbackVersion { get; }
    public IReadOnlyList<ModuleLink> Requires { get; }
    public IReadOnlyList<ModuleLink> RequiredBy { get; }
    public IReadOnlyList<ModuleVersionChoice> Versions { get; }
    public bool HasRequirements => Requires.Count != 0;
    public bool HasDependents => RequiredBy.Count != 0;
    public bool HasVersions => Versions.Count != 0;
}

/// <summary>Opens another installed package without leaving the manager.</summary>
public sealed record ModuleLink(string Name, RelayCommand Open);
