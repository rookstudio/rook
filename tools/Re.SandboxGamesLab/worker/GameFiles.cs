using System.Text;

namespace Re.Sandbox.GamesWorker;

internal sealed record TmodHeader(string Name, string Version, string LoaderVersion);

internal sealed record TmodScan(
    List<string> RelativePaths,
    bool Truncated,
    int ScannedDirectories,
    int ScannedFiles);

/// <summary>Bounded filesystem helpers shared by the audit and pentest operations. Nothing here
/// writes outside /scratch; all enumerations skip link indirection and enforce caller bounds.</summary>
internal static class GameFiles
{
    private const int MaxWorkshopDepth = 8;

    internal static void RequireDirectory(string path, string label)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists)
                throw new LabOperationException($"{label} is missing");
            if (info.LinkTarget is not null)
                throw new LabOperationException($"{label} must not be a symlink");
        }
        catch (LabOperationException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException)
        {
            throw new LabOperationException($"{label} cannot be inspected");
        }
    }

    internal static byte[] ReadBytesBounded(string path, int maxBytes, string label)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                throw new LabOperationException($"{label} is missing");
            if (info.LinkTarget is not null)
                throw new LabOperationException($"{label} must not be a symlink");
            if (info.Length <= 0 || info.Length > maxBytes)
                throw new LabOperationException($"{label} size is out of range");
            var buffer = new byte[checked((int)info.Length)];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            stream.ReadExactly(buffer);
            return buffer;
        }
        catch (LabOperationException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException)
        {
            throw new LabOperationException($"{label} is unreadable");
        }
    }

    internal static string ReadTextBounded(string path, int maxBytes, string label) =>
        Encoding.UTF8.GetString(ReadBytesBounded(path, maxBytes, label));

    internal static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    internal static bool IsSameOrWithin(string parent, string child)
    {
        string normalizedParent;
        string normalizedChild;
        try
        {
            normalizedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
            normalizedChild = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (string.Equals(normalizedParent, normalizedChild, StringComparison.Ordinal))
            return true;
        var relative = Path.GetRelativePath(normalizedParent, normalizedChild);
        return relative != "."
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathFullyQualified(relative);
    }

    internal static string Sanitize(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || maxLength <= 0)
            return string.Empty;
        var limit = Math.Min(value.Length, maxLength);
        var builder = new StringBuilder(limit);
        for (var index = 0; index < limit; index++)
        {
            var character = value[index];
            builder.Append(character < ' ' || character == '\u007f' ? ' ' : character);
        }

        return builder.ToString();
    }

    internal static string[] Sorted(HashSet<string> values)
    {
        var list = new List<string>(values);
        list.Sort(StringComparer.Ordinal);
        return list.ToArray();
    }

    internal static string[] DistinctSortedTake(List<string> values, int limit)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
            unique.Add(value);
        var list = new List<string>(unique);
        list.Sort(StringComparer.Ordinal);
        if (list.Count > limit)
            list.RemoveRange(limit, list.Count - limit);
        return list.ToArray();
    }

    internal static string[] DistinctSorted(List<string> values)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
            unique.Add(value);
        var list = new List<string>(unique);
        list.Sort(StringComparer.Ordinal);
        return list.ToArray();
    }

    internal static string[] SortedTake(HashSet<string> values, int limit)
    {
        var list = new List<string>(values);
        list.Sort(StringComparer.Ordinal);
        if (list.Count > limit)
            list.RemoveRange(limit, list.Count - limit);
        return list.ToArray();
    }

    internal static string[] Take(List<string> values, int limit) =>
        Take(values.ToArray(), limit);

    internal static string[] Take(string[] values, int limit)
    {
        if (values.Length <= limit)
            return values;
        var result = new string[limit];
        Array.Copy(values, result, limit);
        return result;
    }

    internal static List<string> ListImmediateDirectories(string root, int sampleLimit = 16)
    {
        RequireDirectory(root, "directory");
        var names = new List<string>();
        try
        {
            foreach (var entry in Directory.EnumerateDirectories(root))
            {
                if (IsReparsePoint(entry))
                    continue;
                names.Add(Path.GetFileName(entry));
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new LabOperationException("directory cannot be listed");
        }

        names.Sort(StringComparer.Ordinal);
        return names.Count <= sampleLimit ? names : names.GetRange(0, sampleLimit);
    }

    internal static int CountImmediateDirectories(string root)
    {
        RequireDirectory(root, "directory");
        var count = 0;
        try
        {
            foreach (var entry in Directory.EnumerateDirectories(root))
            {
                if (!IsReparsePoint(entry))
                    count++;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new LabOperationException("directory cannot be listed");
        }

        return count;
    }

    internal sealed record JarListing(List<string> FileNames, bool Truncated);

    internal static JarListing ListJarFiles(string modsDirectory, int maxJars)
    {
        RequireDirectory(modsDirectory, "minecraft/mods");
        var names = new List<string>();
        try
        {
            foreach (var entry in Directory.EnumerateFiles(modsDirectory))
            {
                if (!entry.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (IsReparsePoint(entry))
                    continue;
                names.Add(Path.GetFileName(entry));
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new LabOperationException("minecraft/mods cannot be listed");
        }

        names.Sort(StringComparer.Ordinal);
        var truncated = names.Count > maxJars;
        if (truncated)
            names.RemoveRange(maxJars, names.Count - maxJars);
        return new JarListing(names, truncated);
    }

    internal static TmodScan EnumerateTmodFiles(
        string workshopRoot,
        GrantBounds bounds,
        CancellationToken ct)
    {
        RequireDirectory(workshopRoot, "workshop content root");
        var results = new List<string>();
        var scannedDirectories = 0;
        var scannedFiles = 0;
        var truncated = false;
        var stack = new Stack<(string Physical, string Relative, int Depth)>();
        stack.Push((workshopRoot, string.Empty, 0));
        while (stack.Count > 0 && !truncated)
        {
            ct.ThrowIfCancellationRequested();
            var (physical, relative, depth) = stack.Pop();
            if (scannedDirectories >= bounds.MaxScanDirectories)
            {
                truncated = true;
                break;
            }

            scannedDirectories++;
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(physical);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new LabOperationException("workshop content root cannot be listed");
            }

            Array.Sort(entries, StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (IsReparsePoint(entry))
                    continue;
                var name = Path.GetFileName(entry);
                var childRelative = relative.Length == 0 ? name : relative + "/" + name;
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (depth >= MaxWorkshopDepth)
                    {
                        truncated = true;
                        break;
                    }

                    stack.Push((entry, childRelative, depth + 1));
                    continue;
                }

                scannedFiles++;
                if (scannedFiles > bounds.MaxScanFiles)
                {
                    truncated = true;
                    break;
                }

                if (!name.EndsWith(".tmod", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (results.Count >= bounds.MaxTmodFiles)
                {
                    truncated = true;
                    break;
                }

                results.Add(childRelative);
            }
        }

        results.Sort(StringComparer.Ordinal);
        return new TmodScan(results, truncated, scannedDirectories, scannedFiles);
    }

    internal static bool TryReadTmod(string path, int maxBytes, out TmodHeader? header)
    {
        header = null;
        byte[] bytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null || info.Length < 4)
                return false;
            var wanted = checked((int)Math.Min(info.Length, maxBytes));
            bytes = new byte[wanted];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var read = 0;
            while (read < wanted)
            {
                var chunk = stream.Read(bytes, read, wanted - read);
                if (chunk <= 0)
                    break;
                read += chunk;
            }

            if (read < 4)
                return false;
            if (read != wanted)
                Array.Resize(ref bytes, read);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or OverflowException)
        {
            return false;
        }

        if (bytes.Length < 4 || bytes[0] != (byte)'T' || bytes[1] != (byte)'M'
            || bytes[2] != (byte)'O' || bytes[3] != (byte)'D')
            return false;
        var index = 4;
        if (!TryRead7BitString(bytes, ref index, 256, out var loaderVersion))
            return false;
        // 20-byte SHA-1, 256-byte signature, 4-byte payload length.
        if (index > bytes.Length - 280)
            return false;
        index += 280;
        if (!TryRead7BitString(bytes, ref index, 4096, out var name))
            return false;
        if (!TryRead7BitString(bytes, ref index, 256, out var version))
            return false;
        if (string.IsNullOrWhiteSpace(name) ||
            !Version.TryParse(loaderVersion, out _) ||
            !Version.TryParse(version, out _))
            return false;
        header = new TmodHeader(name, version, loaderVersion);
        return true;
    }

    private static bool TryRead7BitString(
        byte[] data,
        ref int index,
        int maxBytes,
        out string value)
    {
        value = string.Empty;
        var length = 0;
        var shift = 0;
        for (var part = 0; part < 5; part++)
        {
            if (index >= data.Length || shift > 28)
                return false;
            var current = data[index++];
            length |= (current & 0x7f) << shift;
            if ((current & 0x80) == 0)
            {
                if (length <= 0 || length > maxBytes || length > data.Length - index)
                    return false;
                value = Encoding.UTF8.GetString(data, index, length);
                index += length;
                return true;
            }

            shift += 7;
        }

        return false;
    }

    internal static Dictionary<string, string> ParseKeyValueLines(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0 || line[0] == '[')
                continue;
            var equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = line[..equals].Trim();
            if (key.Length == 0 || values.ContainsKey(key))
                continue;
            values[key] = line[(equals + 1)..];
        }

        return values;
    }

    internal static Dictionary<string, string> ParseAppManifest(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] != '"')
                continue;
            var keyEnd = line.IndexOf('"', 1);
            if (keyEnd <= 1)
                continue;
            var key = line[1..keyEnd];
            var rest = line[(keyEnd + 1)..].TrimStart();
            if (rest.Length == 0 || rest[0] != '"')
                continue;
            var valueEnd = rest.IndexOf('"', 1);
            if (valueEnd <= 0)
                continue;
            if (!values.ContainsKey(key))
                values[key] = rest[1..valueEnd];
        }

        return values;
    }
}
