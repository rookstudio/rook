using System.Globalization;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Display metadata is never an install selector or a source of grants.</summary>
public sealed record ContentPresentation(string Caption, string? Description, string? ReadOnlyReason, string? ProjectUrl)
{
    internal static ContentPresentation From(IReadOnlyDictionary<string, string> facts, string? version, string? source,
        string? badgeDescription = null)
    {
        var author = facts.GetValueOrDefault("author");
        var size = Number(facts, "size");
        var downloads = Number(facts, "downloads");
        var caption = string.Join("  ·  ", new[]
        {
            author, version, source,
            size > 0 ? size >= 1048576 ? $"{size / 1048576d:0.#} MiB" : $"{Math.Ceiling(size / 1024d):N0} KiB" : null,
            downloads == 1 ? "1 download" : downloads > 1 ? $"{downloads:N0} downloads" : null,
        }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase));
        var url = facts.GetValueOrDefault("projectUrl");
        var description = facts.GetValueOrDefault("description");
        var reason = facts.GetValueOrDefault("readOnlyReason");
        return new(caption, description == badgeDescription ? null : description,
            reason == badgeDescription || reason == description ? null : reason,
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 ? url : null);
    }

    private static long Number(IReadOnlyDictionary<string, string> facts, string key) =>
        long.TryParse(facts.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
