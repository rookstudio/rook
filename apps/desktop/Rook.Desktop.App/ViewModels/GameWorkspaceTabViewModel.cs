using System.Windows.Input;
using Re.Product;
using Rook.Desktop.Core.Navigation;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One real module-supplied row embedded in a game workspace tab. Form rows open
/// the shell's reviewed form/details surface; package rows request the existing bounded
/// install or removal review; plain informational rows stay non-interactive.</summary>
public sealed class GameTabItemViewModel
{
    /// <summary>Projects one matching surface item for the game tab.</summary>
    public GameTabItemViewModel(
        string surfaceId,
        SurfaceItem item,
        Action<string, string> openForm,
        Action<string, string> requestInstall,
        Action<string, string> requestRemove)
    {
        ArgumentNullException.ThrowIfNull(surfaceId);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(openForm);
        ArgumentNullException.ThrowIfNull(requestInstall);
        ArgumentNullException.ThrowIfNull(requestRemove);
        Id = item.Id ?? string.Empty;
        Title = string.IsNullOrWhiteSpace(item.Title)
            ? string.IsNullOrWhiteSpace(item.Id) ? "Untitled" : item.Id
            : item.Title;
        Subtitle = item.Subtitle ?? string.Empty;
        if (item.Form is { } form)
        {
            ActionLabel = SurfaceFormRouting.ActionLabel(form);
            OpenCommand = new RelayCommand(() => openForm(surfaceId, Id));
        }
        else if (item.Package is { } package)
        {
            if (!package.Installed && package.Compatible)
            {
                ActionLabel = package.UpdateFrom is null ? "Install" : "Update";
                OpenCommand = new RelayCommand(() => requestInstall(surfaceId, Id));
            }
            else if (package.Installed && package.CanRemove)
            {
                ActionLabel = "Remove";
                OpenCommand = new RelayCommand(() => requestRemove(surfaceId, Id));
            }
        }
    }

    /// <summary>Surface item id.</summary>
    public string Id { get; }

    /// <summary>Display title.</summary>
    public string Title { get; }

    /// <summary>Optional secondary text.</summary>
    public string Subtitle { get; }

    /// <summary>Whether secondary text is present.</summary>
    public bool HasSubtitle => Subtitle.Length > 0;

    /// <summary>Action label for form or package rows, or empty for plain informational rows.</summary>
    public string ActionLabel { get; } = string.Empty;

    /// <summary>Whether this row has an action.</summary>
    public bool HasAction => ActionLabel.Length > 0;

    /// <summary>Opens the reviewed form/details or package review.</summary>
    public ICommand? OpenCommand { get; }
}

/// <summary>Projection of the matching items in one module-supplied game workspace tab.</summary>
public sealed class GameTabViewModel
{
    /// <summary>Creates the tab projection.</summary>
    public GameTabViewModel(string title, IReadOnlyList<GameTabItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(items);
        Title = title;
        Items = items;
    }

    /// <summary>Tab label from the placement title.</summary>
    public string Title { get; }

    public ICommand? OpenModule { get; internal init; }
    public bool HasModule => OpenModule is not null;

    /// <summary>Ordered matching items for the active game.</summary>
    public IReadOnlyList<GameTabItemViewModel> Items { get; }
}
