using Re.Platform;

namespace Re.GameKit;

/// <summary>One user-selected host directory staged into a module-writable root by the host.</summary>
/// <param name="SourcePath">Absolute path of the host directory the person selected.</param>
/// <param name="DestinationRoot">Absolute module-writable root that receives the staged tree.</param>
public sealed record ImportStagingRequest(
    string SourcePath,
    string DestinationRoot);

/// <summary>Result of one host-owned directory staging operation. The staged tree contains only
/// regular files and directories, has no symbolic links, and lives under the destination root.</summary>
/// <param name="Path">Absolute path of the staged directory.</param>
/// <param name="Files">Number of copied regular files.</param>
/// <param name="Bytes">Total copied regular-file bytes.</param>
public sealed record StagedImportDirectory(
    string Path,
    int Files,
    long Bytes);

/// <summary>Generic host-owned staging for a user-selected directory. A module never receives a
/// read handle to the source tree; the host validates the exact dispatch-consented source path,
/// copies into a fresh private directory below the module's writable root, and returns only that
/// grant-contained path.</summary>
public interface IImportStaging
{
    /// <summary>Copies <see cref="ImportStagingRequest.SourcePath"/> into a fresh directory below
    /// <see cref="ImportStagingRequest.DestinationRoot"/>.</summary>
    Task<StagedImportDirectory> StageDirectoryAsync(
        ImportStagingRequest request,
        CancellationToken ct = default);
}

/// <summary>Host-owned inspection of a Java home. Implementations inspect the home without
/// exposing arbitrary host paths to the caller; the guest implementation proxies one approved
/// home inspection at a time.</summary>
public interface IJavaHomeProbe
{
    /// <summary>Inspects one Java home for a compatible runtime, returning null when the home
    /// does not contain a usable Java runtime.</summary>
    Task<JavaRuntimeInfo?> InspectHomeAsync(
        string home,
        int minimumMajor,
        CancellationToken ct = default);
}
