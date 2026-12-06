using Re.GameKit;

namespace Re.Modules;

/// <summary>Startup recovery for module delivery journals. A crash during install, update or
/// rollback leaves a prepared journal; the launcher must roll it back before it scans modules,
/// even when the next command is a game launch rather than another module mutation.</summary>
internal static class ModuleDelivery
{
    /// <summary>Rolls back any interrupted transaction under the writable module root. Returns an
    /// actionable error instead of forcing the caller to guess at a half-moved module set.</summary>
    public static string? Recover(string root, TimeSpan? lockTimeout = null)
    {
        try
        {
            DeliveryTransaction.Recover(
                ModuleReceiptStore.TransactionDirectoryFor(root),
                lockTimeout);
            return null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return $"Module delivery recovery failed: {exception.Message}";
        }
    }
}
