using System.Collections.Frozen;
using System.Text.Json.Serialization;

namespace Re.Product.Api;

/// <summary>A bounded, ordinal-sorted snapshot of closed application-install trigger ids observed
/// by the host. Triggers are discovery suggestions only and never authority or consent; the
/// snapshot carries no paths, commands or per-probe observations. Missing or null
/// <see cref="Triggers"/> normalize to an empty read-only list.</summary>
public sealed record ApplicationInstallTriggerSnapshot
{
    /// <summary>Creates a snapshot, normalizing a null trigger list to empty.</summary>
    [JsonConstructor]
    public ApplicationInstallTriggerSnapshot(
        IReadOnlyList<string>? Triggers,
        DateTimeOffset ObservedAt,
        bool FromCache)
    {
        this.Triggers = Triggers ?? [];
        this.ObservedAt = ObservedAt;
        this.FromCache = FromCache;
    }

    /// <summary>Detected closed trigger tokens in ordinal order.</summary>
    public IReadOnlyList<string> Triggers
    {
        get => _triggers;
        init => _triggers = value ?? [];
    }

    private readonly IReadOnlyList<string> _triggers = [];

    /// <summary>When the host observed the trigger state.</summary>
    public DateTimeOffset ObservedAt { get; init; }

    /// <summary>Whether the host served the result from its TTL cache.</summary>
    public bool FromCache { get; init; }

    /// <summary>Maximum number of trigger tokens a canonical snapshot carries.</summary>
    public const int MaximumTriggers = 32;

    /// <summary>Maximum length of one trigger token.</summary>
    public const int MaximumTriggerLength = 64;
}

/// <summary>The closed application-install trigger vocabulary and canonical snapshot helper shared
/// by the host adapter and typed application API. A trigger is a discovery suggestion only and
/// never authorizes installation or execution.</summary>
public static class ApplicationInstallTriggerVocabulary
{
    /// <summary>The Discord application-installed trigger.</summary>
    public const string AppInstalledDiscord = "app-installed:discord";

    /// <summary>The Epic Games Launcher application-installed trigger.</summary>
    public const string AppInstalledEpic = "app-installed:epic";

    /// <summary>The Steam application-installed trigger.</summary>
    public const string AppInstalledSteam = "app-installed:steam";

    /// <summary>The closed vocabulary in canonical ordinal order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        AppInstalledDiscord,
        AppInstalledEpic,
        AppInstalledSteam,
    ];

    private static readonly FrozenSet<string> Known =
        All.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>True when <paramref name="trigger"/> is one of the closed known trigger tokens.</summary>
    public static bool IsKnown(string? trigger) =>
        trigger is not null && Known.Contains(trigger);

    /// <summary>True when <paramref name="trigger"/> follows the bounded lower-case
    /// <c>namespace:name</c> token grammar, regardless of whether it is in the closed vocabulary.</summary>
    public static bool IsValidToken(string? trigger)
    {
        if (trigger is null
            || trigger.Length is 0 or > ApplicationInstallTriggerSnapshot.MaximumTriggerLength)
        {
            return false;
        }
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

    /// <summary>Normalizes a host trigger sequence to the closed vocabulary: trims, validates the
    /// token grammar and closed vocabulary, deduplicates, sorts ordinally and keeps at most
    /// <see cref="ApplicationInstallTriggerSnapshot.MaximumTriggers"/> lexicographically first
    /// tokens regardless of input order.</summary>
    public static ApplicationInstallTriggerSnapshot Canonicalize(
        IEnumerable<string>? triggers,
        DateTimeOffset observedAt,
        bool fromCache) =>
        Canonicalize(triggers, Known, observedAt, fromCache);

    internal static ApplicationInstallTriggerSnapshot Canonicalize(
        IEnumerable<string>? triggers,
        IReadOnlySet<string> allowed,
        DateTimeOffset observedAt,
        bool fromCache)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var unique = new SortedSet<string>(StringComparer.Ordinal);
        if (triggers is not null)
        {
            foreach (var raw in triggers)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                var token = raw.Trim();
                if (!IsValidToken(token) || !allowed.Contains(token))
                    continue;
                unique.Add(token);
            }
        }

        var count = Math.Min(unique.Count, ApplicationInstallTriggerSnapshot.MaximumTriggers);
        var bounded = new string[count];
        var index = 0;
        foreach (var token in unique)
        {
            if (index >= count)
                break;
            bounded[index++] = token;
        }

        return new ApplicationInstallTriggerSnapshot(
            Array.AsReadOnly(bounded),
            observedAt,
            fromCache);
    }
}
