namespace Rook.Desktop.Core.Common;

/// <summary>Safe cancellation helpers for token sources that may be disposed concurrently by
/// another owner, such as refresh supersession and action disposal races.</summary>
internal static class SafeCancellation
{
    /// <summary>Cancels the source unless it was already disposed. A disposed source is treated
    /// as already cancelled so a concurrent dispose/supersede race cannot wedge state.</summary>
    public static void CancelSafely(this CancellationTokenSource? source)
    {
        if (source is null)
            return;
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
