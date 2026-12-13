using Re.Module.Sdk;

namespace Re.Product;

/// <summary>A provider failure with a stable code the owning command surface can print without
/// parsing a message. Built-in and third-party library providers use the same exception.</summary>
public class LibraryExtensionException(string code, string message) : Exception(message)
{
    /// <summary>Stable command error code.</summary>
    public string Code { get; } = code;
}

/// <summary>One request to a metadata provider. Manual fields on the game stay authoritative;
/// a provider returns only the fields it can fill and the artwork URLs it wants cached.</summary>
public sealed record LibraryMetadataRequest(
    LocalGame Game,
    IReadOnlyDictionary<string, string> Settings,
    HttpClient? HttpClient = null);

/// <summary>The fields and artwork a metadata provider supplies. Null fields mean "no value";
/// the chain merges only missing fields and never overwrites a manual or earlier value.</summary>
public sealed record LibraryMetadataProviderResult(
    LibraryMetadataPatch Metadata,
    IReadOnlyDictionary<string, string>? ArtworkUrls = null,
    IReadOnlyList<string>? Fields = null);

/// <summary>An online metadata provider. The owner orders contributions by their point priority;
/// <see cref="AppliesTo"/> filters auto selection and <see cref="IsConfigured"/> distinguishes a
/// missing credential from a missing game source.</summary>
public interface ILibraryMetadataProvider
{
    /// <summary>Stable provider id used by <c>--provider</c> and diagnostics.</summary>
    string Id { get; }

    /// <summary>Whether this provider has the configuration it needs.</summary>
    bool IsConfigured(IReadOnlyDictionary<string, string> settings);

    /// <summary>Whether this provider can serve the given game at all.</summary>
    bool AppliesTo(LocalGame game);

    /// <summary>Fetches one patch. A provider may throw <see cref="LibraryExtensionException"/>
    /// with a stable code; the owner maps it to a refusal.</summary>
    Task<LibraryMetadataProviderResult> FetchAsync(
        LibraryMetadataRequest request,
        CancellationToken ct = default);
}

/// <summary>One read-only import request. The source id selects a contribution; the file is only
/// used by the Rook-export source.</summary>
public sealed record LibraryImportRequest(
    string Source,
    ModuleOptions Options,
    string? File = null);

/// <summary>One recipe found in another launcher before the authority writes it.</summary>
public sealed record LibraryImportCandidate(LocalGame Game, string? Detail);

/// <summary>An import scanner. Discovery is read-only; the owner validates and writes every
/// candidate through <see cref="ILibraryRecipeAuthority"/>.</summary>
public interface ILibraryImportSource
{
    /// <summary>Stable source id used by <c>--from</c>.</summary>
    string Id { get; }

    /// <summary>Whether this host can read the source at all.</summary>
    bool IsSupportedOnCurrentHost { get; }

    /// <summary>A hint printed when discovery returns no candidates; null when there is none.</summary>
    string? EmptyResultDetail => null;

    /// <summary>Discovers candidates without writing anything.</summary>
    IReadOnlyList<LibraryImportCandidate> Discover(LibraryImportRequest request);
}
