using Re.Product;

namespace Re.Module.Valheim;

/// <summary>The Valheim mark drawn beside the status page. Kept under 28 columns so it fits the
/// narrowest fetch layout.</summary>
internal static class ValheimLogo
{
    internal static readonly FetchArt Art = new(
    [
        new FetchArtLine("        /\\        /\\        ", "#8fa88b"),
        new FetchArtLine("       /  \\______/  \\       ", "#8fa88b"),
        new FetchArtLine("      /   VALHEIM    \\      ", "#c9b37e"),
        new FetchArtLine("     /  ____    ____  \\     ", "#8fa88b"),
        new FetchArtLine("    /  /    \\  /    \\  \\    ", "#6f8a6d"),
        new FetchArtLine("   /__/______\\/______\\__\\   ", "#8fa88b"),
        new FetchArtLine("      |    |    |    |      ", "#6f8a6d"),
        new FetchArtLine("      |    |    |    |      ", "#6f8a6d"),
        new FetchArtLine("     _|____|____|____|_     ", "#556b54"),
    ]);
}
