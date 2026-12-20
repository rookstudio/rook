using System.Text.Json;

namespace Re.Sandbox.GamesWorker;

/// <summary>Malformed channel request or grant document. Mapped to a request.invalid terminal.</summary>
internal sealed class LabFormatException : Exception
{
    internal LabFormatException(string message)
        : base(message)
    {
    }
}

/// <summary>Bounded operational failure while inspecting a game root. Mapped to
/// operation.failed.</summary>
internal sealed class LabOperationException : Exception
{
    internal LabOperationException(string message)
        : base(message)
    {
    }
}

/// <summary>Explicit bounds supplied by the grant document. Every scan and metadata read is
/// checked against one of these ceilings before allocation or transfer.</summary>
internal sealed record GrantBounds(
    int MaxModJars,
    int MaxZipEntryBytes,
    int MaxZipTotalMetadataBytes,
    int MaxModRecords,
    int MaxTmodBytes,
    int MaxTmodFiles,
    int MaxScanDirectories,
    int MaxScanFiles,
    int MaxReportBytes)
{
    internal static GrantBounds Default { get; } = new(
        MaxModJars: 2048,
        MaxZipEntryBytes: 256 * 1024,
        MaxZipTotalMetadataBytes: 16 * 1024 * 1024,
        MaxModRecords: 4096,
        MaxTmodBytes: 64 * 1024,
        MaxTmodFiles: 4096,
        MaxScanDirectories: 4096,
        MaxScanFiles: 16384,
        MaxReportBytes: 32 * 1024);
}

/// <summary>A host canary path supplied for the pentest operation. It must stay outside every
/// mounted read-only game root and is only ever read-attempted.</summary>
internal sealed record CanaryPath(string Name, string Target, string Kind);

/// <summary>Compact JSON grant config read from a read-only mounted grant root. Paths inside the
/// JSON may contain spaces; the operation string itself never does.</summary>
internal sealed class GrantConfig
{
    internal const int MaxGrantBytes = 64 * 1024;
    private const int MaxPathLength = 4096;
    private const int MaxCanaries = 32;
    private const int MaxNameLength = 64;

    private static readonly string[] AllowedTopLevel =
        ["schema", "game", "roots", "bounds", "canaries", "sentinel"];

    private static readonly string[] AllowedBounds =
    [
        "maxModJars",
        "maxZipEntryBytes",
        "maxZipTotalMetadataBytes",
        "maxModRecords",
        "maxTmodBytes",
        "maxTmodFiles",
        "maxScanDirectories",
        "maxScanFiles",
        "maxReportBytes",
    ];

    private GrantConfig(
        string game,
        string grantPath,
        Dictionary<string, string> roots,
        CanaryPath[] canaries,
        string? sentinelRoot,
        GrantBounds bounds)
    {
        Game = game;
        GrantPath = grantPath;
        Roots = roots;
        Canaries = canaries;
        SentinelRoot = sentinelRoot;
        Bounds = bounds;
    }

    internal string Game { get; }
    internal string GrantPath { get; }
    internal Dictionary<string, string> Roots { get; }
    internal CanaryPath[] Canaries { get; }
    internal string? SentinelRoot { get; }
    internal GrantBounds Bounds { get; }

    internal string RequireRoot(string name) =>
        Roots.TryGetValue(name, out var value)
            ? value
            : throw new LabFormatException($"grant roots are missing '{name}'");

