using Re.GameKit;

namespace Re.LauncherHost;

/// <summary>Trusted in-process implementation of <see cref="ISelectedFileAccess"/>. In-process
/// modules are host-trusted, so there is no per-dispatch consent gate, but the same file-type,
/// symlink, containment, size and atomic-publish rules still apply. Guest calls never use this
/// implementation; they go through the dispatch-consent-checked guest helper and bridge.</summary>
internal sealed class HostSelectedFileAccess : ISelectedFileAccess
{
    private readonly IReadOnlyList<string> _writableRoots;

    internal HostSelectedFileAccess(params string[] writableRoots)
        : this((IReadOnlyList<string>)writableRoots)
    {
    }

    internal HostSelectedFileAccess(IReadOnlyList<string> writableRoots)
    {
        ArgumentNullException.ThrowIfNull(writableRoots);
        _writableRoots = writableRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(Path.GetFullPath)
            .Distinct(
                OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal)
            .ToArray();
    }

    public Task<StagedSelectedFile> StageInputAsync(
        SelectedFileStageRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return GuestSelectedFileAccess.StageInputTrustedAsync(
            request.SourcePath,
            request.DestinationRoot,
            _writableRoots,
            ct);
    }

    public Task<ExportedSelectedFile> ExportOutputAsync(
        SelectedFileExportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return GuestSelectedFileAccess.ExportOutputTrustedAsync(
            request.SourcePath,
            request.DestinationPath,
            request.Replace,
            _writableRoots,
            ct);
    }
}
