using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

public partial class MainWindow
{
    private IPointer? _dragPointer;
    private Point _pressPosition;
    private LibraryRowViewModel? _pressedGame;
    private Control? _dropTarget;

    private void EnableLibraryDrag()
    {
        DragBadge.DataContext = null;
        LibraryPage.AddHandler(PointerPressedEvent, PressGame, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, MoveGame, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, ReleaseGame, RoutingStrategies.Tunnel);
        PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _dragPointer && e.Pointer.Captured != this)
                ClearDrag();
        };
    }

    private void PressGame(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        _pressedGame = button?.Classes.Contains("game") == true ? button.DataContext as LibraryRowViewModel : null;
        _pressPosition = e.GetPosition(this);
    }

    private void MoveGame(object? sender, PointerEventArgs e)
    {
        if (_pressedGame is not { } game || e.Pointer.Type != PointerType.Mouse)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !LibraryPage.IsEffectivelyVisible)
        {
            ClearDrag();
            return;
        }
        var position = e.GetPosition(this);
        if (_dragPointer is null)
        {
            if (((Vector)(position - _pressPosition)).Length < 6)
                return;
            // Transfer capture from the card to cancel its click. No OS clipboard payload:
            // these are strictly in-window, additive membership changes.
            e.Pointer.Capture(this);
            _dragPointer = e.Pointer;
            DragBadge.DataContext = game;
            DragBadge.IsVisible = true;
        }
        Canvas.SetLeft(DragBadge, Math.Min(position.X + 16, Bounds.Width - 252));
        Canvas.SetTop(DragBadge, Math.Min(position.Y + 14, Bounds.Height - 64));
        var hit = Rail.InputHitTest(e.GetPosition(Rail)) as Visual;
        var target = hit?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Classes.Contains("dropTarget"));
        if (target?.Tag is "pins" && !game.CanOpen)
            target = null;
        if (target != _dropTarget)
        {
            _dropTarget?.Classes.Remove("drop");
            _dropTarget = target;
            target?.Classes.Add("drop");
        }
        DropHint.Text = target switch
        {
            { DataContext: LibraryCollection collection } => Library.Contains(collection.Name, game.Key)
                ? "Already in collection" : "Add to " + collection.Name,
            { Tag: "pins" } => game.IsPinned ? "Already pinned" : "Pin to sidebar",
            { Tag: "favorites" } => game.IsFavorite ? "Already a favorite" : "Add to favorites",
            _ => "Drag to sidebar  ·  Esc to cancel",
        };
    }

    private void ReleaseGame(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedGame is not { } game || e.InitialPressMouseButton != MouseButton.Left)
            return;
        var target = _dropTarget;
        ClearDrag();
        if (target?.DataContext is LibraryCollection collection)
        {
            if (!Library.Contains(collection.Name, game.Key))
                LibraryPage.ChangeCollection(game, collection.Name);
        }
        else if (target?.Tag is "pins" && !game.IsPinned)
            LibraryPage.ChangePin(game);
        else if (target?.Tag is "favorites" && !game.IsFavorite)
            LibraryPage.ChangeFavorite(game);
    }

    private void ClearDrag()
    {
        _pressedGame = null;
        if (_dragPointer is not { } pointer)
            return;
        _dragPointer = null;
        _dropTarget?.Classes.Remove("drop");
        _dropTarget = null;
        DragBadge.IsVisible = false;
        DragBadge.DataContext = null;
        if (pointer.Captured == this)
            pointer.Capture(null);
    }
}
