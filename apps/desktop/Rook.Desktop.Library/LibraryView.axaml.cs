using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;

namespace Rook.Desktop.Library;

/// <summary>Adapts the shelf to the available viewport. All actions go through the screen adapter.</summary>
public partial class LibraryView : UserControl, IDesktopPlacements
{
    private LibraryScreenViewModel? _model;
    private int _columns;
    private readonly ShelfMetrics _metrics = new();
    private int _slideVersion;
    private (IReadOnlyList<LibraryRowViewModel>? Games, string? Layout, int Recent, bool Below) _bands;
    /// <summary>Raised when a library edit changes sidebar membership, with a message and undo action.</summary>
    public event Action<string, Action>? MembershipChanged;
    private LibraryScreenViewModel Model => (LibraryScreenViewModel)DataContext!;

    /// <summary>Creates the view from compiled XAML.</summary>
    public LibraryView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_model is not null)
                _model.PropertyChanged -= OnShelfChanged;
            _model = DataContext as LibraryScreenViewModel;
            if (_model is not null)
                _model.PropertyChanged += OnShelfChanged;
            ArrangeBands();
        };
        SizeChanged += (_, _) => ArrangeBands();
    }

    private void OnShelfChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Layout preferences and the recent strip can change without changing any rows.
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Model.InstalledGames))
            ArrangeBands();
    }

    private void ArrangeBands()
    {
        var width = Bounds.Width;
        if (_model is null || width <= 0)
            return;
        Page.Classes.Set("narrow", width < 820);
        Page.Classes.Set("medium", width < 960);
        var covers = _model.IsGrid || _model.IsPortrait;
        var minimum = _model.IsPortrait ? (_model.Dense ? 134 : 158) : (_model.Dense ? 178 : 214);
        var columns = covers ? Math.Clamp((int)((width + 18) / (minimum + 18)), 1,
            _model.IsPortrait ? 9 : _model.Dense ? 7 : 5) : 1;
        var pitch = (width + 18) / columns;
        var below = covers && _model.CaptionsBelow;
        var ratio = _model.IsPortrait ? (below ? 0.77 : 0.705) : (below ? 1.8 : 1.6);
        var height = covers ? Math.Round((pitch - 18) / ratio) + 18 + (below ? 54 : 0) : double.NaN;
        var count = _model.InstalledGames.Count;
        var recent = _model.HighlightCount;
        if (recent == count && count <= columns)
            recent = 0;
        var bandsKey = (_model.InstalledGames, _model.LayoutPreferences.Layout, recent, below);
        if (_columns == columns && _bands == bandsKey)
        {
            if (_metrics.Pitch != pitch)
                _metrics.Resize(pitch, height, columns, recent);
            return;
        }
        _metrics.Resize(pitch, height, columns, recent);
        _columns = columns;
        if (_bands.Layout != bandsKey.Layout)
        {
            Shelf.Classes.Remove("switching");
            if (_bands.Layout != null && IsEffectivelyVisible)
                Shelf.Classes.Add("switching");
        }
        _bands = bandsKey;
        var template = (IDataTemplate)Resources[covers ? "Poster" : _model.IsList ? "List" : "Table"]!;
        var bands = new List<object>((count - recent + columns - 1) / columns + (recent > 0 ? 1 : 0));
        if (recent > 0)
            bands.Add(new RecentBand(_model.Band(0, recent), _metrics, count - recent));
        for (var index = recent; index < count; index += columns)
            bands.Add(new LibraryBand(_model.Band(index, Math.Min(columns, count - index)), columns, _metrics, template, below));
        Shelf.ItemsSource = bands;
    }

    private void Slide(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: ScrollViewer track } button)
            return;
        var version = ++_slideVersion;
        var start = track.Offset.X;
        var end = Math.Clamp(_metrics.Page(button.Name == "Next" ? 1 : -1), 0, Math.Max(0, track.Extent.Width - track.Viewport.Width));
        if (TopLevel.GetTopLevel(track) is not { } root || !root.Classes.Contains("motion"))
        {
            track.Offset = new Vector(end, 0);
            return;
        }
        var previous = start;
        var width = track.Bounds.Width;
        TimeSpan? first = null;
        void Frame(TimeSpan time)
        {
            // A wheel gesture, resize, new page request or recycled band owns the offset now.
            if (version != _slideVersion || track.Offset.X != previous || width != track.Bounds.Width || !track.IsEffectivelyVisible)
                return;
            first ??= time;
            var t = Math.Min(1, (time - first.Value).TotalMilliseconds / 260);
            track.Offset = new Vector(end + (start - end) * Math.Pow(1 - t, 3), 0);
            previous = track.Offset.X;
            if (t < 1)
                root.RequestAnimationFrame(Frame);
        }
        root.RequestAnimationFrame(Frame);
    }

    private void Scrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer track) return;
        if (e.ViewportDelta.X != 0 || e.ExtentDelta.X != 0)
        {
            // Resizing changes the pitch. Keep the leading game, not the old pixel offset.
            track.Offset = new Vector(_metrics.Page(0), 0);
            return;
        }
        _metrics.Scrolled(track.Offset.X);
    }

    private void SortColumn(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sort })
            Model.SetSort(sort, Model.Sort == sort ? !Model.Descending : sort != "name");
    }

    private void ClearFilter(object? sender, RoutedEventArgs e) => Model.ClearRefinements();

    private void QuickFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string filter })
            Model.SetAvailability(filter);
    }

    /// <summary>Toggles favorite membership for a game and reports the change with undo.</summary>
    public async void ChangeFavorite(LibraryRowViewModel game)
    {
        var added = !game.IsFavorite;
        if (!await Model.ToggleFavoriteAsync(game.Key))
            return;
        var action = added ? "added to" : "removed from";
        MembershipChanged?.Invoke(
            $"{game.DisplayName} {action} Favorites",
            () => _ = Model.ToggleFavoriteAsync(game.Key));
    }

    /// <summary>Toggles pin membership for a game and reports the change with undo.</summary>
    public void ChangePin(LibraryRowViewModel game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var undo = Model.ChangePin(game.Key);
        if (undo is null)
            return;
        var action = game.IsPinned ? "pinned to sidebar" : "unpinned";
        MembershipChanged?.Invoke($"{game.DisplayName} {action}", undo);
    }

    /// <summary>Pins a game, or moves an existing pin, before a visible pinned game; null appends.</summary>
    public void PlacePin(LibraryRowViewModel game, string? beforeKey)
    {
        ArgumentNullException.ThrowIfNull(game);
        var wasPinned = game.IsPinned;
        var undo = Model.PlacePin(game.Key, beforeKey);
        if (undo is null)
            return;
        var action = wasPinned ? "moved in Pinned" : "pinned to sidebar";
        MembershipChanged?.Invoke($"{game.DisplayName} {action}", undo);
    }

    /// <summary>Toggles collection membership for a game and reports the change with undo.</summary>
    public async void ChangeCollection(LibraryRowViewModel game, string name)
    {
        var added = !Model.Contains(name, game.Key);
        if (!await Model.ToggleCollectionAsync(name, game.Key))
            return;
        var action = added ? "added to" : "removed from";
        MembershipChanged?.Invoke(
            $"{game.DisplayName} {action} {name}",
            () => _ = Model.ToggleCollectionAsync(name, game.Key));
    }
}
