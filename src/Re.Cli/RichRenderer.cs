using Re.Cli.UiKit;
using Re.Vocab.Core;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Draws an <see cref="IRichlyPresentable"/> view with Spectre, through the shared UiKit
/// primitives and the active <see cref="Theme"/>. This is the one place the neutral presentation
/// vocabulary meets a concrete surface: it maps a section to a panel, table or card gallery, a
/// semantic <see cref="Emphasis"/> to a themed colour, and an <see cref="ImageRole"/> to a pixel
/// renderer (an avatar is head-cropped as a skin, everything else drawn whole).</summary>
internal static class RichRenderer
{
    /// <summary>Renders every section of <paramref name="view"/>, stacked top to bottom.</summary>
    public static void Render(PresentationView view)
    {
        var sections = view.Sections.Select(RenderSection).ToArray();
        Ui.Write(new Rows(sections));
    }

    private static IRenderable RenderSection(PresentationSection section) => section switch
    {
        FieldsSection fields => Titled(section.Title, RenderFields(fields.Fields)),
        // A table carries its own border, so its heading is the table's own title rather than a
        // second frame around it — one box, not two.
        TableSection table => RenderTable(table),
        CardsSection cards => Titled(section.Title, RenderCards(cards.Cards)),
        _ => new Text(string.Empty),
    };

    // A titled section sits in a framed panel; an untitled one renders bare so a lone detail is not
    // always boxed.
    private static IRenderable Titled(string? title, IRenderable body) =>
        title is null ? body : Ui.Frame(body, title);

    private static IRenderable RenderFields(IReadOnlyList<PresentedField> fields) =>
        Ui.Pairs(fields.Select(f => (f.Label, Cell(f.Value))).ToArray());

    // A value becomes coloured, escaped markup once, here; a null value is the dimmed dash Pairs
    // already draws for a missing value.
    private static string? Cell(PresentedValue value) =>
        value.Text is null ? null : Theme.Current.Wrap(ToneOf(value.Emphasis), value.Text);

    private static IRenderable RenderTable(TableSection table)
    {
        var grid = new Table().Border(TableBorder.Rounded);
        if (Theme.Current.BorderColor is { } border)
            grid.BorderColor(border);
        if (table.Title is { Length: > 0 } title)
            grid.Title = new TableTitle(title, new Style(Theme.Current.AccentColor));
        foreach (var column in table.Columns)
            grid.AddColumn(new TableColumn(Theme.Current.Wrap(Tone.Muted, column)));
        foreach (var row in table.Rows)
            grid.AddRow(RenderRow(table.Columns.Count, row));
        return grid;
    }

    // Every column gets a cell even when a row is short, so the table never ragged-ends; a value
    // carrying an image draws it (a skin head fills a picture column) and one that will not draw
    // falls back to its text; a missing value is the dimmed dash.
    private static IRenderable[] RenderRow(int columns, IReadOnlyList<PresentedValue> row)
    {
        var cells = new IRenderable[columns];
        for (var i = 0; i < columns; i++)
        {
            var value = i < row.Count ? row[i] : new PresentedValue(null);
            cells[i] = value.Image is { } image && RenderImage(image) is { } drawn
                ? drawn
                : new Markup(Cell(value) ?? "[dim]—[/]");
        }

        return cells;
    }

    private static IRenderable RenderCards(IReadOnlyList<PresentedCard> cards) =>
        new Rows(cards.Select(RenderCard).ToArray());

    // A card frames its detail beside its image when one renders, or on its own when the image is
    // absent or unreadable — the title always shows. When the image carries its own caption it reads
    // as a labelled panel of its own beside the detail (a "Portrait" frame next to the account's
    // fields), two frames side by side rather than one frame around both.
    private static IRenderable RenderCard(PresentedCard card)
    {
        var detail = RenderFields(card.Fields);
        var image = RenderImage(card.Image);
        var title = Theme.Current.Wrap(ToneOf(card.TitleEmphasis), card.Title);
        if (image is not null && card.Image!.Caption is { Length: > 0 } caption)
            return Ui.Row(Ui.Frame(image, Theme.Current.Wrap(Tone.Muted, caption)), Ui.Frame(detail, title));
        var body = image is null ? detail : Ui.Row(image, detail);
        return Ui.Frame(body, title);
    }

    // An avatar is a provider-supplied portrait drawn from its declared crop (or a centred square
    // when it gives none); every other role is drawn whole with its crop when one is given. When
    // the source is missing or unreadable a deterministic placeholder is synthesized from the seed,
    // so a card stays illustrated offline; only a card with neither source nor seed degrades to
    // text. Avatars render small so a gallery of accounts stays compact beside its detail.
    private const int AvatarScale = 2;

    private static IRenderable? RenderImage(ImageRef? image)
    {
        if (image is null)
            return null;
        var avatar = image.Role == ImageRole.Avatar;
        var crop = image.Crop is { } region
            ? new PixelCrop(region.X, region.Y, region.Width, region.Height)
            : (PixelCrop?)null;
        var drawn = avatar
            ? Pixels.From(image.Source, AvatarScale * 8, crop, square: true)
            : Pixels.From(image.Source, crop: crop);
        if (drawn is not null)
            return drawn;
        if (image.FallbackSeed is not { Length: > 0 } seed)
            return null;
        // An avatar reads as a face; every other role reads as a block icon — draw the placeholder
        // that matches the role so a fallback tile is not mistaken for a missing skin.
        return avatar ? Procedural.Avatar(seed, AvatarScale) : Procedural.Icon(seed, AvatarScale);
    }

    /// <summary>The theme tone a semantic <see cref="Emphasis"/> draws as; the one mapping every
    /// surface renderer shares, so a value means the same colour wherever it is drawn.</summary>
    internal static Tone ToneOf(Emphasis emphasis) => emphasis switch
    {
        Emphasis.Positive => Tone.Positive,
        Emphasis.Accent => Tone.Accent,
        Emphasis.Info => Tone.Info,
        Emphasis.Warning => Tone.Warning,
        Emphasis.Negative => Tone.Negative,
        Emphasis.Muted => Tone.Muted,
        _ => Tone.Neutral,
    };
}
