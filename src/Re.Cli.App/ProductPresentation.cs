using Re.Cli.Commands.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Shared builders that lift a product command's structured data into the neutral
/// presentation vocabulary — a titled table or a framed detail block — so each adapter names its
/// columns and rows without re-deriving how a surface should draw them. The flat
/// <see cref="ResultField"/> list an adapter already builds stays the machine-readable and
/// plain-text truth (<c>--json</c> sees only it); these only add the richer view a drawing surface
/// prefers.</summary>
internal static class ProductPresentation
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
}
