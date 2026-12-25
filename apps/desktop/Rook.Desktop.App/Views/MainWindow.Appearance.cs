using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

public partial class MainWindow
{
    private sealed record AccentSet(ImmutableSolidColorBrush Ink, ImmutableSolidColorBrush Soft,
        ImmutableSolidColorBrush Tint, ImmutableSolidColorBrush Pressed)
    {
        internal AccentSet(Color color) : this(new(color), new(color, .10), new(color, .16), new(color, .22)) { }
    }

    // Keep the hue across theme changes, not the luminance. Accent is also used for small text.
    private static readonly (string Id, AccentSet Light, AccentSet Dark)[] Accents =
    [
        ("ember",  new(Color.Parse("#B53F09")), new(Color.Parse("#FF793D"))),
        ("rose",   new(Color.Parse("#B32660")), new(Color.Parse("#FF83AA"))),
        ("iris",   new(Color.Parse("#7042BA")), new(Color.Parse("#B79AFF"))),
        ("sky",    new(Color.Parse("#1762AC")), new(Color.Parse("#78BAFF"))),
        ("lagoon", new(Color.Parse("#006F71")), new(Color.Parse("#54D5CB"))),
        ("moss",   new(Color.Parse("#42712C")), new(Color.Parse("#A3D77A"))),
    ];

    private void ApplyPalette()
    {
        if (DataContext is not ShellWindowViewModel shell) return;
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        var current = dark ? Accents[0].Dark : Accents[0].Light;
        foreach (var (id, day, night) in Accents)
        {
            var set = dark ? night : day;
            Resources["Swatch." + id] = set.Ink;
            if (id == shell.SelectedAccent) current = set;
        }
        Resources["RespectAccentBrush"] = current.Ink;
        Resources["RespectOnAccentBrush"] = dark ? Brushes.Black : Brushes.White;
        Resources["RespectAccentSoftBrush"] = current.Soft;
        Resources["RespectAccentTintBrush"] = current.Tint;
        Resources["RespectAccentPressedBrush"] = current.Pressed;
    }

    private void ApplyIcons(ShellWindowViewModel shell)
    {
        Resources["RespectGlyphVariant"] = shell.SelectedGlyphStyle;
        Resources["RespectGlyphMotion"] = shell.AnimateGlyphs;
    }
}
