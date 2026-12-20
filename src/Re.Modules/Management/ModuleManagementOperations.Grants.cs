using System.Globalization;
using System.Text;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

internal sealed partial class ModuleManagementOperations
{
    private ProductCommandResult Grants(ModuleGrantsInput input) => ExecuteGrants(input);

    internal static ProductCommandResult ExecuteGrants(ModuleGrantsInput input)
    {
        if (input.Schema)
            return ExecuteGrantsSchema(input.Output);

        if (!string.IsNullOrWhiteSpace(input.Output))
            return ProductCommandResult.Failure("Use --output only with --schema.");

        var directory = ResolveModuleDirectory(input.Module);
        if (directory is null)
        {
            return ProductCommandResult.Failure(
                "Pass a module directory or .csproj, or --schema to print the sandbox grants schema.");
        }

        if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
            return ProductCommandResult.Failure(manifestError!);
        if (!ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var grantsError))
        {
            return ProductCommandResult.Failure(
                $"Module '{manifest.Id}' sandbox grants invalid: {grantsError}");
        }

        var count = grants?.Count ?? 0;
        var summary = grants is null
            ? new[] { "No sandbox grants declared." }
            : grants.Summarize().ToArray();
        var fields = new List<ResultField>
        {
            new("Module", manifest.Id),
            new("Version", manifest.Version),
            new("Grants", count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var line in summary)
            fields.Add(new ResultField("Grant", line));
        fields.Add(new ResultField("Path", directory));

        return new ProductCommandResult(
            true,
            fields,
            new ModuleGrantsView(
                directory,
                manifest.Id,
                ModuleSandboxGrantsFile.SchemaVersion,
                count,
                true,
                summary,
                null));
    }

    private static string? ResolveModuleDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string path;
        try
        {
            path = Path.GetFullPath(value);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return null;
        }

        if (Directory.Exists(path))
            return Path.TrimEndingDirectorySeparator(path);
        if (File.Exists(path)
            && Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetDirectoryName(path);
        }

        return null;
    }

    internal static ProductCommandResult ExecuteGrantsSchema(string? output)
    {
        try
        {
            var schema = ModuleSandboxGrantsSchema.Text;
            var path = string.IsNullOrWhiteSpace(output) ? string.Empty : Path.GetFullPath(output);
            var view = new ModuleGrantsView(
                path,
                null,
                ModuleSandboxGrantsFile.SchemaVersion,
                0,
                true,
                [],
                schema);

            if (string.IsNullOrWhiteSpace(output))
            {
                return new ProductCommandResult(
                    true,
                    [new ResultField(string.Empty, schema)])
                {
                    Payload = view,
                };
            }

            File.WriteAllText(
                view.Path,
                schema,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Dialect", ModuleSandboxGrantsSchema.Dialect),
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

/// <summary>The typed payload of <c>module grants</c>. In schema mode <see cref="Module"/> and
/// <see cref="Summary"/> stay empty; in module mode <see cref="Schema"/> is null.</summary>
internal sealed record ModuleGrantsView(
    string Path,
    string? Module,
    int SchemaVersion,
    int GrantCount,
    bool Valid,
    IReadOnlyList<string> Summary,
    string? Schema);
