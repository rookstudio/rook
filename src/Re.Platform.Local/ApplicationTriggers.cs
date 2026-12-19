using System.Collections.Frozen;

namespace Re.Platform.Local;

/// <summary>The closed trigger vocabulary shared by signed registry metadata and the host's
/// bounded application-presence detector. A trigger is a discovery suggestion only: it never
/// authorizes a package download, install or execution.</summary>
public static class ApplicationTriggerIds
{
    /// <summary>The Steam application-installed trigger.</summary>
    public const string AppInstalledSteam = "app-installed:steam";

    /// <summary>The Discord application-installed trigger.</summary>
    public const string AppInstalledDiscord = "app-installed:discord";

    /// <summary>The Epic Games Launcher application-installed trigger.</summary>
    public const string AppInstalledEpic = "app-installed:epic";

    /// <summary>Maximum trigger entries a single registry offer may declare.</summary>
    public const int MaximumPerOffer = 8;

    /// <summary>Maximum length of one trigger token.</summary>
    public const int MaximumLength = 64;

    /// <summary>The closed vocabulary in canonical ordinal order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        AppInstalledDiscord,
        AppInstalledEpic,
        AppInstalledSteam,
    ];

    private static readonly FrozenSet<string> Known = All.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>True when <paramref name="trigger"/> is one of the closed known trigger tokens.</summary>
    public static bool IsKnown(string? trigger) =>
        trigger is not null && Known.Contains(trigger);

    /// <summary>True when <paramref name="trigger"/> follows the bounded lower-case
    /// <c>namespace:name</c> token grammar, regardless of whether it is in the known vocabulary.</summary>
    public static bool IsValidToken(string? trigger)
    {
        if (trigger is null || trigger.Length is 0 or > MaximumLength)
            return false;
        var segmentStart = true;
        var sawSeparator = false;
        foreach (var character in trigger)
        {
            if (character == ':')
            {
                if (segmentStart)
                    return false;
                segmentStart = true;
                sawSeparator = true;
                continue;
            }

            if (segmentStart)
            {
                if (!char.IsAsciiLetterLower(character))
                    return false;
                segmentStart = false;
                continue;
            }

            if (!char.IsAsciiLetterLower(character)
                && !char.IsAsciiDigit(character)
                && character != '-')
            {
                return false;
            }
        }

        return sawSeparator && !segmentStart;
    }
}
