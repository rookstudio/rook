using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Respect.Avalonia.UI;

/// <summary>Moves the accent between selected rail icons or between tabs in one strip.</summary>
public sealed class SelectionMarker : Border
{
    private static readonly ConditionalWeakTable<Visual, SelectionMarker> Current = new();
    private int _generation;

    /// <summary>Identifies the selected destination.</summary>
    public static readonly StyledProperty<bool> ActiveProperty =
        AvaloniaProperty.Register<SelectionMarker, bool>(nameof(Active));

    /// <summary>Whether the owner is selected.</summary>
    public bool Active
    {
        get => GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    /// <summary>Keep the marker measured even while inactive, without intercepting input.</summary>
    public SelectionMarker()
    {
        IsHitTestVisible = false;
        Opacity = 0;
        Loaded += (_, _) => Select();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActiveProperty)
            Select();
    }

    private void Select()
    {
        var generation = ++_generation;
        Opacity = Active ? 1 : 0;
        if (!Active || !IsLoaded || TopLevel.GetTopLevel(this) is not { } root)
            return;

        // Rail destinations span separate stacks (including the fixed footer).
        var rail = TemplatedParent is NavigationItem;
        Visual group = rail ? root : this.FindAncestorOfType<StackPanel>() ?? (Visual)root;
        Current.TryGetValue(group, out var previous);
        Current.AddOrUpdate(group, this);
        RenderTransform = null;
        if (previous is null || previous == this || !root.Classes.Contains("motion") ||
            !previous.IsEffectivelyVisible || Bounds.Width <= 0 ||
            previous.TranslatePoint(new Rect(previous.Bounds.Size).Center, this) is not { } origin)
            return;

        var delta = origin - new Rect(Bounds.Size).Center;
        // Keep the three library destinations on one track, even when skipping Favorites.
        var distant = rail && Math.Abs(delta.Y) > 110;
        var scale = rail ? (distant ? 0.78 : 1) : previous.Bounds.Width / Bounds.Width;
        var transform = new MatrixTransform();
        RenderTransform = transform;
        TimeSpan? start = null;
        void Paint(double remaining)
        {
            var size = 1 + (scale - 1) * remaining;
            transform.Matrix = Matrix.CreateScale(size, rail ? size : 1) *
                Matrix.CreateTranslation(rail ? 0 : delta.X * remaining, rail && !distant ? delta.Y * remaining : 0);
            if (distant)
                Opacity = 1 - remaining;
        }
        void Frame(TimeSpan now)
        {
            if (_generation != generation || !IsLoaded)
                return;
            start ??= now;
            var t = (now - start.Value).TotalMilliseconds / 215;
            if (t >= 1 || !root.Classes.Contains("motion"))
            {
                RenderTransform = null;
                Opacity = 1;
                return;
            }
            Paint(1 - t * t * (3 - 2 * t));
            root.RequestAnimationFrame(Frame);
        }
        Paint(1);
        root.RequestAnimationFrame(Frame);
    }
}
