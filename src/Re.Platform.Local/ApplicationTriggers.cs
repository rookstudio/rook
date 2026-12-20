using Re.Product.Api;

namespace Re.Platform.Local;

/// <summary>The closed trigger vocabulary shared by signed registry metadata and the host's
/// bounded application-presence detector. A trigger is a discovery suggestion only: it never
/// authorizes a package download, install or execution.</summary>
public static class ApplicationTriggerIds
{
    /// <summary>The Steam application-installed trigger.</summary>
    public const string AppInstalledSteam = ApplicationInstallTriggerVocabulary.AppInstalledSteam;

    /// <summary>The Discord application-installed trigger.</summary>
    public const string AppInstalledDiscord = ApplicationInstallTriggerVocabulary.AppInstalledDiscord;

    /// <summary>The Epic Games Launcher application-installed trigger.</summary>
    public const string AppInstalledEpic = ApplicationInstallTriggerVocabulary.AppInstalledEpic;

    /// <summary>Maximum trigger entries a single registry offer may declare.</summary>
    public const int MaximumPerOffer = 8;

    /// <summary>Maximum length of one trigger token.</summary>
    public const int MaximumLength = ApplicationInstallTriggerSnapshot.MaximumTriggerLength;

    /// <summary>The closed vocabulary in canonical ordinal order.</summary>
    public static IReadOnlyList<string> All => ApplicationInstallTriggerVocabulary.All;

    /// <summary>True when <paramref name="trigger"/> is one of the closed known trigger tokens.</summary>
    public static bool IsKnown(string? trigger) =>
        ApplicationInstallTriggerVocabulary.IsKnown(trigger);

    /// <summary>True when <paramref name="trigger"/> follows the bounded lower-case
    /// <c>namespace:name</c> token grammar, regardless of whether it is in the known vocabulary.</summary>
    public static bool IsValidToken(string? trigger) =>
        ApplicationInstallTriggerVocabulary.IsValidToken(trigger);
}
