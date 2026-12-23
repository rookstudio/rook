using Avalonia.Controls;

namespace Rook.Desktop.Sdk;

/// <summary>Window-owned menu tracking used to route controller input and restore focus.</summary>
public interface IMenuHost
{
    /// <summary>Register a context menu shown from the window's visual tree.</summary>
    void TrackMenu(ContextMenu menu, Control origin);
}
