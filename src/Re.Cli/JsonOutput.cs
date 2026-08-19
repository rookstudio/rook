using System.Text.Encodings.Web;
using System.Text.Json;

namespace Re.Cli;

/// <summary>Shared JSON serialization for CLI output. camelCase by convention; every command
/// output record must serialize cleanly (wire-first positional records guarantee this).</summary>
internal static class JsonOutput
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Serializes <paramref name="output"/> to a compact camelCase JSON string.</summary>
    public static string Serialize(object output) => JsonSerializer.Serialize(output, Options);
}