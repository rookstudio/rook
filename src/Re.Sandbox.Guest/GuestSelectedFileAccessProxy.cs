using System.Text.Json;
using Re.GameKit;

namespace Re.Sandbox.Guest;

/// <summary>Host-proxied selected-file access: <c>selected-file.stage-input</c> and
/// <c>selected-file.export-output</c>. The host validates dispatch consent and module roots,
/// copies bounded bytes, and returns only the private staged path or consented export result; the
/// guest never receives ambient host path access.</summary>
internal sealed class GuestSelectedFileAccess(GuestHostCaller caller) : ISelectedFileAccess
{
    private const int MaxPathLength = 4096;
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private const string StageOperation = "selected-file.stage-input";
    private const string ExportOperation = "selected-file.export-output";

    public async Task<StagedSelectedFile> StageInputAsync(
        SelectedFileStageRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequestPath(request.SourcePath, nameof(request.SourcePath));
        ValidateRequestPath(request.DestinationRoot, nameof(request.DestinationRoot));

        var staged = await caller.CallStrictValueAsync<StagedSelectedFile>(
            StageOperation,
            null,
            new { sourcePath = request.SourcePath, destinationRoot = request.DestinationRoot },
            ct).ConfigureAwait(false);
        if (!IsValidPath(staged.Path))
        {
            throw new GuestHostCallException(
                StageOperation,
                "host.invalid-reply",
                "The host returned an invalid staged file path.");
        }
        if (staged.Bytes < 0 || staged.Bytes > MaxBytes)
        {
            throw new GuestHostCallException(
                StageOperation,
                "host.invalid-reply",
                "The host returned invalid staged file bytes.");
        }
        if (!IsSha256(staged.Sha256))
        {
            throw new GuestHostCallException(
                StageOperation,
                "host.invalid-reply",
                "The host returned an invalid staged file digest.");
        }

        var stagedFull = Path.GetFullPath(staged.Path);
        var rootFull = Path.GetFullPath(request.DestinationRoot);
        var relative = Path.GetRelativePath(rootFull, stagedFull);
        if (relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative)
            || relative == ".")
        {
            throw new GuestHostCallException(
                StageOperation,
                "host.invalid-reply",
                "The host returned a staged file path outside the requested destination root.");
        }

        return staged with { Path = stagedFull };
    }

    public async Task<ExportedSelectedFile> ExportOutputAsync(
        SelectedFileExportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequestPath(request.SourcePath, nameof(request.SourcePath));
        ValidateRequestPath(request.DestinationPath, nameof(request.DestinationPath));

        var exported = await caller.CallStrictValueAsync<ExportedSelectedFile>(
            ExportOperation,
            null,
            new
            {
                sourcePath = request.SourcePath,
                destinationPath = request.DestinationPath,
                replace = request.Replace,
            },
            ct).ConfigureAwait(false);
        if (!IsValidPath(exported.Path))
        {
            throw new GuestHostCallException(
                ExportOperation,
                "host.invalid-reply",
                "The host returned an invalid exported file path.");
        }
        if (exported.Bytes < 0 || exported.Bytes > MaxBytes)
        {
            throw new GuestHostCallException(
                ExportOperation,
                "host.invalid-reply",
                "The host returned invalid exported file bytes.");
        }

        var exportedFull = Path.GetFullPath(exported.Path);
        var expected = Path.GetFullPath(request.DestinationPath);
        if (!string.Equals(exportedFull, expected, PathComparison))
        {
            throw new GuestHostCallException(
                ExportOperation,
                "host.invalid-reply",
                "The host returned an exported path other than the requested destination.");
        }

        return exported with { Path = exportedFull };
    }

    private static void ValidateRequestPath(string path, string label)
    {
        if (!IsValidPath(path))
            throw new ArgumentException("Selected-file path is invalid.", label);
    }

    private static bool IsValidPath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && path.Length <= MaxPathLength
        && !GuestJson.HasControl(path)
        && Path.IsPathFullyQualified(path);

    private static bool IsSha256(string? digest)
    {
        if (digest is null || digest.Length != 64)
            return false;
        foreach (var character in digest)
        {
            if (character is not (>= '0' and <= '9')
                and not (>= 'a' and <= 'f')
                and not (>= 'A' and <= 'F'))
            {
                return false;
            }
        }
        return true;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
}
