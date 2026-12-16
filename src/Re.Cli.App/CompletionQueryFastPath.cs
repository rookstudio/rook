using Re.Platform.Local;
using Respect.CommandLine;

namespace Re.Cli.App;

/// <summary>Answers direct shell-protocol completion queries from the local snapshot before the
/// launcher opens the product store, composes modules or starts host services.</summary>
internal static class CompletionQueryFastPath
{
    private const string ApplicationName = "rl";

    private static readonly HashSet<string> NeutralGlobalFlags = new(StringComparer.Ordinal)
    {
        "--json",
        "--no-color",
    };

    /// <summary>Extracts the line from a direct <c>rl completion complete -- &lt;line&gt;</c>
    /// request. Bootstrap options are consumed by the same scanner the launcher uses; shell
    /// scripts, help, version, other commands and malformed forms do not match.</summary>
    internal static bool TryParse(IReadOnlyList<string> args, out string line)
    {
        ArgumentNullException.ThrowIfNull(args);
        line = string.Empty;

        var scan = CliArguments.Scan(args);
        if (scan.HasErrors)
            return false;

        var profile = CliArguments.BootstrapValue(scan, "profile", out var profileError);
        var root = CliArguments.BootstrapValue(scan, "root", out var rootError);
        if (profileError is not null || rootError is not null)
            return false;
        if (profile is not null && root is not null)
            return false;

        var positionals = new List<string>(3);
        var terminated = false;
        foreach (var token in scan.Remaining)
        {
            var text = token.Text;
            if (!terminated && string.Equals(text, "--", StringComparison.Ordinal))
            {
                terminated = true;
                continue;
            }
            if (!terminated)
            {
                if (NeutralGlobalFlags.Contains(text))
                    continue;
                if (text.Length > 0 && text[0] == '-')
                    return false;
            }
            positionals.Add(text);
            if (positionals.Count > 3)
                return false;
        }

        if (positionals.Count != 3
            || !string.Equals(positionals[0], "completion", StringComparison.Ordinal)
            || !string.Equals(positionals[1], "complete", StringComparison.Ordinal))
        {
            return false;
        }

        line = positionals[2];
        return true;
    }

    /// <summary>Reads the snapshot for this profile and answers the query. A missing, corrupt,
    /// stale or unreadable snapshot is a miss so the caller can run the active path.</summary>
    internal static bool TryComplete(
        IReadOnlyList<string> args,
        ProductPaths paths,
        out string response)
    {
        ArgumentNullException.ThrowIfNull(paths);
        response = string.Empty;
        if (!TryParse(args, out var line))
            return false;

        string snapshotPath;
        try
        {
            snapshotPath = CompletionProfilePaths.ForProductPaths(paths);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }

        if (!File.Exists(snapshotPath))
            return false;

        string? completed;
        try
        {
            if (!CompletionSnapshot.TryComplete(
                    snapshotPath, ApplicationName, line, out completed))
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(completed))
            return false;

        response = completed;
        return true;
    }

    /// <summary>Writes the exact protocol response on a snapshot hit and reports whether the
    /// query was answered. A false return leaves the writer untouched for the active path.</summary>
    internal static bool TryWrite(
        IReadOnlyList<string> args,
        ProductPaths paths,
        TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!TryComplete(args, paths, out var response))
            return false;
        output.Write(response);
        return true;
    }
}
