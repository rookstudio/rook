using System.Text.Json.Serialization;
using Re.Vocab.Core;

namespace Re.Product;

/// <summary>A status page in the fetch-tool idiom: a heading, an optional emblem and groups of
/// labelled facts, signed off with the one command that moves the setup forward.
/// <para>The vocabulary names content and meaning only — never a glyph, a colour or a box drawing —
/// so the terminal renders every ecosystem's status page through one layout and a new game adds
/// facts, never drawing code. A result carries a <see cref="FetchView"/> beside its flat fields:
/// <c>--json</c> keeps reading the fields, a rich surface draws the page, a plain one prints the
/// fields.</para></summary>
/// <param name="Heading">The page heading: what this page is about, such as an account
/// and the selected instance.</param>
/// <param name="Sections">The groups of facts, top to bottom.</param>
public sealed record FetchView(string Heading, IReadOnlyList<FetchSection> Sections)
{
    /// <summary>The command that moves the setup forward, shown after the facts; null when the
    /// page has nothing to recommend.</summary>
    public string? Next { get; init; }

    /// <summary>The emblem drawn beside the page; null falls back to an emblem derived from the
    /// heading.</summary>
    public FetchEmblem? Emblem { get; init; }

    /// <summary>ASCII art drawn in place of the generated emblem — a game's own logo, the way a
    /// fetch tool draws the platform's mark. Null draws no emblem; the surface never invents block
    /// letters from the heading.</summary>
    public FetchArt? Art { get; init; }
}

/// <summary>A logo drawn beside a fetch page as lines of coloured text runs. The art is plain
/// characters and colours — no layout, no glyph vocabulary — so a game owns its picture while the
/// surface still owns where and how it sits.</summary>
/// <param name="Lines">The art from top to bottom; every line is drawn as-is.</param>
public sealed record FetchArt(IReadOnlyList<FetchArtLine> Lines)
{
    /// <summary>Builds a 32 by 16 cell emblem from a 32 by 32 indexed sprite.
    /// A dot is transparent and letters A through Z select palette entries.</summary>
    public static FetchArt FromPixels(IReadOnlyList<string> palette, string[] pixels) =>
        FromPixels(palette, pixels, halfSize: false);

    internal static FetchArt FromPixels(IReadOnlyList<string> palette, string[] pixels, bool halfSize)
    {
        if (pixels.Length != 32 || pixels.Any(row => row.Length != 32))
            throw new ArgumentException("A fetch sprite must be 32 by 32 pixels.", nameof(pixels));

        string? Ink(char pixel) => pixel == '.' ? null
            : pixel >= 'A' && pixel <= 'Z' && pixel - 'A' < palette.Count ? palette[pixel - 'A']
            : throw new ArgumentException($"Unknown sprite colour '{pixel}'.", nameof(pixels));

        var lines = new List<FetchArtLine>();
        var step = halfSize ? 2 : 1;
        for (var y = 0; y < pixels.Length; y += 2 * step)
        {
            var runs = new List<FetchArtRun>();
            for (var x = 0; x < pixels[y].Length; x += step)
            {
                var top = Ink(pixels[y][x]);
                var bottom = Ink(pixels[y + step][x]);
                var cell = (top, bottom) switch
                {
                    (null, null) => new FetchArtRun(" "),
                    (null, _) => new FetchArtRun("▄", bottom),
                    (_, null) => new FetchArtRun("▀", top),
                    _ when top == bottom => new FetchArtRun("█", top),
                    _ => new FetchArtRun("▀", top) { Background = bottom },
                };
                if (runs.Count > 0 && runs[^1].Color == cell.Color
                    && runs[^1].Background == cell.Background)
                    runs[^1] = runs[^1] with { Text = runs[^1].Text + cell.Text };
                else
                    runs.Add(cell);
            }

            lines.Add(new FetchArtLine(runs));
        }

        return new FetchArt(lines);
    }
}

/// <summary>One art line: runs of text, each with an optional colour, concatenated left to
/// right.</summary>
/// <param name="Runs">The coloured pieces of the line, in order.</param>
[method: JsonConstructor]
public sealed record FetchArtLine(IReadOnlyList<FetchArtRun> Runs)
{
    /// <summary>A single-colour line, the common case.</summary>
    public FetchArtLine(string text, string? color = null)
        : this([new FetchArtRun(text, color)])
    {
    }
}