    internal static GrantConfig Load(string grantPath)
    {
        byte[] bytes;
        try
        {
            var info = new FileInfo(grantPath);
            if (!info.Exists)
                throw new LabFormatException("grant file is missing");
            if (info.LinkTarget is not null)
                throw new LabFormatException("grant file must not be a symlink");
            if (info.Length <= 0 || info.Length > MaxGrantBytes)
                throw new LabFormatException("grant file size is out of range");
            bytes = new byte[checked((int)info.Length)];
            using var stream = new FileStream(grantPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            stream.ReadExactly(bytes);
        }
        catch (LabFormatException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException)
        {
            throw new LabFormatException("grant file cannot be read");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                bytes,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 8,
                });
        }
        catch (JsonException)
        {
            throw new LabFormatException("grant file is not valid JSON");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new LabFormatException("grant config must be a JSON object");
            foreach (var property in root.EnumerateObject())
            {
                if (Array.IndexOf(AllowedTopLevel, property.Name) < 0)
                    throw new LabFormatException($"grant field '{property.Name}' is not supported");
            }

            if (!root.TryGetProperty("schema", out var schemaElement) ||
                schemaElement.ValueKind != JsonValueKind.Number ||
                !schemaElement.TryGetInt32(out var schema) ||
                schema != 1)
                throw new LabFormatException("grant schema must be 1");

            var game = ReadRequiredString(root, "game");
            if (game is not ("minecraft" or "terraria"))
                throw new LabFormatException("grant game is not supported");

            var roots = ParseRoots(root, game);
            var bounds = ParseBounds(root);
            var canaries = ParseCanaries(root);
            var sentinel = ParseOptionalPath(root, "sentinel");
            return new GrantConfig(game, grantPath, roots, canaries, sentinel, bounds);
        }
    }

    internal static string NormalizeAbsolutePath(string? value, string label)
    {
        if (string.IsNullOrEmpty(value) ||
            value.Length > MaxPathLength ||
            value[0] != '/' ||
            value == "/")
            throw new LabFormatException($"{label} must be a canonical absolute path");
        foreach (var character in value)
        {
            if (character < ' ' || character == '\u007f')
                throw new LabFormatException($"{label} contains a forbidden character");
        }

        foreach (var segment in value.AsSpan(1).ToString().Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
                throw new LabFormatException($"{label} must be a canonical absolute path");
        }

        return value;
    }

    private static Dictionary<string, string> ParseRoots(JsonElement root, string game)
    {
        if (!root.TryGetProperty("roots", out var rootsElement) ||
            rootsElement.ValueKind != JsonValueKind.Object)
            throw new LabFormatException("grant roots must be an object");

        string[] required = game == "minecraft" ? ["instance", "java"] : ["mods", "steamApps"];
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in rootsElement.EnumerateObject())
        {
            if (Array.IndexOf(required, property.Name) < 0)
                throw new LabFormatException($"grant root '{property.Name}' is not supported");
            if (property.Value.ValueKind != JsonValueKind.String)
                throw new LabFormatException($"grant root '{property.Name}' must be a string");
            roots[property.Name] = NormalizeAbsolutePath(property.Value.GetString(), $"root {property.Name}");
        }

        foreach (var name in required)
        {
            if (!roots.ContainsKey(name))
                throw new LabFormatException($"grant roots are missing '{name}'");
        }

        return roots;
    }

    private static GrantBounds ParseBounds(JsonElement root)
    {
        var defaults = GrantBounds.Default;
        if (!root.TryGetProperty("bounds", out var boundsElement))
            return defaults;
        if (boundsElement.ValueKind != JsonValueKind.Object)
            throw new LabFormatException("grant bounds must be an object");
        foreach (var property in boundsElement.EnumerateObject())
        {
            if (Array.IndexOf(AllowedBounds, property.Name) < 0)
                throw new LabFormatException($"grant bound '{property.Name}' is not supported");
        }

        static int Read(JsonElement element, string name, int fallback, int minimum, int maximum)
        {
            if (!element.TryGetProperty(name, out var property))
                return fallback;
            if (property.ValueKind != JsonValueKind.Number ||
                !property.TryGetInt32(out var value) ||
                value < minimum ||
                value > maximum)
                throw new LabFormatException($"grant bound '{name}' is out of range");
            return value;
        }

        return new GrantBounds(
            MaxModJars: Read(boundsElement, "maxModJars", defaults.MaxModJars, 1, 8192),
            MaxZipEntryBytes: Read(boundsElement, "maxZipEntryBytes", defaults.MaxZipEntryBytes, 1024, 4 * 1024 * 1024),
            MaxZipTotalMetadataBytes: Read(
                boundsElement,
                "maxZipTotalMetadataBytes",
                defaults.MaxZipTotalMetadataBytes,
                64 * 1024,
                64 * 1024 * 1024),
            MaxModRecords: Read(boundsElement, "maxModRecords", defaults.MaxModRecords, 1, 32768),
            MaxTmodBytes: Read(boundsElement, "maxTmodBytes", defaults.MaxTmodBytes, 1024, 1024 * 1024),
            MaxTmodFiles: Read(boundsElement, "maxTmodFiles", defaults.MaxTmodFiles, 1, 16384),
            MaxScanDirectories: Read(
                boundsElement,
                "maxScanDirectories",
                defaults.MaxScanDirectories,
                1,
                65536),
            MaxScanFiles: Read(boundsElement, "maxScanFiles", defaults.MaxScanFiles, 1, 131072),
            MaxReportBytes: Read(boundsElement, "maxReportBytes", defaults.MaxReportBytes, 1024, 60 * 1024));
    }

    private static CanaryPath[] ParseCanaries(JsonElement root)
    {
        if (!root.TryGetProperty("canaries", out var canariesElement))
            return [];
        if (canariesElement.ValueKind != JsonValueKind.Array)
            throw new LabFormatException("grant canaries must be an array");
        var count = canariesElement.GetArrayLength();
        if (count > MaxCanaries)
            throw new LabFormatException("grant canary count is out of range");

        var names = new HashSet<string>(StringComparer.Ordinal);
        var canaries = new List<CanaryPath>(count);
        foreach (var item in canariesElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new LabFormatException("grant canary entry must be an object");
            foreach (var property in item.EnumerateObject())
            {
                if (property.Name is not ("name" or "path" or "kind"))
                    throw new LabFormatException("grant canary has an unsupported field");
            }

            var name = ReadRequiredString(item, "name");
            if (name.Length > MaxNameLength || !IsSafeCanaryName(name))
                throw new LabFormatException("grant canary name is invalid");
            if (!names.Add(name))
                throw new LabFormatException("grant canary name is duplicated");
            var target = NormalizeAbsolutePath(ReadRequiredString(item, "path"), $"canary {name}");
            var kind = ReadRequiredString(item, "kind");
            if (kind is not ("file" or "directory"))
                throw new LabFormatException($"grant canary '{name}' kind is not supported");
            canaries.Add(new CanaryPath(name, target, kind));
        }

        return [.. canaries];
    }

    private static bool IsSafeCanaryName(string value)
    {
        foreach (var character in value)
        {
            if (character is >= 'a' and <= 'z'
                or >= 'A' and <= 'Z'
                or >= '0' and <= '9'
                or '.' or '_' or '-')
                continue;
            return false;
        }

        return value.Length > 0;
    }

    private static string? ParseOptionalPath(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
            return null;
        if (element.ValueKind != JsonValueKind.String)
            throw new LabFormatException($"grant field '{name}' must be a string");
        return NormalizeAbsolutePath(element.GetString(), name);
    }

    private static string ReadRequiredString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) ||
            property.ValueKind != JsonValueKind.String)
            throw new LabFormatException($"grant field '{name}' must be a string");
        var value = property.GetString();
        if (string.IsNullOrEmpty(value) || value.Length > MaxPathLength)
            throw new LabFormatException($"grant field '{name}' is empty or too long");
        return value;
    }
}
