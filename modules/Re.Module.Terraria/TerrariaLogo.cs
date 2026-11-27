using Re.Product;

namespace Re.Module.Terraria;

/// <summary>Terraria's fetch-page logo: a world tree — a broad canopy over a textured trunk, the
/// silhouette the game's own art is built around. Plain characters and colours only; the surface
/// places it.</summary>
internal static class TerrariaLogo
{
    private const string Canopy = "#7cb342";
    private const string CanopyShade = "#689f38";
    private const string Bark = "#795548";
    private const string BarkLight = "#8d6e63";
    private const string Root = "#6d4c41";

    /// <summary>Rows top to bottom, 24 cells wide by 18 lines.</summary>
    public static FetchArt Art { get; } = new(
    [
        Layer("          ", "████", "          ", Canopy),
        Layer("        ", "████████", "        ", Canopy),
        Layer("      ", "████████████", "      ", Canopy),
        Layer("     ", "██████████████", "     ", Canopy),
        Layer("    ", "████████████████", "    ", Canopy),
        Layer("   ", "██████████████████", "   ", Canopy),
        Layer("  ", "████████████████████", "  ", Canopy),
        Layer(" ", "██████████████████████", " ", Canopy),
        Layer("  ", "████████████████████", "  ", CanopyShade),
        Layer("    ", "████████████████", "    ", CanopyShade),
        Layer("       ", "██████████", "       ", CanopyShade),
        Trunk("         "),
        Trunk("         "),
        Trunk("         "),
        Trunk("         "),
        new(
        [
            new FetchArtRun("        ", null),
            new FetchArtRun("███", Bark),
            new FetchArtRun("▒▒", BarkLight),
            new FetchArtRun("███", Bark),
            new FetchArtRun("        ", null),
        ]),
        Layer("       ", "██████████", "       ", Root),
        Layer("         ", "██████", "         ", Root),
    ]);

    private static FetchArtLine Layer(string before, string body, string after, string color) => new(
    [
        new FetchArtRun(before, null),
        new FetchArtRun(body, color),
        new FetchArtRun(after, null),
    ]);

    private static FetchArtLine Trunk(string indent) => new(
    [
        new FetchArtRun(indent, null),
        new FetchArtRun("██", Bark),
        new FetchArtRun("▒▒", BarkLight),
        new FetchArtRun("██", Bark),
        new FetchArtRun(indent, null),
    ]);
}
