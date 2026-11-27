using Re.Product;

namespace Re.Cli.App;

/// <summary>Minecraft's fetch-page logo: the creeper face, drawn as a green block field with the
/// eyes and mouth cut out, so it reads on any terminal background. Three shades top to bottom keep
/// the flat game texture from looking like a filled rectangle. The picture is data — the surface
/// still owns where the logo sits and how it is centred.</summary>
internal static class MinecraftLogo
{
    private const string Crown = "#8bc34a";
    private const string Face = "#7cb342";
    private const string Jaw = "#689f38";

    /// <summary>Rows top to bottom, 32 cells by 16 lines: an 8×8 creeper texture with every
    /// texture pixel drawn four cells wide and two lines tall, so the face reads square.</summary>
    public static FetchArt Art { get; } = new(
    [
        Row("████████████████████████████████", Crown),
        Row("████████████████████████████████", Crown),
        Row("████        ████████        ████", Face),
        Row("████        ████████        ████", Face),
        Row("████        ████████        ████", Face),
        Row("████        ████████        ████", Face),
        Row("████████████████████████████████", Face),
        Row("████████████████████████████████", Face),
        Row("████                        ████", Jaw),
        Row("████                        ████", Jaw),
        Row("████████                ████████", Jaw),
        Row("████████                ████████", Jaw),
        Row("████████    ████████    ████████", Jaw),
        Row("████████    ████████    ████████", Jaw),
        Row("████████    ████████    ████████", Jaw),
        Row("████████    ████████    ████████", Jaw),
    ]);

    private static FetchArtLine Row(string text, string color) => new(text, color);
}
