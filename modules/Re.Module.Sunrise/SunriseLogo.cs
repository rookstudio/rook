using Re.Product;

namespace Re.Cli.App;

/// <summary>Sunrise's fetch-page logo: a sun rising over water, drawn in rays and block arcs. Plain
/// characters and colours only; the surface places it.</summary>
internal static class SunriseLogo
{
    private const string Ray = "#ffb74d";
    private const string Sun = "#ffd54f";
    private const string Horizon = "#4fc3f7";
    private const string Water = "#4dd0e1";

    /// <summary>Rows top to bottom, 30 cells wide by 12 lines.</summary>
    public static FetchArt Art { get; } = new(
    [
        Row("            \\    |    //            ", Ray),
        Row("             \\   |   //             ", Ray),
        Row("              \\  |  //              ", Ray),
        Row("               \\ | //               ", Ray),
        Row("                \\|//                ", Ray),
        Row("           ▄▄▄▄▄▄▄▄▄▄▄▄▄            ", Sun),
        Row("         ▄███████████████▄          ", Sun),
        Row("       ▄███████████████████▄        ", Sun),
        Row("      ███████████████████████       ", Sun),
        Row("     █████████████████████████      ", Sun),
        Row("  ▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀▀  ", Horizon),
        Row("   ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~    ", Water),
    ]);

    private static FetchArtLine Row(string text, string color) => new(text, color);
}
