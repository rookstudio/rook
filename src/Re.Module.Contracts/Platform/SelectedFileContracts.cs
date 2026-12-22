namespace Re.GameKit;

/// <summary>One user-selected host file staged into a module-writable root by the host.</summary>
/// <param name="SourcePath">Absolute path of the host file the person selected.</param>
/// <param name="DestinationRoot">Absolute module-writable root that receives the staged copy.</param>
public sealed record SelectedFileStageRequest(
    string SourcePath,
    string DestinationRoot);

/// <summary>Result of one host-owned selected-file staging operation. The staged copy contains
/// only regular-file bytes, has no symbolic links, and lives under the destination root.</summary>
/// <param name="Path">Absolute path of the staged private copy.</param>
/// <param name="Bytes">Size of the staged copy in bytes.</param>
/// <param name="Sha256">Lower-case hexadecimal SHA-256 of the staged bytes.</param>
public sealed record StagedSelectedFile(
    string Path,
    long Bytes,
    string Sha256);

/// <summary>One guest-produced regular file exported to a host-selected destination path.</summary>
/// <param name="SourcePath">Absolute path of the guest file below a module-writable root.</param>
/// <param name="DestinationPath">Absolute host-selected destination path.</param>
/// <param name="Replace">Whether an existing destination file may be replaced.</param>
public sealed record SelectedFileExportRequest(
    string SourcePath,
    string DestinationPath,
    bool Replace = false);

/// <summary>Result of one host-owned selected-file export.</summary>
/// <param name="Path">Absolute normalized path of the exported file.</param>
/// <param name="Bytes">Number of bytes written to the destination.</param>
public sealed record ExportedSelectedFile(
    string Path,
    long Bytes);

/// <summary>Generic host-owned selected-file access for guest and in-process modules. A module
/// never receives ambient host path access: the host validates the exact dispatch-consented source
/// or destination, copies bounded regular-file bytes, and returns only the private staged path or
/// the consented export result.</summary>
public interface ISelectedFileAccess
{
    /// <summary>Copies one selected host regular file into a fresh private path below
    /// <see cref="SelectedFileStageRequest.DestinationRoot"/>.</summary>
    Task<StagedSelectedFile> StageInputAsync(
        SelectedFileStageRequest request,
        CancellationToken ct = default);

    /// <summary>Exports one guest-produced regular file to the host-selected destination path.</summary>
    Task<ExportedSelectedFile> ExportOutputAsync(
        SelectedFileExportRequest request,
        CancellationToken ct = default);
}
