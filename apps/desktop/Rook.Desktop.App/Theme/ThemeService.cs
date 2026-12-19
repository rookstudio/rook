using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Rook.Desktop.App.Theme;

/// <summary>Applies persisted theme identifiers to the Avalonia application theme variant. The
/// supported closed token set is <c>system</c>, <c>light</c> and <c>dark</c>.</summary>
public sealed class ThemeService
{
    /// <summary>The supported theme identifiers in display order.</summary>
    public static IReadOnlyList<string> AvailableThemes { get; } = ["system", "light", "dark"];

    /// <summary>The currently applied normalized theme identifier.</summary>
    public string CurrentThemeId { get; private set; } = "system";

    /// <summary>Normalizes an arbitrary preference token to a supported theme identifier.</summary>
    public static string Normalize(string? themeId) =>
        themeId is "light" or "dark" ? themeId : "system";

    /// <summary>Applies a theme identifier to the supplied or current application.</summary>
    public void Apply(string? themeId, Application? application = null)
    {
        CurrentThemeId = Normalize(themeId);
        var target = application ?? Application.Current;
        if (target is null)
            return;
        var variant = CurrentThemeId switch
        {
            "dark" => ThemeVariant.Dark,
            "light" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
        if (Dispatcher.UIThread.CheckAccess())
        {
            target.RequestedThemeVariant = variant;
            return;
        }
        Dispatcher.UIThread.Post(() => target.RequestedThemeVariant = variant);
    }
}
