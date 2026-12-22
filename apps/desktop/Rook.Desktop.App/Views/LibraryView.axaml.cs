using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Adapts the shelf to the available viewport. All actions go through the screen adapter.</summary>
public partial class LibraryView : UserControl
{
    private LibraryScreenViewModel? _model;
    private int _columns;
    private readonly ShelfMetrics _metrics = new();
    private int _slideVersion;
    private (bool Grid, bool Portrait, bool List)? _layout;
    internal event Action<string, Action>? MembershipChanged;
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
            ArrangeBands(true);
        };
        SizeChanged += (_, _) => ArrangeBands(false);
    }

    private void OnShelfChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Model.InstalledGames))
            ArrangeBands(true);
    }

    private void ArrangeBands(bool changed)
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
        if (!changed && _columns == columns && _metrics.Pitch == pitch)
            return;
        var below = covers && _model.CaptionsBelow;
        var ratio = _model.IsPortrait ? (below ? 0.77 : 0.705) : (below ? 1.8 : 1.6);
        var height = covers ? Math.Round((pitch - 18) / ratio) + 18 + (below ? 54 : 0) : double.NaN;
        var count = _model.InstalledGames.Count;
        var recent = _model.HighlightCount;
        if (recent == count && count <= columns)
            recent = 0;
        _metrics.Resize(pitch, height, columns, recent);
        if (!changed && _columns == columns)
            return;
        _columns = columns;
        var layout = (_model.IsGrid, _model.IsPortrait, _model.IsList);
        if (_layout != layout)
        {
            Shelf.Classes.Remove("switching");
            if (_layout != null && IsEffectivelyVisible)
                Shelf.Classes.Add("switching");
            _layout = layout;
        }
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

    internal void ChangeFavorite(LibraryRowViewModel game)
    {
        Model.ToggleFavorite(game.Key);
        var action = game.IsFavorite ? "added to" : "removed from";
        MembershipChanged?.Invoke($"{game.DisplayName} {action} Favorites", () => Model.ToggleFavorite(game.Key));
    }

    internal void ChangePin(LibraryRowViewModel game)
    {
        Model.TogglePin(game.Key);
        var action = game.IsPinned ? "pinned to sidebar" : "unpinned";
        MembershipChanged?.Invoke($"{game.DisplayName} {action}", () => Model.TogglePin(game.Key));
    }

    internal void ChangeCollection(LibraryRowViewModel game, string name)
    {
        Model.ToggleCollection(name, game.Key);
        var action = Model.Contains(name, game.Key) ? "added to" : "removed from";
        MembershipChanged?.Invoke($"{game.DisplayName} {action} {name}", () => Model.ToggleCollection(name, game.Key));
    }
}
