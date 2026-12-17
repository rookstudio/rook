using System.Text.Json.Serialization;

namespace Rook.Desktop.Core.Preferences;

/// <summary>Locally stored desktop UI preferences. These never contain credentials and are kept
/// separate from daemon product settings.</summary>
public sealed record DesktopPreferences
{
    /// <summary>Window width in device-independent pixels.</summary>
    public int WindowWidth { get; init; } = 1280;

    /// <summary>Window height in device-independent pixels.</summary>
    public int WindowHeight { get; init; } = 800;

    /// <summary>Closed window state token: <c>normal</c>, <c>maximized</c> or <c>minimized</c>.</summary>
    public string WindowState { get; init; } = "normal";

    /// <summary>Serialized last valid shell route token, or null before first navigation.</summary>
    public string? LastRoute { get; init; }

    /// <summary>Sidebar width in device-independent pixels.</summary>
    public double SidebarWidth { get; init; } = 240;

    /// <summary>Whether the sidebar is collapsed.</summary>
    public bool SidebarCollapsed { get; init; }

    /// <summary>Whether the operation dock is open.</summary>
    public bool OperationDockOpen { get; init; } = true;

    /// <summary>Theme identifier token (for example <c>system</c>, <c>dark</c>, <c>light</c>).</summary>
    public string ThemeId { get; init; } = "system";

    /// <summary>Locale identifier token (for example <c>system</c> or <c>en</c>).</summary>
    public string Locale { get; init; } = "system";

    internal DesktopPreferences Sanitize()
    {
        var width = WindowWidth is >= 320 and <= 10000 ? WindowWidth : 1280;
        var height = WindowHeight is >= 240 and <= 10000 ? WindowHeight : 800;
        var sidebar = double.IsFinite(SidebarWidth) && SidebarWidth is >= 100 and <= 2000
            ? SidebarWidth
            : 240;
        var windowState = WindowState is "normal" or "maximized" or "minimized"
            ? WindowState
            : "normal";
        return this with
        {
            WindowWidth = width,
            WindowHeight = height,
            WindowState = windowState,
            SidebarWidth = sidebar,
            LastRoute = string.IsNullOrWhiteSpace(LastRoute) ? null : LastRoute,
            ThemeId = string.IsNullOrWhiteSpace(ThemeId) ? "system" : ThemeId,
            Locale = string.IsNullOrWhiteSpace(Locale) ? "system" : Locale,
        };
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(DesktopPreferences))]
internal sealed partial class DesktopPreferencesJsonContext : JsonSerializerContext;
