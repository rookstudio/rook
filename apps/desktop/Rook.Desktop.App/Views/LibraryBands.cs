using Avalonia.Controls.Templates;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>One virtualized band. The last band retains the column widths of a full row.</summary>
public sealed record LibraryBand(ArraySegment<LibraryRowViewModel> Games, int Columns,
    ShelfMetrics Size, IDataTemplate Template, bool Below);

/// <summary>The bounded horizontal strip and the heading for the remaining rows scroll as one band.</summary>
public sealed record RecentBand(ArraySegment<LibraryRowViewModel> Games, ShelfMetrics Size, int OtherCount)
{
    /// <summary>Whether the catalog continues below this strip.</summary>
    public bool HasOthers => OtherCount > 0;
}

/// <summary>Shared by all realized rows so resizing doesn't discard decoded artwork.</summary>
public sealed class ShelfMetrics : ObservableObject
{
    private int _columns;
    private int _first;
    private int _count;

    /// <summary>Horizontal distance between adjacent cover centers, including the gutter.</summary>
    public double Pitch { get; private set; }
    /// <summary>Height of a main band; list and table measure their own rows.</summary>
    public double Height { get; private set; }
    /// <summary>Height of the cinematic strip.</summary>
    public double RecentHeight => Math.Round((Pitch - 18) / 1.72) + 18;
    /// <summary>Full width of the scrollable strip.</summary>
    public double TrackWidth => Pitch * _count;
    /// <summary>Visible range, in reading order.</summary>
    public string Range => $"{_first + 1}–{Math.Min(_count, _first + _columns)} / {_count}";
    /// <summary>Whether the previous page button can move.</summary>
    public bool CanGoBack => _first > 0;
    /// <summary>Whether the next page button can move.</summary>
    public bool CanGoForward => _first + _columns < _count;
    /// <summary>Hide redundant pagination when all recent cards fit.</summary>
    public bool HasPages => _count > _columns;

    internal void Resize(double pitch, double height, int columns, int count)
    {
        Pitch = pitch;
        Height = height;
        _first = _columns == columns ? Math.Min(_first, Math.Max(0, count - columns)) : 0;
        _columns = columns;
        _count = count;
        OnAllPropertiesChanged();
    }

    internal void Scrolled(double x)
    {
        var first = (int)Math.Round(x / Pitch);
        if (_first == first)
            return;
        _first = first;
        OnPropertyChanged(nameof(Range));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    internal double Page(int direction) => (_first + direction * _columns) * Pitch;
}
