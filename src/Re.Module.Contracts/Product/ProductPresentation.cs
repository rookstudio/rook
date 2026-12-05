using Re.Vocab.Core;

namespace Re.Product;

/// <summary>Shared builders that lift a product command's structured data into the neutral
/// presentation vocabulary — a titled table or a framed detail block — so each adapter names its
/// columns and rows without re-deriving how a surface should draw them. The flat
/// <see cref="ResultField"/> list an adapter already builds stays the machine-readable and
/// plain-text truth (<c>--json</c> sees only it); these only add the richer view a drawing surface
/// prefers.</summary>
public static class ProductPresentation
{
    /// <summary>A value carrying the meaning a surface colours by; the shorthand every table row
    /// reads with.</summary>
    public static PresentedValue Cell(string? text, Emphasis emphasis = Emphasis.Neutral) =>
        new(text, emphasis);

    /// <summary>A picture cell: the image a drawing surface fills a column with (a skin head), with
    /// optional text a plain surface falls back to.</summary>
    public static PresentedValue ImageCell(ImageRef image, string? text = null) =>
        new(text) { Image = image };

    /// <summary>A single titled table section.</summary>
    public static PresentationView Table(
        string title,
        IReadOnlyList<string> columns,
        IEnumerable<IReadOnlyList<PresentedValue>> rows) =>
        new([new TableSection(columns, rows.ToList()) { Title = title }]);

    /// <summary>A framed detail panel built straight from the flat fields, so a single-entity result
    /// reads as a titled key/value block without an adapter restating its fields. Each value keeps
    /// its default emphasis; adapters that want coloured values build the panel explicitly.</summary>
    public static PresentationView Panel(string title, IReadOnlyList<ResultField> fields) =>
        PresentationView.Detail(
            title,
            fields.Select(field => PresentedField.Of(field.Label, field.Value)).ToArray());

    /// <summary>One labelled fact for a <see cref="FetchView"/>; the icon names what the fact is
    /// about so every page draws it the same way.</summary>
    public static FetchFact Fact(
        FetchIcon icon, string label, string? value, Emphasis emphasis = Emphasis.Neutral) =>
        new(icon, label, value, emphasis);

    /// <summary>A fetch page with its emblem, the command that moves the setup forward, and the
    /// game's own logo art when it has one.</summary>
    public static FetchView Fetch(
        string heading,
        FetchEmblem emblem,
        IReadOnlyList<FetchSection> sections,
        string? next = null,
        FetchArt? art = null) =>
        new(heading, sections) { Emblem = emblem, Next = next, Art = art };
}
