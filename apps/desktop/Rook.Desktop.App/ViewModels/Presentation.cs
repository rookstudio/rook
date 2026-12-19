using System.Globalization;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Small formatting helpers shared by App projections. They only map semantic Core
/// tokens to display strings; they never mutate product state.</summary>
public static class Presentation
{
    /// <summary>Maps a semantic Core tone to a lowercase token used by styles and tests.</summary>
    public static string Tone(StatusTone tone) => tone switch
    {
        StatusTone.Positive => "positive",
        StatusTone.Warning => "warning",
        StatusTone.Error => "error",
        _ => "neutral",
    };

    /// <summary>Maps a severity to a lowercase token.</summary>
    public static string SeverityToken(ApiSeverity severity) => severity switch
    {
        ApiSeverity.Error => "error",
        ApiSeverity.Warning => "warning",
        _ => "info",
    };

    /// <summary>Formats a fraction as a whole percentage.</summary>
    public static string Percent(double fraction)
    {
        if (!double.IsFinite(fraction))
            fraction = 0;
        var clamped = Math.Clamp(fraction, 0, 1);
        return ((int)Math.Round(clamped * 100, MidpointRounding.AwayFromZero)).ToString(
            CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>Formats structured details deterministically.</summary>
    public static string FormatDetails(IReadOnlyDictionary<string, string>? details)
    {
        if (details is null || details.Count == 0)
            return string.Empty;
        return string.Join(
            " · ",
            details.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}: {pair.Value}"));
    }

    /// <summary>Formats a timestamp for display.</summary>
    public static string Timestamp(DateTimeOffset? value) =>
        value is { } at
            ? at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>Formats a byte count deterministically.</summary>
    public static string Bytes(long value) => value switch
    {
        < 1024 => value.ToString(CultureInfo.InvariantCulture) + " B",
        < 1024 * 1024 => (value / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KiB",
        _ => (value / (1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture) + " MiB",
    };
}
