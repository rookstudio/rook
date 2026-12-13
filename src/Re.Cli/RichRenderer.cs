using Re.Cli.UiKit;
using Re.Vocab.Core;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Draws an <see cref="IRichlyPresentable"/> view with Spectre, through the shared UiKit
/// primitives and the active <see cref="Theme"/>. This is the one place the neutral presentation
/// vocabulary meets a concrete surface: it maps a section to a detail block, list or card gallery, a
/// semantic <see cref="Emphasis"/> to a themed colour, and an <see cref="ImageRole"/> to a pixel
/// renderer (an avatar is head-cropped as a skin, everything else drawn whole).</summary>
internal static class RichRenderer
{
    /// <summary>Renders every section of <paramref name="view"/>, stacked top to bottom.</summary>
    public static void Render(PresentationView view) => Render(AnsiConsole.Console, view);

    internal static void Render(IAnsiConsole console, PresentationView view)
    {
        var content = view.Sections.Count == 0 ? new Rows(ResultLayout.Empty("No entries."))
            : ResultLayout.Blocks(view.Sections.Select(section => RenderSection(console, section)));
        ResultLayout.Write(console, content);
    }

    private static IRenderable RenderSection(IAnsiConsole console, PresentationSection section)
    {
        var width = console.Profile.Width - (string.IsNullOrEmpty(section.Title) ? 0 : PageChrome.Gutter(console.Profile.Width));
        return ResultLayout.Section(console, section.Title, section switch
        {
            FieldsSection fields => RenderFields(width, fields.Fields),
            TableSection table => ResultLayout.Listing(console, width, table.Columns,
                table.Rows.Select(row => RenderRow(console, width, table.Columns.Count, row)).ToArray()),
            CardsSection cards => cards.Cards.Count == 0 ? ResultLayout.Empty("No entries.")
                : ResultLayout.Blocks(cards.Cards.Select(card => RenderCard(console, width, card))),
            _ => Text.Empty,
        });
    }

    private static IRenderable RenderFields(int width, IReadOnlyList<PresentedField> fields) =>
        ResultLayout.Facts(width, fields.Select(field => (field.Label, field.Value.Text, ToneOf(field.Value.Emphasis))));

    // Every column gets a cell even when a row is short, so the table never ragged-ends; a value
    // carrying an image draws it (a skin head fills a picture column) and one that will not draw
    // falls back to its text; a missing value is the dimmed dash.
    private static IRenderable[] RenderRow(IAnsiConsole console, int width, int columns, IReadOnlyList<PresentedValue> row)
    {
        var cells = new IRenderable[columns];
        for (var i = 0; i < columns; i++)
        {
            var value = i < row.Count ? row[i] : new PresentedValue(null);
            cells[i] = value.Image is { } image && CanIllustrate(console, width) && RenderImage(image) is { } drawn
                ? drawn : value.Text is { } text ? PageChrome.Ink(text, ToneOf(value.Emphasis), bold: i == 0 && columns > 1)
                : ResultLayout.Empty(value.Image?.Caption ?? "—");
        }

        return cells;
    }

    private static IRenderable RenderCard(IAnsiConsole console, int width, PresentedCard card)
    {
        if (card.Image is null && card.Fields.Count == 0)
            return PageChrome.Ink(card.Title, ToneOf(card.TitleEmphasis), bold: true);

        var inset = PageChrome.Gutter(width);
        var bodyWidth = width - inset;
        var image = CanIllustrate(console, bodyWidth) ? RenderImage(card.Image) : null;
        var beside = image is not null && bodyWidth >= 60;
        var detail = RenderFields(beside ? bodyWidth - (PictureWidth + PictureGap) : bodyWidth, card.Fields);
        if (image is not null)
        {
            var picture = card.Image?.Caption is { Length: > 0 } caption
                ? new Rows(PageChrome.Ink(caption, Tone.Muted), image) : image;
            detail = beside ? PageChrome.Columns(PictureWidth, PictureGap).AddRow(picture, detail) : new Rows(picture, detail);
        }
        else if (card.Image?.Caption is { Length: > 0 } caption)
            detail = new Rows(PageChrome.Ink(caption, Tone.Muted), detail);
        return new Rows(PageChrome.Ink(card.Title, ToneOf(card.TitleEmphasis), bold: true), PageChrome.Inset(detail, inset));
    }

    // An avatar is a provider-supplied portrait drawn from its declared crop (or a centred square
    // when it gives none); every other role is drawn whole with its crop when one is given. When
    // the source is missing or unreadable a deterministic placeholder is synthesized from the seed,
    // so a card stays illustrated offline; only a card with neither source nor seed degrades to
    // text. Avatars render small so a gallery of accounts stays compact beside its detail.
    private const int AvatarScale = 2;
    private const int PictureWidth = AvatarScale * 8;
    private const int PictureGap = 3;

    private static bool CanIllustrate(IAnsiConsole console, int width) =>
        width >= 32 && PageChrome.HasInk(console) && console.Profile.Capabilities.Unicode;

    private static IRenderable? RenderImage(ImageRef? image)
    {
        if (image is null)
            return null;
        var avatar = image.Role == ImageRole.Avatar;
        var crop = image.Crop is { } region
            ? new PixelCrop(region.X, region.Y, region.Width, region.Height)
            : (PixelCrop?)null;
        var drawn = avatar
            ? Pixels.From(image.Source, PictureWidth, crop, square: true)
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
