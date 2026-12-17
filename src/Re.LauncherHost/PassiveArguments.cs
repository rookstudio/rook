namespace Re.LauncherHost;

/// <summary>One passive argument scanner shared by the passive router and the library matcher:
/// global/bootstrap scanning happens through <see cref="CliArguments"/>, and this only extracts the
/// positional command words while skipping options that consume a following value.</summary>
internal static class PassiveArguments
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "--query",
        "--category",
        "--tag",
        "--genre",
        "--platform",
        "--runner",
        "--runner-kind",
        "--sort",
        "--limit",
        "--output",
        "--profile",
        "--root",
        "--frontend",
        "--cache",
    };

    internal static bool HasEarlyHelpOrVersion(IReadOnlyList<string> remaining) =>
        remaining.Any(value => value is "--help" or "-h" or "--version");

    internal static List<string> Positionals(IReadOnlyList<string> remaining)
    {
        var positional = new List<string>(3);
        var skipValue = false;
        foreach (var value in remaining)
        {
            if (skipValue)
            {
                skipValue = false;
                if (string.Equals(value, "--", StringComparison.Ordinal))
                    break;
                continue;
            }
            if (string.Equals(value, "--", StringComparison.Ordinal))
                break;
            if (value.Length == 0 || value[0] == '-')
            {
                if (ValueOptions.Contains(value))
                    skipValue = true;
                continue;
            }
            positional.Add(value);
        }
        return positional;
    }
}
