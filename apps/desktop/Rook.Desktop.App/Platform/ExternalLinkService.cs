using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace Rook.Desktop.App.Platform;

/// <summary>Opens informational URIs through the platform launcher only when the scheme is
/// <c>http</c> or <c>https</c>. Every other scheme is refused before reaching the platform.</summary>
public class ExternalLinkService
{
    private TopLevel? _topLevel;

    /// <summary>Binds the main window used for platform launcher requests.</summary>
    public void Attach(TopLevel topLevel) => _topLevel = topLevel;

    /// <summary>Whether a URI is an absolute http or https URI safe to open externally.</summary>
    public static bool IsAllowed(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;
        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Opens an allowlisted URI; returns false for refused or unlaunchable values.</summary>
    public async Task<bool> OpenAsync(string? value)
    {
        if (!IsAllowed(value))
            return false;
        return await OpenAllowedAsync(new Uri(value!, UriKind.Absolute)).ConfigureAwait(true);
    }

    /// <summary>Platform launch implementation; tests may override to record launch requests.</summary>
    protected virtual async Task<bool> OpenAllowedAsync(Uri uri)
    {
        var top = _topLevel
            ?? (Avalonia.Application.Current?.ApplicationLifetime
                as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (top is null)
            return false;
        try
        {
            return await top.Launcher.LaunchUriAsync(uri).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }
}
