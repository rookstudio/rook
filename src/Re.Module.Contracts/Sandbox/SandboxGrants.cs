using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Re.Module.Sdk;

/// <summary>Identity and limits for a module's <c>sandbox.grants.json</c> declaration. The file is
/// declaration only: host consent and admission decide which declared grants, if any, become
/// authority. Nothing in the file grants a module permission to bypass host-owned operations.</summary>
public static class ModuleSandboxGrantsFile
{
    /// <summary>The declaration file name below one module directory.</summary>
    public const string FileName = "sandbox.grants.json";

    /// <summary>The only declaration schema version this reader accepts.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The largest declaration file accepted, in UTF-8 bytes.</summary>
    public const int MaxFileBytes = 64 * 1024;

    /// <summary>The largest number of grants allowed in any one noun list.</summary>
    public const int MaxGrantsPerKind = 32;

    /// <summary>The largest total number of grants allowed across all noun lists.</summary>
    public const int MaxTotalGrants = 96;

    /// <summary>The largest storage grant limit accepted, in bytes (1 GiB).</summary>
    public const long MaxStorageBytes = 1L << 30;
}

/// <summary>The complete noun-scoped sandbox declaration parsed from <c>sandbox.grants.json</c>.
/// Lists are never null after parsing and preserve document order.</summary>
public sealed record ModuleSandboxGrants(
    IReadOnlyList<SandboxStorageGrant> State,
    IReadOnlyList<SandboxStorageGrant> Cache,
    IReadOnlyList<SandboxRootGrant> Roots,
    IReadOnlyList<SandboxOriginGrant> Origins,
    IReadOnlyList<SandboxCredentialGrant> Credentials,
    IReadOnlyList<SandboxLaunchableGrant> Launchables,
    IReadOnlyList<SandboxEndpointGrant> Endpoints,
    IReadOnlyList<SandboxExportGrant> Exports)
{
    /// <summary>A declaration that grants nothing.</summary>
    public static ModuleSandboxGrants Empty { get; } = new([], [], [], [], [], [], [], []);

    /// <summary>The total number of declared grants across every noun list.</summary>
    public int Count =>
        State.Count
        + Cache.Count
        + Roots.Count
        + Origins.Count
        + Credentials.Count
        + Launchables.Count
        + Endpoints.Count
        + Exports.Count;

    /// <summary>True when the declaration contains no grants.</summary>
    public bool IsEmpty => Count == 0;

    /// <summary>Deterministic, bounded, human-readable summary lines containing nouns only. The
    /// declaration cannot carry wildcard patterns or secret values.</summary>
    public IReadOnlyList<string> Summarize()
    {
        var lines = new List<string>(Count);

        foreach (var grant in State)
            lines.Add($"state {grant.Name} ({Bytes(grant.MaxBytes)} bytes)");
        foreach (var grant in Cache)
            lines.Add($"cache {grant.Name} ({Bytes(grant.MaxBytes)} bytes)");
        foreach (var grant in Roots)
            lines.Add(Optional($"root {grant.Name} {grant.Access} -> {grant.Role}", grant.Optional));
        foreach (var grant in Origins)
        {
            lines.Add(Optional(
                $"origin {grant.Name} -> https://{grant.Host}:{grant.Port.ToString(CultureInfo.InvariantCulture)}{grant.PathPrefix}",
                grant.Optional));
        }
        foreach (var grant in Credentials)
        {
            lines.Add(Optional(
                $"credential {grant.Name} -> {grant.Usage} via {string.Join(", ", grant.Origins)}",
                grant.Optional));
        }
        foreach (var grant in Launchables)
        {
            var line = $"launchable {grant.Name} -> {grant.Target}";
            if (grant.Store is not null)
                line += $" {grant.Store}:{grant.AppId} {string.Join(" ", grant.Arguments)}".TrimEnd();
            if (grant.Schemes is { Count: > 0 } schemes)
                line += $" with {string.Join(", ", schemes)}";
            lines.Add(Optional(line, grant.Optional));
        }
        foreach (var grant in Endpoints)
            lines.Add(Optional($"endpoint {grant.Name} -> {grant.Access}", grant.Optional));
        foreach (var grant in Exports)
        {
            var line = $"export {grant.Name} -> {grant.Kind}";
            if (grant.MaxBytes is { } maxBytes)
                line += $" ({Bytes(maxBytes)} bytes)";
            lines.Add(Optional(line, grant.Optional));
        }

        return lines;
    }

    /// <summary>Parses and validates one <c>sandbox.grants.json</c> document. Malformed input
    /// never throws and returns a concise bounded error without echoing untrusted content.</summary>
    public static bool TryParse(string json, out ModuleSandboxGrants? grants, out string? error)
    {
        grants = null;
        error = null;
        if (json is null)
        {
            error = "sandbox grants JSON is missing.";
            return false;
        }

        JsonDocument? document = null;
        try
        {
            if (Encoding.UTF8.GetByteCount(json) > ModuleSandboxGrantsFile.MaxFileBytes)
            {
                error = $"sandbox grants file exceeds {ModuleSandboxGrantsFile.MaxFileBytes.ToString(CultureInfo.InvariantCulture)} bytes.";
                return false;
            }

            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "sandbox grants document must be a JSON object.";
                return false;
            }

            var duplicate = FindDuplicateProperty(root);
            if (duplicate is not null)
            {
                error = $"sandbox grants JSON contains duplicate property '{Display(duplicate)}'.";
                return false;
            }

            if (!ParseDocument(root, out var parsed, out error))
                return false;

            grants = parsed;
            return true;
        }
        catch (JsonException)
        {
            error = "sandbox grants is not valid strict JSON.";
            return false;
        }
        catch (Exception)
        {
            error = "sandbox grants could not be read.";
            return false;
        }
        finally
        {
            document?.Dispose();
        }
    }

    private static readonly string[] TopLevelFields =
    [
        "schemaVersion", "state", "cache", "roots", "origins", "credentials",
        "launchables", "endpoints", "exports",
    ];

    private static readonly string[] StorageFields = ["name", "maxBytes"];
    private static readonly string[] RootFields = ["name", "role", "access", "optional"];
    private static readonly string[] OriginFields = ["name", "host", "port", "pathPrefix", "optional"];
    private static readonly string[] CredentialFields =
        ["name", "origins", "usage", "optional", "header", "prefix", "setting", "placeholder"];
    private static readonly string[] LaunchableFields =
        ["name", "target", "schemes", "optional", "store", "appId", "gameRoot", "arguments"];
    private static readonly string[] EndpointFields = ["name", "access", "optional"];
    private static readonly string[] ExportFields = ["name", "kind", "maxBytes", "optional"];

    private static readonly string[] RootRoles =
        ["game", "instance", "library", "runtime", "user-config", "content-store"];
    private static readonly string[] RootAccesses = ["read", "write", "stage"];
    private static readonly string[] CredentialUsages = ["http", "launch", "tool"];
    private static readonly string[] LaunchableTargets = ["game", "tool", "store-app", "external-uri"];
    private static readonly string[] EndpointAccesses = ["read", "invoke"];
    private static readonly string[] ExportKinds = ["data", "blob", "root"];

    private static readonly HashSet<string> BlockedSchemes = new(StringComparer.Ordinal)
    {
        "file", "http", "https", "javascript", "data", "smb", "ftp", "ws", "wss", "mailto",
    };

    private delegate bool ItemParser<T>(JsonElement element, int index, out T value, out string? error);

    private static bool ParseDocument(
        JsonElement root,
        out ModuleSandboxGrants? grants,
        out string? error)
    {
        grants = null;
        error = null;
        if (!RejectUnknownFields(root, TopLevelFields, "document", out error))
            return false;

        if (!TryReadRequiredInteger(root, "schemaVersion", "document", 1, 1, out _, out error))
            return false;

        if (!TryParseList(root, "state", static grant => grant.Name, ParseStorage, out SandboxStorageGrant[] state, out error))
            return false;
        var total = state.Length;
        if (!CheckTotal(total, out error))
            return false;

        if (!TryParseList(root, "cache", static grant => grant.Name, ParseStorage, out SandboxStorageGrant[] cache, out error))
            return false;
        total += cache.Length;
        if (!CheckTotal(total, out error))
            return false;

        if (!TryParseList(root, "roots", static grant => grant.Name, ParseRoot, out SandboxRootGrant[] roots, out error))
            return false;
        total += roots.Length;
        if (!CheckTotal(total, out error))
            return false;

        if (!TryParseList(root, "origins", static grant => grant.Name, ParseOrigin, out SandboxOriginGrant[] origins, out error))
            return false;
        total += origins.Length;
        if (!CheckTotal(total, out error))
            return false;

        var originNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var origin in origins)
            originNames.Add(origin.Name);

        if (!TryParseList(
                root,
                "credentials",
                static grant => grant.Name,
                (JsonElement element, int index, out SandboxCredentialGrant value, out string? itemError) =>
                    ParseCredential(element, index, originNames, out value, out itemError),
                out SandboxCredentialGrant[] credentials,
                out error))
        {
            return false;
        }
        total += credentials.Length;
        if (!CheckTotal(total, out error))
            return false;

        var credentialPlaceholders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var credential in credentials)
        {
            if (credential.Placeholder is not { } placeholder)
                continue;
            if (!credentialPlaceholders.Add(placeholder))
            {
                error = $"sandbox grants field 'credentials' repeats placeholder '{Display(placeholder)}'.";
                return false;
            }
        }

        if (!TryParseList(root, "launchables", static grant => grant.Name, ParseLaunchable, out SandboxLaunchableGrant[] launchables, out error))
            return false;
        total += launchables.Length;
        var boundRoots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var launchable in launchables)
        {
            if (launchable.GameRoot is not { } name) continue;
            if (!boundRoots.Add(name) || !roots.Any(root => root.Name == name && root.Role == "game"))
            {
                error = "A store gameRoot must refer to a distinct declared game root.";
                return false;
            }
        }
        if (!CheckTotal(total, out error))
            return false;

        if (!TryParseList(root, "endpoints", static grant => grant.Name, ParseEndpoint, out SandboxEndpointGrant[] endpoints, out error))
            return false;
        total += endpoints.Length;
        if (!CheckTotal(total, out error))
            return false;

        if (!TryParseList(root, "exports", static grant => grant.Name, ParseExport, out SandboxExportGrant[] exports, out error))
            return false;
        total += exports.Length;
        if (!CheckTotal(total, out error))
            return false;

        grants = new ModuleSandboxGrants(
            state, cache, roots, origins, credentials, launchables, endpoints, exports);
        return true;
    }

    private static bool CheckTotal(int total, out string? error)
    {
        if (total <= ModuleSandboxGrantsFile.MaxTotalGrants)
        {
            error = null;
            return true;
        }

        error = $"sandbox grants declare too many grants; at most {ModuleSandboxGrantsFile.MaxTotalGrants} are allowed.";
        return false;
    }

    private static bool TryParseList<T>(
        JsonElement root,
        string field,
        Func<T, string> nameOf,
        ItemParser<T> parse,
        out T[] items,
        out string? error)
        where T : class
    {
        items = [];
        error = null;
        if (!root.TryGetProperty(field, out var array))
            return true;

        if (array.ValueKind != JsonValueKind.Array)
        {
            error = $"sandbox grants field '{field}' must be an array.";
            return false;
        }

        var count = array.GetArrayLength();
        if (count > ModuleSandboxGrantsFile.MaxGrantsPerKind)
        {
            error = $"sandbox grants field '{field}' has {count.ToString(CultureInfo.InvariantCulture)} entries; at most {ModuleSandboxGrantsFile.MaxGrantsPerKind} are allowed.";
            return false;
        }

        var parsed = new T[count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var context = $"{field}[{index.ToString(CultureInfo.InvariantCulture)}]";
            if (element.ValueKind != JsonValueKind.Object)
            {
                error = $"sandbox grants {context} must be an object.";
                return false;
            }

            if (!parse(element, index, out var value, out error))
                return false;

            var name = nameOf(value);
            if (!seen.Add(name))
            {
                error = $"sandbox grants field '{field}' contains duplicate name '{Display(name)}'.";
                return false;
            }

            parsed[index++] = value;
        }

        items = parsed;
        return true;
    }

    private static bool ParseStorage(
        JsonElement item,
        int index,
        out SandboxStorageGrant grant,
        out string? error)
    {
        grant = null!;
        var context = $"state/cache[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (!RejectUnknownFields(item, StorageFields, context, out error)
            || !TryReadName(item, context, out var name, out error)
            || !TryReadRequiredInteger(item, "maxBytes", context, 1, ModuleSandboxGrantsFile.MaxStorageBytes, out var maxBytes, out error))
        {
            return false;
        }

        error = null;
        grant = new SandboxStorageGrant(name, maxBytes);
        return true;
    }

    private static bool ParseRoot(
        JsonElement item,
        int index,
        out SandboxRootGrant grant,
        out string? error)
    {
        grant = null!;
        var context = $"roots[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (!RejectUnknownFields(item, RootFields, context, out error)
            || !TryReadName(item, context, out var name, out error)
            || !TryReadRequiredEnum(item, "role", context, RootRoles, out var role, out error)
            || !TryReadRequiredEnum(item, "access", context, RootAccesses, out var access, out error)
            || !TryReadOptionalBool(item, "optional", context, out var optional, out error))
        {
            return false;
        }

        error = null;
        grant = new SandboxRootGrant(name, role, access, optional);
        return true;
    }

    private static bool ParseOrigin(
        JsonElement item,
        int index,
        out SandboxOriginGrant grant,
        out string? error)
    {
        grant = null!;
        var context = $"origins[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (!RejectUnknownFields(item, OriginFields, context, out error)
            || !TryReadName(item, context, out var name, out error)
            || !TryReadRequiredString(item, "host", context, out var host, out error))
        {
            return false;
        }

        if (!IsValidHost(host))
        {
            error = $"sandbox grants {context} has an invalid hostname.";
            return false;
        }

        if (!TryReadOptionalInteger(item, "port", context, 1, 65535, out var portValue, out var hasPort, out error))
            return false;
        var port = hasPort ? (int)portValue : 443;

        var pathPrefix = "/";
        if (item.TryGetProperty("pathPrefix", out var pathElement))
        {
            if (!TryReadStringElement(pathElement, "pathPrefix", context, out pathPrefix, out error))
                return false;
            if (!IsValidPathPrefix(pathPrefix))
            {
                error = $"sandbox grants {context} has an invalid pathPrefix.";
                return false;
            }
        }

        if (!TryReadOptionalBool(item, "optional", context, out var optional, out error))
            return false;

        error = null;
        grant = new SandboxOriginGrant(name, host, port, pathPrefix, optional);
        return true;
    }

    private static bool ParseCredential(
        JsonElement item,
        int index,
        HashSet<string> knownOrigins,
        out SandboxCredentialGrant grant,
        out string? error)
    {
        grant = null!;
        var context = $"credentials[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (!RejectUnknownFields(item, CredentialFields, context, out error)
            || !TryReadName(item, context, out var name, out error)
            || !TryGetRequiredProperty(item, "origins", out var originsElement, out error))
        {
            return false;
        }

        if (originsElement.ValueKind != JsonValueKind.Array)
        {
            error = $"sandbox grants {context} field 'origins' must be an array.";
            return false;
        }

        var count = originsElement.GetArrayLength();
        if (count is < 1 or > 8)
        {
            error = $"sandbox grants {context} field 'origins' must contain 1 to 8 origin names.";
            return false;
        }

        var originList = new string[count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var originIndex = 0;
        foreach (var element in originsElement.EnumerateArray())
        {
            if (!TryReadStringElement(element, "origins", context, out var originName, out error))
                return false;
            if (!IsName(originName))
            {
                error = $"sandbox grants {context} field 'origins' contains an invalid origin name.";
                return false;
            }
            if (!seen.Add(originName))
            {
                error = $"sandbox grants {context} field 'origins' repeats origin '{originName}'.";
                return false;
            }
            if (!knownOrigins.Contains(originName))
            {
                error = $"sandbox grants {context} field 'origins' references unknown origin '{originName}'.";
                return false;
            }
            originList[originIndex++] = originName;
        }

        if (!TryReadRequiredEnum(item, "usage", context, CredentialUsages, out var usage, out error)
            || !TryReadOptionalBool(item, "optional", context, out var optional, out error))
        {
            return false;
        }

        var hasHeader = item.TryGetProperty("header", out var headerElement);
        var hasPrefix = item.TryGetProperty("prefix", out var prefixElement);
        var hasSetting = item.TryGetProperty("setting", out var settingElement);
        var hasPlaceholder = item.TryGetProperty("placeholder", out var placeholderElement);
        if (!string.Equals(usage, "http", StringComparison.Ordinal))
        {
            foreach (var (field, present) in new[]
            {
                ("header", hasHeader),
                ("prefix", hasPrefix),
            })
            {
                if (present)
                {
                    error = $"sandbox grants {context} field '{field}' is allowed only for usage 'http'.";
                    return false;
                }
            }

            if (!hasSetting)
            {
                error = $"sandbox grants {context} is missing required field 'setting'.";
                return false;
            }
            if (!TryReadStringElement(settingElement, "setting", context, out var hostSetting, out error))
                return false;
            if (!SandboxCredentialGrant.IsValidSettingName(hostSetting))
            {
                error = $"sandbox grants {context} field 'setting' is not a valid host setting name.";
                return false;
            }
            if (!SandboxCredentialGrant.IsSecretSettingName(hostSetting))
            {
                error = $"sandbox grants {context} field 'setting' is not a secret-looking host setting name.";
                return false;
            }
            if (!hasPlaceholder)
            {
                error = $"sandbox grants {context} is missing required field 'placeholder'.";
                return false;
            }
            if (!TryReadStringElement(placeholderElement, "placeholder", context, out var launchPlaceholder, out error))
                return false;
            if (!SandboxCredentialGrant.IsValidPlaceholder(launchPlaceholder))
            {
                error = $"sandbox grants {context} field 'placeholder' is not a valid launch placeholder.";
                return false;
            }

            error = null;
            grant = new SandboxCredentialGrant(
                name, originList, usage, optional, Setting: hostSetting, Placeholder: launchPlaceholder);
            return true;
        }

        if (hasPlaceholder)
        {
            error = $"sandbox grants {context} field 'placeholder' is allowed only for usage 'launch' or 'tool'.";
            return false;
        }

        if (!hasHeader)
        {
            error = $"sandbox grants {context} is missing required field 'header'.";
            return false;
        }
        if (!TryReadStringElement(headerElement, "header", context, out var header, out error))
            return false;
        if (!IsValidCredentialHeader(header))
        {
            error = $"sandbox grants {context} field 'header' is not a permitted HTTP request header name.";
            return false;
        }
        if (!hasSetting)
        {
            error = $"sandbox grants {context} is missing required field 'setting'.";
            return false;
        }
        if (!TryReadStringElement(settingElement, "setting", context, out var setting, out error))
            return false;
        if (!SandboxCredentialGrant.IsValidSettingName(setting))
        {
            error = $"sandbox grants {context} field 'setting' is not a valid host setting name.";
            return false;
        }

        string? prefix = null;
        if (hasPrefix)
        {
            if (prefixElement.ValueKind != JsonValueKind.String)
            {
                error = $"sandbox grants {context} field 'prefix' must be a string.";
                return false;
            }
            prefix = prefixElement.GetString()!;
            if (!IsValidCredentialPrefix(prefix))
            {
                error = $"sandbox grants {context} field 'prefix' is not a valid header prefix.";
                return false;
            }
        }

        error = null;
        grant = new SandboxCredentialGrant(name, originList, usage, optional, header, prefix, setting);
        return true;
    }

    private static readonly HashSet<string> ForbiddenCredentialHeaders = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Content-Length", "Transfer-Encoding", "Upgrade", "Trailer",
        "TE", "Expect", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization",
        "Proxy-Connection", "Accept-Encoding",
    };

    private static bool IsValidCredentialHeader(string header)
    {
        if (header.Length is < 1 or > 128
            || ForbiddenCredentialHeaders.Contains(header)
            || header.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var character in header)
        {
            if (char.IsAsciiLetterOrDigit(character)
                || character is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+'
                    or '-' or '.' or '^' or '_' or '`' or '|' or '~')
            {
                continue;
            }
            return false;
        }
        return true;
    }

    private static bool IsValidCredentialPrefix(string prefix)
    {
        if (prefix.Length > 128)
            return false;
        foreach (var character in prefix)
        {
            if (character is < ' ' or > '~')
                return false;
        }
        return true;
    }

    private static bool ParseLaunchable(
        JsonElement item,
        int index,
        out SandboxLaunchableGrant grant,
        out string? error)
    {
        grant = null!;
        var context = $"launchables[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (!RejectUnknownFields(item, LaunchableFields, context, out error)
            || !TryReadName(item, context, out var name, out error)
            || !TryReadRequiredEnum(item, "target", context, LaunchableTargets, out var target, out error))
        {
            return false;
        }

        string[]? schemes = null;
        var hasSchemes = item.TryGetProperty("schemes", out var schemesElement);
        if (target != "external-uri")
        {
            if (hasSchemes)
            {
                error = $"sandbox grants {context} field 'schemes' is allowed only for target 'external-uri'.";
                return false;
            }
        }
        else
        {
            if (!hasSchemes)
            {
                error = $"sandbox grants {context} with target 'external-uri' requires 'schemes'.";
                return false;
            }
            if (schemesElement.ValueKind != JsonValueKind.Array)
            {
                error = $"sandbox grants {context} field 'schemes' must be an array.";
                return false;
            }

            var count = schemesElement.GetArrayLength();
            if (count is < 1 or > 8)
            {
                error = $"sandbox grants {context} field 'schemes' must contain 1 to 8 scheme tokens.";
                return false;
            }

            schemes = new string[count];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var schemeIndex = 0;
            foreach (var element in schemesElement.EnumerateArray())
            {
                if (!TryReadStringElement(element, "schemes", context, out var scheme, out error))
                    return false;
                if (!IsValidScheme(scheme))
                {
                    error = $"sandbox grants {context} field 'schemes' contains a blocked or invalid scheme.";
                    return false;
                }
                if (!seen.Add(scheme))
                {
                    error = $"sandbox grants {context} field 'schemes' repeats scheme '{scheme}'.";
                    return false;
                }
                schemes[schemeIndex++] = scheme;
            }
        }

        if (!TryReadOptionalBool(item, "optional", context, out var optional, out error))
            return false;

        error = null;
        grant = new SandboxLaunchableGrant(name, target, schemes, optional);
        if (item.TryGetProperty("store", out _) || item.TryGetProperty("appId", out _)
            || item.TryGetProperty("gameRoot", out _) || item.TryGetProperty("arguments", out _))
        {
            if (target != "store-app"
                || !TryReadRequiredString(item, "store", context, out var store, out error) || !IsName(store)
                || !TryReadRequiredString(item, "appId", context, out var appId, out error)
                || appId.Length > 128 || appId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            {
                error ??= $"sandbox grants {context} requires a store-app with a store and appId.";
                return false;
            }
            grant = grant with { Store = store, AppId = appId };
            if (item.TryGetProperty("gameRoot", out var root))
            {
                if (!TryReadStringElement(root, "gameRoot", context, out var nameOfRoot, out error))
                    return false;
                grant = grant with { GameRoot = nameOfRoot };
            }
            if (item.TryGetProperty("arguments", out var args))
            {
                if (args.ValueKind != JsonValueKind.Array || args.GetArrayLength() is < 1 or > 16)
                {
                    error = $"sandbox grants {context} requires 1 to 16 fixed arguments.";
                    return false;
                }
                var fixedArgs = new List<string>();
                foreach (var arg in args.EnumerateArray())
                {
                    if (!TryReadStringElement(arg, "arguments", context, out var value, out error)
                        || value.Length > 128 || value.Contains('*'))
                    {
                        error ??= $"sandbox grants {context} requires bounded literal arguments.";
                        return false;
                    }
                    fixedArgs.Add(value);
                }
                grant = grant with { Arguments = fixedArgs };
            }
        }
        return true;
    }

    private static bool ParseEndpoint(
        JsonElement item,
        int index,
        out SandboxEndpointGrant grant,
        out string? error)
    {
        grant = null!;
        var context = $"endpoints[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (!RejectUnknownFields(item, EndpointFields, context, out error)
            || !TryReadName(item, context, out var name, out error)
            || !TryReadRequiredEnum(item, "access", context, EndpointAccesses, out var access, out error)
            || !TryReadOptionalBool(item, "optional", context, out var optional, out error))
        {
            return false;
        }

        error = null;
        grant = new SandboxEndpointGrant(name, access, optional);
        return true;
    }

    private static bool ParseExport(
        JsonElement item,
        int index,
        out SandboxExportGrant grant,
        out string? error)
    {
        grant = null!;
        var context = $"exports[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (!RejectUnknownFields(item, ExportFields, context, out error)
            || !TryReadName(item, context, out var name, out error)
            || !TryReadRequiredEnum(item, "kind", context, ExportKinds, out var kind, out error))
        {
            return false;
        }

        long? maxBytes = null;
        var hasMaxBytes = item.TryGetProperty("maxBytes", out var maxBytesElement);
        if (kind == "root")
        {
            if (hasMaxBytes)
            {
                error = $"sandbox grants {context} field 'maxBytes' must be absent for kind 'root'.";
                return false;
            }
        }
        else
        {
            if (!hasMaxBytes)
            {
                error = $"sandbox grants {context} field 'maxBytes' is required for kind '{kind}'.";
                return false;
            }
            if (!TryReadStrictInteger(maxBytesElement, out var value)
                || value is < 1 or > ModuleSandboxGrantsFile.MaxStorageBytes)
            {
                error = $"sandbox grants {context} field 'maxBytes' must be an integer from 1 to {ModuleSandboxGrantsFile.MaxStorageBytes.ToString(CultureInfo.InvariantCulture)}.";
                return false;
            }
            maxBytes = value;
        }

        if (!TryReadOptionalBool(item, "optional", context, out var optional, out error))
            return false;

        error = null;
        grant = new SandboxExportGrant(name, kind, maxBytes, optional);
        return true;
    }

    private static bool RejectUnknownFields(
        JsonElement obj,
        ReadOnlySpan<string> allowed,
        string context,
        out string? error)
    {
        foreach (var property in obj.EnumerateObject())
        {
            var known = false;
            foreach (var name in allowed)
            {
                if (string.Equals(property.Name, name, StringComparison.Ordinal))
                {
                    known = true;
                    break;
                }
            }
            if (!known)
            {
                error = $"sandbox grants {context} contains unknown field '{Display(property.Name)}'.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryReadName(
        JsonElement obj,
        string context,
        out string name,
        out string? error)
    {
        if (!TryReadRequiredString(obj, "name", context, out name, out error))
            return false;
        if (!IsName(name))
        {
            error = $"sandbox grants {context} has an invalid name '{Display(name)}'.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryGetRequiredProperty(
        JsonElement obj,
        string field,
        out JsonElement value,
        out string? error)
    {
        if (obj.TryGetProperty(field, out value))
        {
            error = null;
            return true;
        }

        value = default;
        error = $"sandbox grants is missing required field '{field}'.";
        return false;
    }

    private static bool TryReadRequiredString(
        JsonElement obj,
        string field,
        string context,
        out string value,
        out string? error)
    {
        if (!obj.TryGetProperty(field, out var element))
        {
            value = string.Empty;
            error = $"sandbox grants {context} is missing required field '{field}'.";
            return false;
        }

        return TryReadStringElement(element, field, context, out value, out error);
    }

    private static bool TryReadStringElement(
        JsonElement element,
        string field,
        string context,
        out string value,
        out string? error)
    {
        value = string.Empty;
        if (element.ValueKind != JsonValueKind.String)
        {
            error = $"sandbox grants {context} field '{field}' must be a string.";
            return false;
        }

        var text = element.GetString()!;
        if (text.Length == 0)
        {
            error = $"sandbox grants {context} field '{field}' must not be empty.";
            return false;
        }

        if (HasControl(text))
        {
            error = $"sandbox grants {context} field '{field}' must not contain control characters.";
            return false;
        }

        value = text;
        error = null;
        return true;
    }

    private static bool TryReadOptionalBool(
        JsonElement obj,
        string field,
        string context,
        out bool value,
        out string? error)
    {
        value = false;
        if (!obj.TryGetProperty(field, out var element))
        {
            error = null;
            return true;
        }

        if (element.ValueKind == JsonValueKind.True)
        {
            value = true;
            error = null;
            return true;
        }
        if (element.ValueKind == JsonValueKind.False)
        {
            error = null;
            return true;
        }

        error = $"sandbox grants {context} field '{field}' must be a boolean.";
        return false;
    }

    private static bool TryReadRequiredEnum(
        JsonElement obj,
        string field,
        string context,
        ReadOnlySpan<string> allowed,
        out string value,
        out string? error)
    {
        if (!TryReadRequiredString(obj, field, context, out value, out error))
            return false;
        if (!IsAllowed(value, allowed))
        {
            error = $"sandbox grants {context} field '{field}' is not a supported value.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadRequiredInteger(
        JsonElement obj,
        string field,
        string context,
        long minimum,
        long maximum,
        out long value,
        out string? error)
    {
        value = 0;
        if (!obj.TryGetProperty(field, out var element))
        {
            error = $"sandbox grants {context} is missing required field '{field}'.";
            return false;
        }

        if (!TryReadStrictInteger(element, out value) || value < minimum || value > maximum)
        {
            value = 0;
            error = $"sandbox grants {context} field '{field}' must be an integer from {minimum.ToString(CultureInfo.InvariantCulture)} to {maximum.ToString(CultureInfo.InvariantCulture)}.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadOptionalInteger(
        JsonElement obj,
        string field,
        string context,
        long minimum,
        long maximum,
        out long value,
        out bool present,
        out string? error)
    {
        value = 0;
        present = false;
        if (!obj.TryGetProperty(field, out var element))
        {
            error = null;
            return true;
        }

        present = true;
        if (!TryReadStrictInteger(element, out value) || value < minimum || value > maximum)
        {
            value = 0;
            error = $"sandbox grants {context} field '{field}' must be an integer from {minimum.ToString(CultureInfo.InvariantCulture)} to {maximum.ToString(CultureInfo.InvariantCulture)}.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadStrictInteger(JsonElement element, out long value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number)
            return false;

        var raw = element.GetRawText();
        var index = 0;
        if (raw.Length > 0 && raw[0] == '-')
            index = 1;
        if (index >= raw.Length)
            return false;

        if (raw[index] == '0')
        {
            index++;
        }
        else if (raw[index] is >= '1' and <= '9')
        {
            index++;
            while (index < raw.Length && char.IsAsciiDigit(raw[index]))
                index++;
        }
        else
        {
            return false;
        }

        if (index != raw.Length)
            return false;

        return long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsName(string value)
    {
        if (value.Length is < 1 or > 48)
            return false;
        if (value[0] is < 'a' or > 'z')
            return false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is not (>= 'a' and <= 'z')
                && character is not (>= '0' and <= '9')
                && character != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidHost(string host)
    {
        if (host.Length is < 3 or > 253)
            return false;

        var labels = host.Split('.');
        if (labels.Length < 2)
            return false;

        foreach (var label in labels)
        {
            if (label.Length is < 1 or > 63)
                return false;
            if (!IsAsciiLowerOrDigit(label[0])
                || !IsAsciiLowerOrDigit(label[^1]))
            {
                return false;
            }
            if (label.Equals("localhost", StringComparison.Ordinal))
                return false;
            for (var index = 1; index < label.Length - 1; index++)
            {
                var character = label[index];
                if (!IsAsciiLowerOrDigit(character) && character != '-')
                    return false;
            }
        }

        return labels[^1][0] is >= 'a' and <= 'z';
    }

    private static bool IsAsciiLowerOrDigit(char value) =>
        value is (>= 'a' and <= 'z') or (>= '0' and <= '9');

    private static bool IsValidPathPrefix(string path)
    {
        if (path.Length is < 1 or > 256)
            return false;
        if (path[0] != '/')
            return false;
        if (path.Contains("..", StringComparison.Ordinal))
            return false;

        foreach (var character in path)
        {
            if (character is '?' or '#' or '*' or '\\')
                return false;
            if (char.IsWhiteSpace(character) || char.IsControl(character))
                return false;
        }

        return true;
    }

    private static bool IsValidScheme(string scheme)
    {
        if (scheme.Length is < 1 or > 32)
            return false;
        if (scheme[0] is < 'a' or > 'z')
            return false;
        for (var index = 1; index < scheme.Length; index++)
        {
            var character = scheme[index];
            if (!IsAsciiLowerOrDigit(character)
                && character is not ('+' or '.' or '-'))
            {
                return false;
            }
        }

        return !BlockedSchemes.Contains(scheme);
    }

    private static bool IsAllowed(string value, ReadOnlySpan<string> allowed)
    {
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, value, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool HasControl(string value)
    {
        foreach (var character in value)
        {
            if (char.IsControl(character))
                return true;
        }

        return false;
    }

    private static string? FindDuplicateProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    return property.Name;
                var nested = FindDuplicateProperty(property.Value);
                if (nested is not null)
                    return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindDuplicateProperty(item);
                if (nested is not null)
                    return nested;
            }
        }

        return null;
    }

    private static string Optional(string line, bool optional) =>
        optional ? line + " (optional)" : line;

    private static string Bytes(long value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static string Display(string value)
    {
        const int maximum = 48;
        var length = Math.Min(value.Length, maximum);
        Span<char> buffer = stackalloc char[length + 3];
        for (var index = 0; index < length; index++)
            buffer[index] = char.IsControl(value[index]) ? '?' : value[index];
        if (value.Length > maximum)
        {
            buffer[length++] = '.';
            buffer[length++] = '.';
            buffer[length++] = '.';
        }

        return buffer[..length].ToString();
    }
}

/// <summary>A declared state or cache storage grant with a bounded byte limit.</summary>
public sealed record SandboxStorageGrant(string Name, long MaxBytes);

/// <summary>A declared filesystem root grant. Role and access are host-defined nouns; the
/// declaration is bound to a host-resolved path and operator approval before admission. Access
/// <c>read</c> maps to a read-only bind mount, <c>write</c> maps to a confined read-write root
/// with no execute or special-file creation rights, and <c>stage</c> remains a reserved
/// host-mediated staging access that no current profile accepts. The declaration does not by
/// itself open the root.</summary>
public sealed record SandboxRootGrant(string Name, string Role, string Access, bool Optional = false);

/// <summary>A declared HTTPS origin grant. Origins are hostname-and-path scoped, never wildcard
/// or IP-literal scoped.</summary>
public sealed record SandboxOriginGrant(
    string Name,
    string Host,
    int Port = 443,
    string PathPrefix = "/",
    bool Optional = false);

/// <summary>A declared credential grant bound to one or more origins declared in the same
/// document. The declaration names no secret value. For <c>usage: http</c>, the grant also names
/// the host-owned request header binding: <see cref="Header"/> is the injected request header,
/// <see cref="Prefix"/> is an optional non-secret prefix such as <c>Bearer </c>, and
/// <see cref="Setting"/> names the host deployment setting that holds the secret value. For
/// <c>usage: launch</c> and <c>usage: tool</c>, <see cref="Setting"/> names the secret-looking
/// host deployment setting and <see cref="Placeholder"/> is the bounded process-boundary
/// placeholder substituted only by the host.</summary>
public sealed record SandboxCredentialGrant(
    string Name,
    IReadOnlyList<string> Origins,
    string Usage,
    bool Optional = false,
    string? Header = null,
    string? Prefix = null,
    string? Setting = null,
    string? Placeholder = null)
{
    /// <summary>The largest launch or tool placeholder accepted, in characters.</summary>
    public const int MaxPlaceholderLength = 128;

    /// <summary>The largest host setting name accepted, in characters.</summary>
    public const int MaxSettingNameLength = 128;

    /// <summary>True when the value is a bounded nonempty placeholder without whitespace or
    /// control characters; the same discipline account material placeholders use.</summary>
    public static bool IsValidPlaceholder(string? placeholder)
    {
        if (string.IsNullOrEmpty(placeholder) || placeholder.Length > MaxPlaceholderLength)
            return false;
        foreach (var character in placeholder)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
                return false;
        }
        return true;
    }

    /// <summary>True when the value is a bounded host setting name without whitespace or
    /// control characters.</summary>
    public static bool IsValidSettingName(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting) || setting.Length > MaxSettingNameLength)
            return false;
        foreach (var character in setting)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character))
                return false;
        }
        return true;
    }

    /// <summary>True when the host setting name is secret-looking and therefore withheld from
    /// guest configuration and bootstrap. Public-key settings are deliberately not secret.</summary>
    public static bool IsSecretSettingName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        var upper = name.ToUpperInvariant();
        if (upper.EndsWith("_PUBLIC_KEY", StringComparison.Ordinal))
            return false;
        return upper.EndsWith("_TOKEN", StringComparison.Ordinal)
            || upper.EndsWith("_SECRET", StringComparison.Ordinal)
            || upper.EndsWith("_PASSWORD", StringComparison.Ordinal)
            || upper.EndsWith("_PASSWD", StringComparison.Ordinal)
            || upper.EndsWith("_API_KEY", StringComparison.Ordinal)
            || upper.EndsWith("_KEY", StringComparison.Ordinal)
            || upper.Contains("_TOKEN_", StringComparison.Ordinal)
            || upper.Contains("_SECRET_", StringComparison.Ordinal);
    }
}

/// <summary>A declared launchable grant. External URI targets declare an explicit allowlist of
/// scheme tokens; every other target carries no schemes.</summary>
public sealed record SandboxLaunchableGrant(
    string Name,
    string Target,
    IReadOnlyList<string>? Schemes = null,
    bool Optional = false)
{
    /// <summary>Admitted provider that constructs the exact store command.</summary>
    public string? Store { get; init; }
    /// <summary>Store-owned application identifier, never an executable path.</summary>
    public string? AppId { get; init; }
    /// <summary>Optional declared game root resolved to this installation after consent.</summary>
    public string? GameRoot { get; init; }
    /// <summary>Fixed game arguments to the provider, in order. No substitutions.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];
}

/// <summary>A declared endpoint grant with read or invoke access.</summary>
public sealed record SandboxEndpointGrant(string Name, string Access, bool Optional = false);

/// <summary>A declared export grant. Data and blob exports carry a bounded byte limit; root
/// exports carry none.</summary>
public sealed record SandboxExportGrant(
    string Name,
    string Kind,
    long? MaxBytes = null,
    bool Optional = false);
