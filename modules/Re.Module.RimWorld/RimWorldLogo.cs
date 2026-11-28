using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>RimWorld's own small mark, drawn beside the fetch-style status page. Every line stays
/// within 28 columns so the shared renderer can place it without measurement surprises.</summary>
internal static class RimWorldLogo
{
    public static FetchArt Art { get; } = new(
    [
        new FetchArtLine("         .-''''''-.        ", "#8bc34a"),
        new FetchArtLine("      .'            '.     ", "#7cb342"),
        new FetchArtLine("     /    .------.    \\    ", "#7cb342"),
        new FetchArtLine("    |    /  .--.  \\    |   ", "#689f38"),
        new FetchArtLine("    |   |  /    \\  |   |   ", "#689f38"),
        new FetchArtLine("    |   |  \\    /  |   |   ", "#558b2f"),
        new FetchArtLine("     \\   \\  '--'  /   /    ", "#558b2f"),
        new FetchArtLine("      '.  '------'  .'     ", "#33691e"),
        new FetchArtLine("        '-._____.-'        ", "#33691e"),
        new FetchArtLine("  .--..--'         '--..--.", "#aed581"),
        new FetchArtLine(" /________________________\\", "#8bc34a"),
        new FetchArtLine("  '--'--.           .--'--' ", "#aed581"),
        new FetchArtLine("         '-.___.-'         ", "#7cb342"),
        new FetchArtLine("            | |            ", "#558b2f"),
        new FetchArtLine("           /   \\           ", "#33691e"),
    ]);
}
