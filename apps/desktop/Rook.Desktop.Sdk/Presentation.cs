using Avalonia.Controls;
using Avalonia.Input;
using Respect.Avalonia.UI;

namespace Rook.Desktop.Sdk;

/// <summary>A presentation session belongs to the shell, not to a particular window. Keep
/// selection and in-flight work here so replacing the view does not reset the session.</summary>
public interface IDesktopPresentation : IDisposable
{
    /// <summary>Stable placement owner, independent of the displayed title.</summary>
    string Id { get; }
    /// <summary>Navigation label.</summary>
    string Title { get; }
    /// <summary>Navigation glyph.</summary>
    GlyphKind Icon { get; }
    /// <summary>Reconcile current data on entry or when the active catalog changes.</summary>
    void Refresh();
    /// <summary>Create a detached view bound to this session. The window owns the result.</summary>
    PresentationView CreateView();
}

/// <summary>Controller input after device mapping, focus gating and repeat handling.</summary>
public enum PadKey
{
    /// <summary>No new input.</summary>
    None,
    /// <summary>Invoke the selection.</summary>
    Accept,
    /// <summary>Dismiss or return.</summary>
    Back,
    /// <summary>Show choices for the primary action.</summary>
    Option,
    /// <summary>Open details.</summary>
    About,
    /// <summary>Previous group.</summary>
    Previous,
    /// <summary>Next group.</summary>
    Next,
    /// <summary>Toggle Couch mode.</summary>
    Couch,
    /// <summary>Show contextual actions.</summary>
    Menu,
    /// <summary>Move up.</summary>
    Up,
    /// <summary>Move down.</summary>
    Down,
    /// <summary>Move left.</summary>
    Left,
    /// <summary>Move right.</summary>
    Right,
}

/// <summary>A controller-first view. The shell owns global shortcuts, dialogs and the window;
/// the view owns navigation inside its content. Calls are on the UI thread.</summary>
public abstract class PresentationView : UserControl, IDisposable
{
    /// <summary>The user asked to toggle the window's Couch mode.</summary>
    public event Action? CouchRequested;
    /// <summary>The user asked to return focus to this presentation's navigation link.</summary>
    public event Action? RailRequested;
    /// <summary>Ask the shell to toggle Couch mode.</summary>
    protected void RequestCouch() => CouchRequested?.Invoke();
    /// <summary>Ask the shell to move focus to the sidebar.</summary>
    protected void RequestRail() => RailRequested?.Invoke();
    /// <summary>Adapt to the actual Couch state, including window manager changes.</summary>
    public abstract void SetCouch(bool couch);
    /// <summary>Active controller name, or null on disconnect.</summary>
    public abstract void SetController(string? name);
    /// <summary>Switch input hints without changing the user's presentation.</summary>
    public abstract void ShowHints(bool show);
    /// <summary>Restore focus to the current selection.</summary>
    public abstract void FocusSelection();
    /// <summary>Process a controller action not consumed by the shell.</summary>
    public abstract void HandlePad(PadKey key);
    /// <summary>Return true only when the presentation consumed the shortcut.</summary>
    public abstract bool HandleKey(KeyEventArgs e, KeyModifiers primary);
    /// <summary>Release view subscriptions without ending the session.</summary>
    public abstract void Dispose();
}
