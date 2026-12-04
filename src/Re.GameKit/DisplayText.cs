namespace Re.GameKit;

/// <summary>Small, stable display transforms shared by every product surface. These are not a
/// general formatting library: a path is shortened only against the user's home and a play time is
/// rendered as minutes or hours, so two games cannot disagree about the same fact.</summary>
public static class DisplayText
{
    /// <summary>Replaces the current user's home prefix with <c>~</c>. A null or empty path is
    /// returned unchanged; a missing home also leaves the path alone.</summary>
    public static string? Home(string? path) =>
        Home(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>Replaces a supplied home prefix with <c>~</c>. The explicit home keeps this
    /// testable without mutating the process environment.</summary>
    public static string? Home(string? path, string? home)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(home))
            return path;
        var normalizedHome = Path.TrimEndingDirectorySeparator(home);
        if (string.Equals(path, normalizedHome, StringComparison.Ordinal))
            return "~";
        var prefix = normalizedHome + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal)
            ? "~" + path[normalizedHome.Length..]
            : path;
    }

    /// <summary>Renders a non-negative play time as whole minutes or hours and minutes. The
    /// zero value is caller-chosen because a library card says "never" while a game card says
    /// "0m".</summary>
    public static string Playtime(
        long seconds,
        string zero = "0m",
        bool padMinutes = false)
    {
        if (seconds <= 0)
            return zero;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}h " + (padMinutes ? span.Minutes.ToString("00") : span.Minutes.ToString()) + "m"
            : span.Minutes.ToString() + "m";
    }

    /// <summary>Renders a library play time, where no recorded time means "never".</summary>
    public static string PlaytimeOrNever(long seconds) =>
        Playtime(seconds, zero: "never", padMinutes: true);
}
