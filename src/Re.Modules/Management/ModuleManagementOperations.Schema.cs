using System.Globalization;
using System.Text;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

/// <summary>Prints or writes the embedded <c>module.json</c> JSON Schema so editors and agents can
/// validate a manifest without the launcher or a second copy of the contract.</summary>
internal sealed partial class ModuleManagementOperations
{
    private ProductCommandResult Schema(ModuleSchemaInput input) => ExecuteSchema(input.Output);

    internal static ProductCommandResult ExecuteSchema(string? output)
    {
        try
        {
            var schema = ModuleManifestSchema.Text;
            var view = new ModuleSchemaView(
                ModuleManifest.CurrentSchemaVersion,
                ModuleManifest.MinimumSchemaVersion,
                ModuleManifestSchema.Dialect,
                string.IsNullOrWhiteSpace(output) ? string.Empty : Path.GetFullPath(output),
                schema);

            if (string.IsNullOrWhiteSpace(output))
            {
                // An empty label renders as prose in the plain surface, so `rl module schema` shows the
                // document itself rather than a "Schema: {...}" form.
                return new ProductCommandResult(true, [new ResultField(string.Empty, schema)])
                {
                    Payload = view,
                };
            }

            File.WriteAllText(view.Path, schema, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return new ProductCommandResult(true,
            [
                new ResultField("Schema version",
                    view.ManifestSchemaVersion.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Minimum schema version",
                    view.MinimumManifestSchemaVersion.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Dialect", view.Dialect),
                new ResultField("Path", view.Path),
            ])
            {
                Payload = view,
            };
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }
}

/// <summary>The embedded manifest schema. The bytes are the one copy in <c>protocol/module.schema.json</c>;
/// this reader never regenerates or edits them.</summary>
internal static class ModuleManifestSchema
{
    /// <summary>The JSON Schema dialect the document declares.</summary>
    internal const string Dialect = "https://json-schema.org/draft/2020-12/schema";

    private const string ResourceName = "Re.Modules.module.schema.json";

    private static readonly Lazy<string> Cached = new(Read, isThreadSafe: true);

    /// <summary>The schema document exactly as shipped.</summary>
    internal static string Text => Cached.Value;

    private static string Read()
    {
        using var stream = typeof(ModuleManifestSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded module schema '{ResourceName}' is missing from Re.Modules.");
        using var reader = new StreamReader(
            stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

/// <summary>The embedded sandbox grants schema. The bytes are the one copy in
/// <c>protocol/module-grants.schema.json</c>; this reader never regenerates or edits them.</summary>
internal static class ModuleSandboxGrantsSchema
{
    /// <summary>The JSON Schema dialect the document declares.</summary>
    internal const string Dialect = "https://json-schema.org/draft/2020-12/schema";

    private const string ResourceName = "Re.Modules.sandbox.grants.schema.json";

    private static readonly Lazy<string> Cached = new(Read, isThreadSafe: true);

    /// <summary>The schema document exactly as shipped.</summary>
    internal static string Text => Cached.Value;

    private static string Read()
    {
        using var stream = typeof(ModuleSandboxGrantsSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded sandbox grants schema '{ResourceName}' is missing from Re.Modules.");
        using var reader = new StreamReader(
            stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

/// <summary>The typed payload of <c>module schema</c>. It names the manifest schema versions the
/// host supports, the dialect and, when the document was written, its absolute path.</summary>
internal sealed record ModuleSchemaView(
    int ManifestSchemaVersion,
    int MinimumManifestSchemaVersion,
    string Dialect,
    string Path,
    string Schema);
