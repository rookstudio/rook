using System.Text;

namespace Re.ContractGen;

internal static class ContractOutput
{
    private const int MaxOutputDirectoryLength = 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    internal static void Write(string outputDirectory, IReadOnlyList<GeneratedFile> files)
    {
        var root = ValidateDirectory(outputDirectory);
        var targets = new List<(GeneratedFile File, string Path)>(files.Count);
        foreach (var file in files)
        {
            if (file.Name.Length == 0
                || file.Name is "." or ".."
                || file.Name.IndexOf('/') >= 0
                || file.Name.IndexOf('\\') >= 0
                || file.Name.IndexOf('\0') >= 0)
            {
                throw new ContractSchemaException($"invalid generated file name '{file.Name}'");
            }

            var target = Path.GetFullPath(Path.Combine(root, file.Name));
            if (!IsWithin(root, target))
                throw new ContractSchemaException($"generated file escapes the output directory: {file.Name}");
            if (Directory.Exists(target))
                throw new ContractSchemaException($"generated file path is an existing directory: {target}");
            if (File.Exists(target))
            {
                var attributes = File.GetAttributes(target);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new ContractSchemaException(
                        $"refusing to overwrite a symbolic link or reparse point: {target}");
            }

            targets.Add((file, target));
        }

        try
        {
            Directory.CreateDirectory(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ContractSchemaException(
                $"cannot create output directory '{root}': {exception.Message}");
        }

        foreach (var (file, target) in targets)
        {
            try
            {
                File.WriteAllText(target, file.Content, Utf8NoBom);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new ContractSchemaException($"cannot write '{target}': {exception.Message}");
            }
        }
    }

    private static string ValidateDirectory(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new ContractSchemaException("output directory must not be empty");
        if (outputDirectory.Length > MaxOutputDirectoryLength)
            throw new ContractSchemaException(
                $"output directory path exceeds {MaxOutputDirectoryLength} characters");
        if (outputDirectory.Contains('\0'))
            throw new ContractSchemaException("output directory contains a null character");
        foreach (var segment in outputDirectory.Split(new[] { '/', '\\' }))
        {
            if (segment == "..")
                throw new ContractSchemaException(
                    $"output directory must not contain '..' segments: {outputDirectory}");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(outputDirectory);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ContractSchemaException(
                $"invalid output directory '{outputDirectory}': {exception.Message}");
        }

        var pathRoot = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(pathRoot)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(pathRoot),
                Path.TrimEndingDirectorySeparator(fullPath),
                StringComparison.Ordinal))
        {
            throw new ContractSchemaException(
                $"output directory must not be a filesystem root: {outputDirectory}");
        }

        if (File.Exists(fullPath))
            throw new ContractSchemaException($"output path is an existing file: {fullPath}");
        if (Directory.Exists(fullPath))
        {
            var attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new ContractSchemaException(
                    $"output directory must not be a symbolic link or reparse point: {fullPath}");
        }

        return fullPath;
    }

    private static bool IsWithin(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        return !string.IsNullOrEmpty(relative)
            && relative != "."
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }
}
