using System.Globalization;

namespace Re.GameKit;

/// <summary>What one installed game looks like on disk: the executable that proves the tree, the
/// folders and files a usable install must contain, and how small an executable may be before it is
/// a stub rather than a client. A game declares this once; discovery, verify and repair then agree
/// about what "installed" means instead of each re-deriving it.</summary>
public sealed record InstallProbeLayout(
    string Executable,
    long MinimumExecutableBytes = 0,
    IReadOnlyList<string>? Directories = null,
    IReadOnlyList<string>? Files = null);

/// <summary>One reason a candidate tree is not the layout the game declared. <see cref="Kind"/> is a
/// stable token: <c>missing-root</c>, <c>missing-executable</c>, <c>executable-too-small</c>,
/// <c>missing-directory</c> or <c>missing-file</c>.</summary>
public sealed record InstallProbeFinding(string Kind, string Message, string? Path = null);

/// <summary>The answer for one candidate root. <see cref="Usable"/> is false when any finding is a
/// hard one; problems never throw, so a caller can report a broken install instead of failing.</summary>
public sealed record InstallProbeResult(
    string? Root,
    bool Usable,
    IReadOnlyList<InstallProbeFinding> Findings)
{
    /// <summary>Every finding's message, in declaration order.</summary>
    public IReadOnlyList<string> Problems => Findings.Select(finding => finding.Message).ToArray();

    /// <summary>The "nothing found at all" answer for a root that does not exist.</summary>
    public static InstallProbeResult Missing(string root) => new(
        null,
        false,
        [new InstallProbeFinding("missing-root", $"'{root}' does not exist.", root)]);
}

/// <summary>Checks one candidate directory against a declared layout. It reads metadata only, never
/// follows a reparse point and never writes; a probe that cannot read a path reports it rather than
/// guessing.</summary>
public static class InstallProbe
{
    /// <summary>How many wrapper directories below a candidate root are tried. Launchers nest a game
    /// one level down (<c>&lt;root&gt;/Games</c>, <c>&lt;root&gt;/Game</c>), never deeper.</summary>
    public const int WrapperDepth = 1;

    /// <summary>Inspects exactly <paramref name="root"/>; a nested game is not searched.</summary>
    public static InstallProbeResult Inspect(string root, InstallProbeLayout layout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(layout.Executable);

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new InstallProbeResult(
                null,
                false,
                [new InstallProbeFinding("missing-root", exception.Message, root)]);
        }

        if (!Directory.Exists(full))
            return InstallProbeResult.Missing(full);

        var findings = new List<InstallProbeFinding>();
        ProbeExecutable(full, layout, findings);
        foreach (var directory in layout.Directories ?? [])
        {
            if (!Directory.Exists(Path.Combine(full, directory)))
            {
                findings.Add(new InstallProbeFinding(
                    "missing-directory",
                    $"'{directory}' is missing from '{full}'.",
                    directory));
            }
        }

        foreach (var file in layout.Files ?? [])
        {
            if (!File.Exists(Path.Combine(full, file)))
                {
                findings.Add(new InstallProbeFinding(
                    "missing-file", $"'{file}' is missing from '{full}'.", file));
            }
        }

        return new InstallProbeResult(full, findings.Count == 0, findings);
    }

    /// <summary>Tries <paramref name="candidate"/> and then one wrapper directory below it, in
    /// ordinal order, and returns the first tree that satisfies the layout. A candidate that
    /// satisfies it wins even when a sibling also would.</summary>
    public static InstallProbeResult Find(string candidate, InstallProbeLayout layout)
    {
        var direct = Inspect(candidate, layout);
        if (direct.Usable)
            return direct;

        if (!Directory.Exists(Clean(candidate)))
            return direct;

        var wrappers = Children(candidate);
        foreach (var wrapper in wrappers)
        {
            var nested = Inspect(wrapper, layout);
            if (nested.Usable)
                return nested;
        }

        return direct;
    }

    /// <summary>True when the executable exists and meets the declared minimum size.</summary>
    public static bool ExecutableLooksReal(
        string root,
        InstallProbeLayout layout,
        out InstallProbeFinding? finding)
    {
        var findings = new List<InstallProbeFinding>();
        ProbeExecutable(Clean(root), layout, findings);
        finding = findings.FirstOrDefault();
        return findings.Count == 0;
    }

    private static void ProbeExecutable(
        string root,
        InstallProbeLayout layout,
        List<InstallProbeFinding> findings)
    {
        var executable = Path.Combine(root, layout.Executable);
        FileInfo info;
        try
        {
            info = new FileInfo(executable);
            if (!info.Exists)
            {
                findings.Add(new InstallProbeFinding(
                    "missing-executable",
                    $"'{layout.Executable}' is missing from '{root}'.",
                    layout.Executable));
                return;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            findings.Add(new InstallProbeFinding(
                "missing-executable",
                $"'{layout.Executable}' cannot be inspected: {exception.Message}",
                layout.Executable));
            return;
        }

        if (layout.MinimumExecutableBytes > 0 && info.Length < layout.MinimumExecutableBytes)
        {
            findings.Add(new InstallProbeFinding(
                "executable-too-small",
                $"'{layout.Executable}' is {info.Length.ToString(CultureInfo.InvariantCulture)} "
                + $"bytes; at least {layout.MinimumExecutableBytes.ToString(CultureInfo.InvariantCulture)} "
                + "are required, so this looks like a stub rather than the client.",
                layout.Executable));
        }
    }

    private static string Clean(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static IEnumerable<string> Children(string candidate)
    {
        string[] children;
        try
        {
            children = Directory.GetDirectories(candidate);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return children.Order(StringComparer.Ordinal);
    }
}
