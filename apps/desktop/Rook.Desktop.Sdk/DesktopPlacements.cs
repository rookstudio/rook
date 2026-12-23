using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Controls;
using Re.Product;

namespace Rook.Desktop.Sdk;

/// <summary>Optional custom content for a feature's own placements. The shell still owns
/// visibility, ordering and recovery. Return null for the normal data-driven control.</summary>
public interface IDesktopPlacements
{
    /// <summary>Build one sidebar link or group. Each placement needs its own control.</summary>
    Control? CreatePlacement(SurfaceMount mount);
}

/// <summary>Default data context for custom module links and groups. The shell supplies
/// the current selection and navigation command, not its private window view model.</summary>
public interface IDesktopDestination : INotifyPropertyChanged
{
    /// <summary>Current data for this placement.</summary>
    ModuleSurface Screen { get; }
    /// <summary>Open the owning surface through the normal navigation stack.</summary>
    ICommand Open { get; }
    /// <summary>True while the surface is selected.</summary>
    bool IsCurrent { get; }
}
