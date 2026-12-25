using Re.Product;

namespace Rook.Desktop.Sdk;

/// <summary>Optional game contribution to Add. Available before the first target exists.</summary>
public interface IDesktopTargetCatalog : IDesktopSurface
{
    /// <summary>Game whose targets this surface can create.</summary>
    string GameId { get; }

    /// <summary>Bind a session to this game. Discovery is local; network and creation callbacks
    /// run only after the corresponding player gesture.</summary>
    DesktopTargetCatalog OpenCatalog(Func<SurfaceExchangeRequest, CancellationToken, Task<SurfaceExchangeResult>> exchange);
}

/// <summary>Provider-owned discovery, creation and optional suggestions for declared creation fields.</summary>
public sealed record DesktopTargetCatalog(
    Func<CancellationToken, Task<IReadOnlyList<ContentCatalog>>> Sources,
    Func<string, string, string?, CancellationToken, Task<IReadOnlyList<DesktopTargetHit>>> Search,
    Func<DesktopTargetRequest, CancellationToken, Task<string>> Create)
{
    /// <summary>Optional value pickers by creation field key. Receives the current form values.</summary>
    public IReadOnlyDictionary<string, Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string[]>>> Choices { get; init; }
        = new Dictionary<string, Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string[]>>>();
}

/// <summary>A provider project, identified by an opaque id rather than an archive URL.</summary>
public sealed record DesktopTargetHit(string Id, string Title, string Summary, long Downloads);

/// <summary>Install a specific project as a separate target. An absent release asks for the provider default.</summary>
public sealed record DesktopTargetRequest(string Source, string Project, string Name, string? GameVersion, string? Release);
