using Re.GameKit;

namespace Re.Sandbox.Guest;

/// <summary>Host-proxied directory staging: <c>import.stage-directory</c>. The host copies a
/// dispatch-consented source tree into a fresh directory below a module-writable root and returns
/// only that staged path; the guest never receives read authority over the source tree.</summary>
internal sealed class GuestImportStaging(GuestHostCaller caller) : IImportStaging
{
    private const int MaxPathLength = 4096;
    private const int MaxFiles = 1_000_000;
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;

    public async Task<StagedImportDirectory> StageDirectoryAsync(
        ImportStagingRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequestPath(request.SourcePath, nameof(request.SourcePath));
        ValidateRequestPath(request.DestinationRoot, nameof(request.DestinationRoot));

        var staged = await caller.CallValueAsync<StagedImportDirectory>(
            "import.stage-directory",
            null,
            new { sourcePath = request.SourcePath, destinationRoot = request.DestinationRoot },
            ct).ConfigureAwait(false);
        if (!IsValidPath(staged.Path))
        {
            throw new GuestHostCallException(
                "import.stage-directory",
                "host.invalid-reply",
                "The host returned an invalid import staging path.");
        }
        if (staged.Files < 0 || staged.Files > MaxFiles
            || staged.Bytes < 0 || staged.Bytes > MaxBytes)
        {
            throw new GuestHostCallException(
                "import.stage-directory",
                "host.invalid-reply",
                "The host returned invalid import staging counts.");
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
                "import.stage-directory",
                "host.invalid-reply",
                "The host returned an import staging path outside the requested destination root.");
        }

        return staged with { Path = stagedFull };
    }

    private static void ValidateRequestPath(string path, string label)
    {
        if (!IsValidPath(path))
            throw new ArgumentException("Import staging path is invalid.", label);
    }

    private static bool IsValidPath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && path.Length <= MaxPathLength
        && !GuestJson.HasControl(path)
        && Path.IsPathFullyQualified(path);
}
