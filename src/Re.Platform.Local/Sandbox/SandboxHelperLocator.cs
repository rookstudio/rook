using System.Collections.Immutable;

namespace Re.Platform.Local.Sandbox;

/// <summary>A located, release-owned native helper binary. The path is never resolved from the
/// environment, <c>PATH</c>, the current directory or a guest request.</summary>
internal sealed record SandboxHelper(string Path);

internal sealed record SandboxHelperLocationResult(
    SandboxHelper? Helper,
    ImmutableArray<SandboxRefusal> Refusals)
{
    internal bool IsFound => Helper is not null && Refusals.IsEmpty;
}

/// <summary>Resolves the Linux confinement helper only from the fixed path
/// <c>&lt;release-root&gt;/native/rook-sandbox</c> inside the launcher release tree. A missing,
/// linked, non-regular, empty, oversized or non-executable helper is refused; there is no search
/// path fallback and no way to run the worker without the helper.</summary>
internal sealed class SandboxHelperLocator
{
    internal const string ReleaseRelativePath = "native/rook-sandbox";
    internal const long MaximumHelperBytes = 256L * 1024 * 1024;

    internal string ReleaseRoot { get; }

    internal SandboxHelperLocator(string releaseRoot)
    {
        if (string.IsNullOrWhiteSpace(releaseRoot) || releaseRoot.Contains('\0') ||
            !System.IO.Path.IsPathFullyQualified(releaseRoot))
            throw new ArgumentException(
                "release root must be a canonical absolute path",
                nameof(releaseRoot));

        string normalized;
        try
        {
            normalized = System.IO.Path.TrimEndingDirectorySeparator(
                System.IO.Path.GetFullPath(releaseRoot));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException(
                "release root must be a canonical absolute path",
                nameof(releaseRoot),
                exception);
        }

        if (normalized.Length == 0 || normalized.Contains('\0'))
            throw new ArgumentException(
                "release root must be a canonical absolute path",
                nameof(releaseRoot));
        ReleaseRoot = normalized;
    }

    /// <summary>The release image that contains the running launcher. Nothing about a portable
    /// root, profile, working directory or environment chooses the helper.</summary>
    internal static SandboxHelperLocator ForCurrentRelease() => new(AppContext.BaseDirectory);

    internal SandboxHelperLocationResult Locate()
    {
        if (!Directory.Exists(ReleaseRoot))
            return Refused(
                SandboxRefusalReason.HelperMissing,
                "release root does not exist");

        var helperPath = System.IO.Path.Combine(
            ReleaseRoot,
            "native",
            "rook-sandbox");
        try
        {
            if (Directory.Exists(helperPath))
                return Refused(
                    SandboxRefusalReason.HelperInvalid,
                    "helper path is a directory");

            var info = new FileInfo(helperPath);
            if (info.LinkTarget is not null)
                return Refused(
                    SandboxRefusalReason.HelperInvalid,
                    "helper must not be a symbolic link");
            if (!info.Exists)
                return Refused(
                    SandboxRefusalReason.HelperMissing,
                    "helper is missing from the release image");
            if ((info.Attributes & FileAttributes.Directory) != 0)
                return Refused(
                    SandboxRefusalReason.HelperInvalid,
                    "helper path is a directory");
            if (info.Length <= 0 || info.Length > MaximumHelperBytes)
                return Refused(
                    SandboxRefusalReason.HelperInvalid,
                    "helper size is out of range");

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(helperPath);
                const UnixFileMode executeBits =
                    UnixFileMode.UserExecute |
                    UnixFileMode.GroupExecute |
                    UnixFileMode.OtherExecute;
                if ((mode & executeBits) == 0)
                    return Refused(
                        SandboxRefusalReason.HelperInvalid,
                        "helper is not executable");
                const UnixFileMode writableByOthers =
                    UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
                if ((mode & writableByOthers) != 0)
                    return Refused(
                        SandboxRefusalReason.HelperInvalid,
                        "helper must not be group or other writable");
            }

            return new SandboxHelperLocationResult(
                new SandboxHelper(helperPath),
                ImmutableArray<SandboxRefusal>.Empty);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return Refused(
                SandboxRefusalReason.HelperInvalid,
                "helper cannot be inspected");
        }
    }

    private static SandboxHelperLocationResult Refused(
        SandboxRefusalReason reason,
        string detail) =>
        new(
            null,
            ImmutableArray.Create(new SandboxRefusal(reason, detail)));
}