/// <summary>One coloured run of art text. The colour is a <c>#rgb</c> or <c>#rrggbb</c> literal; an
/// unset or malformed colour draws the run in the terminal's default foreground.</summary>
/// <param name="Text">The characters to draw, spaces included.</param>
/// <param name="Color">The run's colour, or null for the default.</param>
public sealed record FetchArtRun(string Text, string? Color = null)
{
    /// <summary>Optional lower pixel colour for a two-colour half block.</summary>
    public string? Background { get; init; }
}

/// <summary>The stable identity drawn beside a fetch page: the name a surface may use as metadata
/// and the seed its accent colour derives from. A page's visible mark comes only from
/// <see cref="FetchView.Art"/>; the renderer never generates one from this name.</summary>
/// <param name="Name">The name this page identifies, usually the ecosystem's display name.</param>
/// <param name="ColorSeed">A stable seed — the ecosystem id — for the emblem's accent colour.</param>
public sealed record FetchEmblem(string Name, string ColorSeed);

/// <summary>One group of facts under a shared heading, such as every store fact of a
/// store-owned game.</summary>
/// <param name="Title">The heading for this group.</param>
/// <param name="Facts">The labelled facts in display order.</param>
public sealed record FetchSection(string Title, IReadOnlyList<FetchFact> Facts);

/// <summary>One labelled fact: what it is about, the label a person reads, and the value with the
/// meaning a surface colours it by. A null value means "not set" and renders as a dash.</summary>
/// <param name="Icon">What the fact is about; a surface may give its category a visual cue.</param>
/// <param name="Label">The fact's label.</param>
/// <param name="Value">The value text, or null when there is none.</param>
/// <param name="Emphasis">The meaning the value carries; a surface colours the value by it.</param>
public sealed record FetchFact(
    FetchIcon Icon,
    string Label,
    string? Value,
    Emphasis Emphasis = Emphasis.Neutral);

/// <summary>What a <see cref="FetchFact"/> is about. Neutral of any ecosystem: a game picks the
/// closest meaning without depending on a drawing surface.</summary>
public enum FetchIcon
{
    /// <summary>The launcher itself and its version.</summary>
    Launcher,

    /// <summary>The selected account.</summary>
    Account,

    /// <summary>How many accounts exist.</summary>
    Accounts,

    /// <summary>How many instances exist.</summary>
    Instances,

    /// <summary>One named instance or subject.</summary>
    Instance,

    /// <summary>The launcher's data or installation root.</summary>
    Data,

    /// <summary>A path a person may want to open.</summary>
    Path,

    /// <summary>A game or component version.</summary>
    Version,

    /// <summary>A build id or release tag.</summary>
    Build,

    /// <summary>A mod loader and its version.</summary>
    Loader,

    /// <summary>The Java runtime a launch would use.</summary>
    Java,

    /// <summary>Mods: a count or an on/off state.</summary>
    Mods,

    /// <summary>Whether the target is installed and ready.</summary>
    Installed,

    /// <summary>The session a launch would play under.</summary>
    Session,

    /// <summary>A credential or ownership fact.</summary>
    Key,

    /// <summary>A store client or library fact.</summary>
    Store,

    /// <summary>The host target a game is installed for.</summary>
    Target,

    /// <summary>A local state token the surface prints as-is.</summary>
    State,

    /// <summary>A caveat worth seeing before acting.</summary>
    Warning,

    /// <summary>A game application and its install directory.</summary>
    Package,

    /// <summary>The next action a person can take.</summary>
    Play,

    /// <summary>A supporting detail with no stronger meaning.</summary>
    Info,

    /// <summary>Ownership, trust or verification evidence.</summary>
    Shield,

    /// <summary>Time, age or staleness.</summary>
    Clock,

    /// <summary>Something fetched or fetched-from.</summary>
    Download,
}

/// <summary>A result that offers a fetch page for a surface that can draw one, while its flat
/// fields stay the plain-text truth and its optional payload stays the machine truth.</summary>
public interface IFetchPresentable
{
    /// <summary>The page to draw, in display order.</summary>
    FetchView Fetch();
}

/// <summary>A product result that carries a <see cref="FetchView"/>: status pages prefer it over a
/// titled panel, and <c>--json</c> never sees it — the flat fields and the typed payload are all a
/// machine surface reads.</summary>
public sealed record FetchProductResult(
    bool Succeeded,
    IReadOnlyList<ResultField> Fields,
    [property: JsonIgnore] FetchView View,
    object? Payload = null)
    : ProductCommandResult(Succeeded, Fields, Payload), IFetchPresentable
{
    /// <inheritdoc />
    public FetchView Fetch() => View;
}
