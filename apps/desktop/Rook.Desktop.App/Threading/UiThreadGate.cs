using Avalonia.Threading;

namespace Rook.Desktop.App.Threading;

/// <summary>Marshals Core notifications onto the Avalonia UI thread. All mutations of App view
/// models happen inside actions posted through this gate, so background Core events never touch
/// bound properties or collections directly.</summary>
public sealed class UiThreadGate : IDisposable
{
    private readonly Func<bool> _checkAccess;
    private readonly Action<Action> _post;
    private volatile bool _disposed;

    /// <summary>Creates a gate over the Avalonia UI dispatcher; tests may inject dispatcher hooks.</summary>
    public UiThreadGate(Func<bool>? checkAccess = null, Action<Action>? post = null)
    {
        _checkAccess = checkAccess ?? (() => Dispatcher.UIThread.CheckAccess());
        _post = post ?? (action => Dispatcher.UIThread.Post(action));
    }

    /// <summary>Whether the current thread is the UI thread.</summary>
    public bool CheckAccess => _checkAccess();

    /// <summary>Whether the gate has been disposed.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>Runs an action on the UI thread immediately when already there, otherwise posts it.</summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_disposed)
            return;
        if (_checkAccess())
        {
            action();
            return;
        }
        Enqueue(action);
    }

    // Unlike Post, leave the current event stack even when Core notifies from a UI command.
    internal void Enqueue(Action action)
    {
        _post(() =>
        {
            if (!_disposed)
                action();
        });
    }

    /// <inheritdoc />
    public void Dispose() => _disposed = true;
}
