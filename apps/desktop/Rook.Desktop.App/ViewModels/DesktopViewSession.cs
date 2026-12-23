using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.Core.Navigation;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Desktop-only approval of an exact signed entry and all its private assemblies.
/// Never stored in preferences or derived from backend execution permissions.</summary>
public sealed class DesktopViewSession : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly Action<string> _open;
    private readonly IReadOnlyList<IDesktopSurface> _bundled;
    private readonly Dictionary<string, (ModuleDetail Approval, IDesktopSurface Factory)> _active = new(StringComparer.Ordinal);
    private ModuleDetail? _review;
    private bool _accepted;
    private string _status = "";

    internal DesktopViewSession(ShellViewModel shell, IReadOnlyList<IDesktopSurface> bundled, Action<string> open)
    {
        _shell = shell;
        _bundled = bundled;
        _open = open;
        Enable = new AsyncRelayCommand(EnableAsync, () => Accepted && CanEnable);
    }

    /// <summary>Whether the selected module has a verified optional view.</summary>
    public bool IsOffered => _review is not null;
    /// <summary>Whether a new approval can be issued in this process.</summary>
    public bool CanEnable => _review?.Module.DesktopView is { } view && !_active.ContainsKey(view.SurfaceId);
    /// <summary>Package, publisher and exact private dependency set being reviewed.</summary>
    public string Identity { get; private set; } = "";
    /// <summary>Result of review or recovery instructions.</summary>
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    /// <summary>Session-only acknowledgement for this selection.</summary>
    public bool Accepted
    {
        get => _accepted;
        set
        {
            if (SetProperty(ref _accepted, value)) Enable.RaiseCanExecuteChanged();
        }
    }
    /// <summary>Recheck the daemon decision before loading any code.</summary>
    public AsyncRelayCommand Enable { get; }

    internal void Select(ModuleDetail? detail)
    {
        if (detail?.Module.DesktopView is not { } offer || !detail.Module.Signed ||
            _bundled.Any(factory => factory.SurfaceId == offer.SurfaceId))
            detail = null;
        if (ReferenceEquals(_review, detail)) return;
        _review = detail;
        Accepted = false;
        if (detail?.Module.DesktopView is { } view)
        {
            Identity = $"{detail.Module.Id} {detail.Module.Version} · {view.SurfaceId}\nSigned by {view.Signer}\n" +
                string.Join('\n', view.Files.Select(file => $"{file.Key} · SHA-256 {file.Value}"));
            Status = CanEnable ? "" : "Already loaded. Restart Rook to remove or replace this view.";
        }
        else Identity = Status = "";
        OnAllPropertiesChanged();
    }

    internal IDesktopSurface? Resolve(string surfaceId) =>
        _active.TryGetValue(surfaceId, out var loaded) && MatchesCatalog(loaded.Approval)
            ? loaded.Factory : null;

    private bool MatchesCatalog(ModuleDetail detail) =>
        detail.CatalogGeneration == _shell.Library.CatalogGeneration && detail.DaemonEpoch == _shell.Library.DaemonEpoch;

    private async Task EnableAsync()
    {
        if (_review is not { } approved || approved.Module.DesktopView is not { } offer) return;
        try
        {
            var current = await _shell.Session.Api.GetModuleAsync(approved.Module.Id).ConfigureAwait(true);
            if (!ReferenceEquals(approved, _review) || !Accepted) return;
            Accepted = false;
            if (!MatchesCatalog(current) || !Unchanged(approved, current))
            {
                Status = "The module or session changed. Refresh the library and review the module again.";
                return;
            }
            var factory = DesktopModuleLoader.Load(current.Module);
            _active.Add(offer.SurfaceId, (current, factory));
            OnPropertyChanged(nameof(CanEnable));
            Status = "Loaded until Rook exits.";
            _open(offer.SurfaceId);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!ReferenceEquals(approved, _review)) return;
            Accepted = false;
            Status = $"Could not open the desktop view. Standard controls are still available. {error.GetBaseException().Message}";
        }
    }

    private static bool Unchanged(ModuleDetail approved, ModuleDetail current)
    {
        var before = approved.Module;
        var after = current.Module;
        return approved.DaemonEpoch == current.DaemonEpoch && approved.CatalogGeneration == current.CatalogGeneration &&
            after.Signed && before.Id == after.Id && before.Version == after.Version && before.Root == after.Root &&
            before.Directory == after.Directory && before.Execution == after.Execution &&
            before.DesktopView is { } a && after.DesktopView is { } b &&
            a.Signer == b.Signer && a.SurfaceId == b.SurfaceId && a.Assembly == b.Assembly && a.Entry == b.Entry &&
            a.Files.Count == b.Files.Count && a.Files.All(file => b.Files.TryGetValue(file.Key, out var hash) && hash == file.Value);
    }
}
