using System.Text.Json;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Deterministic UTF-8 JSON serialization for extracted translation units and their
/// structured argument requirements.</summary>
public static class TranslationUnitJson
{
    /// <summary>Formats an extracted unit set as deterministic pretty JSON with fixed property
    /// order, sorted arguments and two-space indentation, LF line endings and one trailing LF.</summary>
    public static byte[] FormatExtractedUnits(TranslationUnitSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, OfflineJson.CreateWriterOptions(indented: true)))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", 1);
            writer.WriteString("sourceLocale", set.SourceLocale);
            writer.WriteString("sourceHash", set.SourceHash);
            WriteUnitsArray(writer, set.Units, "units");
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    internal static void WriteUnitsArray(
        Utf8JsonWriter writer,
        IReadOnlyList<TranslationUnit> units,
        string propertyName)
    {
        writer.WriteStartArray(propertyName);
        foreach (var unit in units)
        {
            writer.WriteStartObject();
            writer.WriteString("key", unit.Key);
            writer.WriteString("sourceText", unit.SourceText);
            WriteArguments(writer, unit.Arguments);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    internal static void WriteArguments(Utf8JsonWriter writer, IReadOnlyList<ArgumentRequirement> arguments)
    {
        writer.WriteStartArray("arguments");
        foreach (var argument in arguments)
        {
            writer.WriteStartObject();
            writer.WriteString("name", argument.Name);
            writer.WriteStartArray("kinds");
            foreach (var kind in argument.Kinds)
            {
                writer.WriteStringValue(KindName(kind));
            }

            writer.WriteEndArray();
            OfflineJson.WriteStringArray(writer, "selectOptions", argument.SelectOptions);
            writer.WriteStartArray("explicitPluralBranches");
            foreach (var value in argument.ExplicitPluralBranches)
            {
                writer.WriteNumberValue(value);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("explicitOrdinalBranches");
            foreach (var value in argument.ExplicitOrdinalBranches)
            {
                writer.WriteNumberValue(value);
            }

            writer.WriteEndArray();
            OfflineJson.WriteStringArray(writer, "pluralCategories", argument.PluralCategories);
            OfflineJson.WriteStringArray(writer, "ordinalCategories", argument.OrdinalCategories);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static string KindName(MessageArgumentKind kind) => kind switch
    {
        MessageArgumentKind.Placeholder => "placeholder",
        MessageArgumentKind.Plural => "plural",
        MessageArgumentKind.SelectOrdinal => "selectordinal",
        MessageArgumentKind.Select => "select",
        MessageArgumentKind.Number => "number",
        MessageArgumentKind.Date => "date",
        MessageArgumentKind.Time => "time",
        MessageArgumentKind.List => "list",
        _ => kind.ToString(),
    };
}
