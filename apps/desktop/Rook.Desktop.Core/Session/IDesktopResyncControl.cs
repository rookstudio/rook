namespace Rook.Desktop.Core.Session;

/// <summary>Narrow seam over the client's catalog-resync acknowledgement. The application adapter
/// implements it over <c>DaemonClient.AcknowledgeResync</c> without exposing the concrete client to
/// Core; surfaces and tests can provide their own implementation.</summary>
public interface IDesktopResyncControl
{
    /// <summary>Whether the client is still blocking mutating calls until resync is acknowledged.</summary>
    bool RequiresResync { get; }

    /// <summary>Clears the client's resync guard after the client refreshed state snapshots.</summary>
    void AcknowledgeResync();
}
