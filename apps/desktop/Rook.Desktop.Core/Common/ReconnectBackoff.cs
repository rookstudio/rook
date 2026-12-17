namespace Rook.Desktop.Core.Common;

internal static class ReconnectBackoff
{
    public static TimeSpan Compute(int failures, TimeSpan baseDelay, TimeSpan maxDelay)
    {
        var exponent = Math.Min(Math.Max(failures - 1, 0), 30);
        var milliseconds = baseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, maxDelay.TotalMilliseconds));
    }
}
