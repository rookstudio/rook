using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Rook.Desktop.Library;

namespace Rook.Desktop.App.Views;

public partial class MainWindow
{
    private const double DragStartDistance = 6;

    private enum LibraryDropAction
    {
        None,
        Pin,
        Unpin,
        Collection,
        Favorite,
    }

    private readonly record struct LibraryDrop(
        LibraryDropAction Action,
        Control? Target = null,
        string? BeforeKey = null,
        bool OverLibrary = false,
        bool HasInsertion = false,
        Button? Row = null,
        double BoundaryY = 0);

    private IPointer? _dragPointer;
    private Point _pressPosition;
    private LibraryRowViewModel? _pressedGame;
    private Button? _pressedButton;
    private bool _dragFromPin;
    private Control? _dropTarget;
    private Control? _dragSource;
    private bool _overLibrary;
    private double _markerLeft = double.NaN;
    private double _markerTop = double.NaN;
    private double _markerWidth = double.NaN;

    private void EnableLibraryDrag()
    {
        DragBadge.DataContext = null;
        AddHandler(PointerPressedEvent, PressGame, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, MoveGame, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, ReleaseGame, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, CancelDragKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _dragPointer && e.Pointer.Captured != this)
                ClearDrag();
        };
    }

    private void CancelDragKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _dragPointer is null)
            return;
        ClearDrag();
        e.Handled = true;
    }

    private void PressGame(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (_pressedGame is not null || _dragPointer is not null)
            ClearDrag();
        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        if (button is null || button.DataContext is not LibraryRowViewModel game
            || !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
            return;
        if (button.Classes.Contains("pin") && IsWithin(button, Rail))
            _dragFromPin = true;
        else if (button.Classes.Contains("game") && IsWithin(button, LibraryPage) && LibraryPage.IsEffectivelyVisible)
            _dragFromPin = false;
        else
            return;
        _pressedGame = game;
        _pressedButton = button;
        _pressPosition = e.GetPosition(this);
    }

    private void MoveGame(object? sender, PointerEventArgs e)
    {
        if (_pressedGame is not { } game || e.Pointer.Type != PointerType.Mouse)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ClearDrag();
            return;
        }
        var position = e.GetPosition(this);
        if (_dragPointer is null)
        {
            if (((Vector)(position - _pressPosition)).Length < DragStartDistance)
                return;
            // A shelf drag only starts from the visible library; a pin drag works on any route.
            if (!_dragFromPin && !LibraryPage.IsEffectivelyVisible)
            {
                ClearDrag();
                return;
            }
            // Transfer capture from the button to cancel its click. No OS clipboard payload:
            // these are strictly in-window, additive membership or pin order changes.
            e.Pointer.Capture(this);
            _dragPointer = e.Pointer;
            BeginDrag(game);
        }
        var drop = ResolveDrop(game, position);
        PositionBadge(position, drop);
        ApplyDrop(game, drop);
    }

    private void PositionBadge(Point position, in LibraryDrop drop)
    {
        var left = position.X + 16;
        if (drop.Action == LibraryDropAction.Pin)
        {
            // Keep the badge off the pin rows/header/slot so the insertion target stays visible.
            var railRight = Rail.TranslatePoint(new Point(Rail.Bounds.Width, 0), this)?.X ?? Rail.Bounds.Width;
            left = railRight + 12;
        }
        Canvas.SetLeft(DragBadge, Math.Min(left, Bounds.Width - 252));
        Canvas.SetTop(DragBadge, Math.Min(position.Y + 14, Bounds.Height - 64));
    }

    private void BeginDrag(LibraryRowViewModel game)
    {
        _overLibrary = false;
        ShellGrid.Classes.Set("offerPin", game.CanOpen && !game.IsPinned);
        ShellGrid.Classes.Set("fromPin", _dragFromPin);
        ShellGrid.Classes.Set("overLibrary", false);
        if (_dragFromPin && _pressedButton is not null)
        {
            _dragSource = _pressedButton;
            _dragSource.Classes.Set("dragSource", true);
        }
        // Class-driven drop zones (the addable pin slot) must be measured before this move's hit test.
        UpdateLayout();
        DragBadge.DataContext = game;
        DragBadge.IsVisible = true;
        DropHint.Text = DefaultHint();
    }

    private void ReleaseGame(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedGame is not { } game || e.InitialPressMouseButton != MouseButton.Left)
            return;
        if (_dragPointer is null)
        {
            ClearDrag();
            return;
        }
        // The release point is the drop point; hit test it instead of trusting the last move.
        var drop = ResolveDrop(game, e.GetPosition(this));
        var fromPin = _dragFromPin;
        ClearDrag();
        e.Handled = true;
        CommitDrop(game, drop, fromPin);
    }

    private void CommitDrop(LibraryRowViewModel game, in LibraryDrop drop, bool fromPin)
    {
        switch (drop.Action)
        {
            case LibraryDropAction.Pin:
                if (game.CanOpen)
                    LibraryPage.PlacePin(game, drop.BeforeKey);
                break;
            case LibraryDropAction.Unpin:
                if (fromPin && game.IsPinned)
                    LibraryPage.ChangePin(game);
                break;
            case LibraryDropAction.Collection:
                if (drop.Target?.DataContext is LibraryCollection collection && !Library.Contains(collection.Name, game.Key))
                    LibraryPage.ChangeCollection(game, collection.Name);
                break;
            case LibraryDropAction.Favorite:
                if (!game.IsFavorite)
                    LibraryPage.ChangeFavorite(game);
                break;
        }
    }

    private LibraryDrop ResolveDrop(LibraryRowViewModel game, Point position)
    {
        var railPoint = this.TranslatePoint(position, Rail) ?? position;
        var railHit = Rail.InputHitTest(railPoint) as Visual;
        var hit = this.InputHitTest(position) as Visual;
        var target = DropTargetAt(railHit, railPoint);

        if (target?.Tag is "pins")
        {
            if (!game.CanOpen)
                return default;
            var row = PinRowAt(position);
            if (row is not null && row.DataContext is LibraryRowViewModel rowGame
                && row.Bounds.Height > 0 && row.TranslatePoint(default, this) is { } origin)
            {
                var after = position.Y >= origin.Y + row.Bounds.Height / 2;
                var beforeKey = after ? NextPinKey(rowGame) : rowGame.Key;
                var boundaryY = after ? origin.Y + row.Bounds.Height : origin.Y;
                return new LibraryDrop(LibraryDropAction.Pin, target, beforeKey,
                    HasInsertion: true, Row: row, BoundaryY: boundaryY);
            }
            return new LibraryDrop(LibraryDropAction.Pin, target);
        }
        if (target?.DataContext is LibraryCollection)
            return new LibraryDrop(LibraryDropAction.Collection, target);
        if (target?.Tag is "favorites")
            return new LibraryDrop(LibraryDropAction.Favorite, target);
        if (target?.Tag is "library")
            return _dragFromPin
                ? new LibraryDrop(LibraryDropAction.Unpin, target, OverLibrary: true)
                : default;
        if (_dragFromPin && OverLibrarySurface(position, hit))
            return new LibraryDrop(LibraryDropAction.Unpin, OverLibrary: true);
        return default;
    }

    private Control? DropTargetAt(Visual? hit, Point railPoint)
    {
        if (hit is not null)
        {
            foreach (var control in hit.GetSelfAndVisualAncestors().OfType<Control>())
            {
                if (control.Classes.Contains("dropTarget") && control.IsEffectivelyVisible)
                    return control;
            }
        }
        // Transparent gaps and compact/empty groups may not hit-test their own control; fall
        // back to the deepest visible drop target whose bounds contain the pointer.
        Control? best = null;
        var bestDepth = -1;
        foreach (var control in Rail.GetVisualDescendants().OfType<Control>())
        {
            if (!control.Classes.Contains("dropTarget") || !control.IsEffectivelyVisible
                || control.Bounds.Width <= 0 || control.Bounds.Height <= 0
                || (hit is not null && !IsWithin(control, hit))
                || !ContainsRailPoint(control, railPoint))
                continue;
            var depth = 0;
            for (var ancestor = control.GetVisualParent(); ancestor is not null; ancestor = ancestor.GetVisualParent())
                depth++;
            if (depth > bestDepth)
            {
                bestDepth = depth;
                best = control;
            }
        }
        return best;
    }

    private bool ContainsRailPoint(Control control, Point railPoint)
    {
        if (control.TranslatePoint(default, Rail) is not { } origin
            || !new Rect(origin, control.Bounds.Size).Contains(railPoint))
            return false;
        for (Visual? ancestor = control; ancestor is not null; ancestor = ancestor.GetVisualParent())
        {
            if (!ReferenceEquals(ancestor, control) && ancestor is Control { ClipToBounds: true } clip
                && (clip.TranslatePoint(default, Rail) is not { } clipOrigin
                    || !new Rect(clipOrigin, clip.Bounds.Size).Contains(railPoint)))
                return false;
            if (ReferenceEquals(ancestor, Rail))
                break;
        }
        return true;
    }

    private Button? PinRowAt(Point position)
    {
        foreach (var row in Rail.GetVisualDescendants().OfType<Button>())
        {
            if (!row.Classes.Contains("pin") || !row.IsEffectivelyVisible
                || row.DataContext is not LibraryRowViewModel || row.Bounds.Height <= 0
                || row.TranslatePoint(default, this) is not { } origin)
                continue;
            if (position.Y >= origin.Y && position.Y < origin.Y + row.Bounds.Height)
                return row;
        }
        return null;
    }

    private string? NextPinKey(LibraryRowViewModel row)
    {
        var pins = Library.Pins;
        for (var index = 0; index < pins.Count; index++)
        {
            if (ReferenceEquals(pins[index], row) || pins[index].Key == row.Key)
                return index + 1 < pins.Count ? pins[index + 1].Key : null;
        }
        return null;
    }

    private bool OverLibrarySurface(Point position, Visual? hit)
    {
        if (!LibraryPage.IsEffectivelyVisible)
            return false;
        if (hit is not null)
        {
            if (IsWithin(hit, LibraryPage))
                return true;
            if (!IsWithin(LibraryPage, hit))
                return false;
        }
        return this.TranslatePoint(position, LibraryPage) is { } local
            && new Rect(LibraryPage.Bounds.Size).Contains(local);
    }

    private void ApplyDrop(LibraryRowViewModel game, in LibraryDrop drop)
    {
        if (!ReferenceEquals(drop.Target, _dropTarget))
        {
            _dropTarget?.Classes.Set("drop", false);
            _dropTarget = drop.Target;
            _dropTarget?.Classes.Set("drop", true);
        }
        if (_overLibrary != drop.OverLibrary)
        {
            _overLibrary = drop.OverLibrary;
            ShellGrid.Classes.Set("overLibrary", drop.OverLibrary);
        }
        var hint = HintFor(game, drop);
        if (DropHint.Text != hint)
            DropHint.Text = hint;
        if (drop.Action == LibraryDropAction.Pin && drop.HasInsertion && drop.Row is { } row)
            ShowPinMarker(row, drop.BoundaryY);
        else
            HidePinMarker();
    }

    private string HintFor(LibraryRowViewModel game, in LibraryDrop drop)
    {
        switch (drop.Action)
        {
            case LibraryDropAction.Pin:
                return game.IsPinned ? "Move here" : "Pin here";
            case LibraryDropAction.Unpin:
                return "Unpin from sidebar";
            case LibraryDropAction.Collection when drop.Target?.DataContext is LibraryCollection collection:
                return Library.Contains(collection.Name, game.Key)
                    ? "Already in collection"
                    : "Add to " + collection.Name;
            case LibraryDropAction.Favorite:
                return game.IsFavorite ? "Already a favorite" : "Add to favorites";
            default:
                return DefaultHint();
        }
    }

    private string DefaultHint() => _dragFromPin
        ? "Drag to library to unpin  ·  Esc to cancel"
        : "Drag to Pinned  ·  Esc to cancel";

    private void ShowPinMarker(Button row, double boundaryY)
    {
        if (row.TranslatePoint(default, this) is not { } origin)
        {
            HidePinMarker();
            return;
        }
        var width = row.Bounds.Width;
        var height = double.IsFinite(PinMarker.Height) && PinMarker.Height > 0 ? PinMarker.Height : 8;
        var left = origin.X;
        var top = boundaryY - height / 2;
        if (!PinMarker.IsVisible)
            PinMarker.IsVisible = true;
        if (_markerWidth != width)
        {
            _markerWidth = width;
            PinMarker.Width = width;
        }
        if (_markerLeft != left)
        {
            _markerLeft = left;
            Canvas.SetLeft(PinMarker, left);
        }
        if (_markerTop != top)
        {
            _markerTop = top;
            Canvas.SetTop(PinMarker, top);
        }
    }

    private void HidePinMarker()
    {
        if (PinMarker.IsVisible)
            PinMarker.IsVisible = false;
    }

    private static bool IsWithin(Visual visual, Visual ancestor) =>
        ReferenceEquals(visual, ancestor) || ancestor.IsVisualAncestorOf(visual);

    private void ClearDrag()
    {
        _pressedGame = null;
        _pressedButton = null;
        _dragFromPin = false;
        _dropTarget?.Classes.Set("drop", false);
        _dropTarget = null;
        _dragSource?.Classes.Set("dragSource", false);
        _dragSource = null;
        _overLibrary = false;
        ShellGrid.Classes.Set("offerPin", false);
        ShellGrid.Classes.Set("fromPin", false);
        ShellGrid.Classes.Set("overLibrary", false);
        HidePinMarker();
        DragBadge.IsVisible = false;
        DragBadge.DataContext = null;
        if (_dragPointer is { } pointer)
        {
            _dragPointer = null;
            if (pointer.Captured == this)
                pointer.Capture(null);
        }
    }
}
