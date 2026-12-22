using System.Text.Json;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product.Sharing;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Host-derived, per-dispatch consent for irreversible guest actions. It exists only for
/// one command dispatch and each capability is consumed once; guest code cannot create, reuse or
/// mutate it.</summary>
internal sealed class GuestDispatchConsent
{
    private int _launch;
    private int _processSession;
    private int _externalHandoff;
    private readonly HashSet<string> _readPaths;
    private readonly HashSet<string> _writePaths;
    private readonly bool _shareApplyScoped;
    private readonly HashSet<string>? _shareSchemes;
    private readonly Dictionary<string, HashSet<string>>? _shareUriNames;
    private readonly HashSet<string>? _shareStoreApps;

    internal GuestDispatchConsent() : this(null, null)
    {
    }

    /// <summary>Creates the one-shot consent for the host-owned netplay join launch path. The
    /// host proxy calls this before dispatching the guest adapter, so the guest still consumes
    /// process, launch and external-handoff consent through <see cref="GuestHostServiceBridge"/>
    /// exactly like a command. Guest code has no API that can create or widen this instance and
    /// no host operation mints one; each effect remains consumable only once for that dispatch.</summary>
    internal static GuestDispatchConsent ForHostNetplayLaunch() => new();

    private GuestDispatchConsent(
        IReadOnlyList<string>? readPaths,
        IReadOnlyList<string>? writePaths,
        bool shareApplyScoped = false,
        IReadOnlyDictionary<string, HashSet<string>>? shareUriNames = null,
        IReadOnlyCollection<string>? shareSchemes = null,
        IReadOnlyCollection<string>? shareStoreApps = null)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        _readPaths = readPaths is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(readPaths, comparer);
        _writePaths = writePaths is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(writePaths, comparer);
        _shareApplyScoped = shareApplyScoped;
        _shareSchemes = shareSchemes is null
            ? null
            : new HashSet<string>(shareSchemes, StringComparer.Ordinal);
        _shareStoreApps = shareStoreApps is null
            ? null
            : new HashSet<string>(shareStoreApps, StringComparer.Ordinal);
        if (shareUriNames is null)
        {
            _shareUriNames = null;
        }
        else
        {
            _shareUriNames = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var (scheme, names) in shareUriNames)
                _shareUriNames[scheme] = new HashSet<string>(names, StringComparer.Ordinal);
        }
    }

    internal bool TryConsumeLaunch() => Interlocked.Exchange(ref _launch, 1) == 0;

    internal bool TryConsumeProcessSession() => Interlocked.Exchange(ref _processSession, 1) == 0;

    internal bool TryConsumeExternalHandoff() => Interlocked.Exchange(ref _externalHandoff, 1) == 0;

    internal bool IsShareApplyScoped => _shareApplyScoped;

    private static readonly HashSet<string> BlockedShareSchemes = new(StringComparer.Ordinal)
    {
        "file", "http", "https", "javascript", "data", "smb", "ftp", "ws", "wss", "mailto",
    };

    /// <summary>Derives the one-shot consent for an approved guest share apply. Only exact
    /// declared source prefixes explicitly granted by the request qualify, and only declared
    /// launchable grants can be reached: external-uri schemes must match a granted scheme://
    /// prefix and store-app names must be declared by the module. Legacy AllowNetwork is never a
    /// blanket grant. Launch and process-session capabilities stay consumed; only the one-shot
    /// external handoff path is opened.</summary>
    internal static GuestDispatchConsent? ForShareApply(
        ShareApplyRequest request,
        ModuleSandboxGrants grants)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(grants);
        if (!request.AllowWrite
            || request.Profile?.Sources is null
            || request.Sources is null
            || grants.Launchables is null)
        {
            return null;
        }
        var declared = request.Profile.Sources
            .Where(source => source is not null && !string.IsNullOrEmpty(source.Prefix))
            .ToArray();
        if (declared.Length == 0)
            return null;
        HashSet<string> granted;
        if (request.Sources.AllDeclared)
        {
            granted = declared
                .Select(source => source.Prefix!)
                .ToHashSet(StringComparer.Ordinal);
        }
        else
        {
            if (request.Sources.Prefixes is null)
                return null;
            granted = request.Sources.Prefixes
                .Where(prefix => !string.IsNullOrEmpty(prefix))
                .ToHashSet(StringComparer.Ordinal);
        }
        if (granted.Count == 0)
            return null;

        var schemes = new HashSet<string>(StringComparer.Ordinal);
        var uriNames = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var sawQualifiedSource = false;
        foreach (var source in declared)
        {
            if (source is null || !granted.Contains(source.Prefix!))
                continue;
            if (!TryParseExactShareSchemePrefix(source.Prefix, out var scheme))
                continue;
            if (!string.Equals(source.Kind, scheme, StringComparison.OrdinalIgnoreCase))
                continue;
            sawQualifiedSource = true;
            foreach (var grant in grants.Launchables)
            {
                if (grant is null || string.IsNullOrWhiteSpace(grant.Name))
                    continue;
                if (!string.Equals(
                        grant.Target,
                        ExternalHandoffTargets.ExternalUri,
                        StringComparison.Ordinal))
                {
                    continue;
                }
                if (grant.Schemes is not { Count: > 0 } grantSchemes
                    || !grantSchemes.Contains(scheme, StringComparer.Ordinal))
                {
                    continue;
                }
                schemes.Add(scheme);
                if (!uriNames.TryGetValue(scheme, out var names))
                {
                    names = new HashSet<string>(StringComparer.Ordinal);
                    uriNames[scheme] = names;
                }
                names.Add(grant.Name);
            }
        }
        if (!sawQualifiedSource)
            return null;

        var storeApps = grants.Launchables
            .Where(grant => grant is not null
                && !string.IsNullOrWhiteSpace(grant.Name)
                && string.Equals(
                    grant.Target,
                    ExternalHandoffTargets.StoreApp,
                    StringComparison.Ordinal)
                && (grant.Schemes is null || grant.Schemes.Count == 0))
            .Select(grant => grant.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (schemes.Count == 0 && storeApps.Count == 0)
            return null;

        var consent = new GuestDispatchConsent(
            null,
            null,
            shareApplyScoped: true,
            shareUriNames: uriNames,
            shareSchemes: schemes,
            shareStoreApps: storeApps);
        Interlocked.Exchange(ref consent._launch, 1);
        Interlocked.Exchange(ref consent._processSession, 1);
        return consent;
    }

    internal (string Code, string Message)? ValidateScopedExternalHandoff(string arguments)
    {
        if (!_shareApplyScoped)
            return null;
        if (!TryReadExternalHandoffRequest(arguments, out var request, out var parseError)
            || request is null)
        {
            return ("host.invalid-request", parseError ?? "The external handoff request is invalid.");
        }
        if (string.IsNullOrWhiteSpace(request.Target)
            || request.Target.Length > 4096
            || HasControl(request.Target))
        {
            return ("host.invalid-request", "External handoff target is missing or invalid.");
        }
        if (request.Name is { } name
            && (string.IsNullOrWhiteSpace(name) || name.Length > 48 || HasControl(name)))
        {
            return ("host.invalid-request", "External handoff launchable name is invalid.");
        }
        if (request.Arguments is { } handoffArguments)
        {
            if (handoffArguments.Count > 256)
            {
                return ("host.invalid-request", "External handoff request carries too many arguments.");
            }
            foreach (var argument in handoffArguments)
            {
                if (argument is null || argument.Length > 4096 || HasControl(argument))
                    return ("host.invalid-request", "An external handoff argument is invalid.");
            }
        }
        if (request.Scheme is { Length: 0 })
            return ("host.invalid-request", "External handoff scheme is empty.");
        if (LooksLikeExternalUri(request.Target, request.Scheme))
        {
            if (!Uri.TryCreate(request.Target, UriKind.Absolute, out var uri))
                return ("host.invalid-request", "External handoff URI is not absolute.");
            var scheme = uri.Scheme.ToLowerInvariant();
            if (request.Scheme is { Length: > 0 } requestedScheme
                && !string.Equals(requestedScheme, scheme, StringComparison.OrdinalIgnoreCase))
            {
                return ("host.invalid-request", "External handoff URI scheme does not match the requested scheme.");
            }
            if (_shareSchemes is null || !_shareSchemes.Contains(scheme))
            {
                return (
                    "host.grant-denied",
                    "The share apply consent does not authorize this external URI scheme.");
            }
            if (request.Name is { } uriName
                && (_shareUriNames is null
                    || !_shareUriNames.TryGetValue(scheme, out var names)
                    || !names.Contains(uriName)))
            {
                return (
                    "host.grant-denied",
                    "The share apply consent does not authorize this external URI launchable.");
            }
            return null;
        }

        if (_shareStoreApps is not { Count: > 0 } storeApps)
        {
            return (
                "host.grant-denied",
                "The share apply consent does not authorize a store-app handoff.");
        }
        if (request.Name is { } storeAppName)
        {
            return storeApps.Contains(storeAppName)
                ? null
                : (
                    "host.grant-denied",
                    "The share apply consent does not authorize this store-app launchable.");
        }
        if (Path.IsPathFullyQualified(request.Target))
            return null;
        return storeApps.Contains(request.Target)
            ? null
            : (
                "host.grant-denied",
                "The share apply consent does not authorize this store-app launchable.");
    }

    private static bool TryReadExternalHandoffRequest(
        string arguments,
        out ExternalHandoffRequest? request,
        out string? error)
    {
        request = null;
        error = null;
        if (string.IsNullOrEmpty(arguments))
        {
            error = "External handoff request is missing.";
            return false;
        }
        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(
                arguments,
                GuestHostReplyCodec.MaxRequestBytes,
                maxDepth: 16);
        }
        catch (JsonException)
        {
            error = "External handoff request is not valid strict JSON.";
            return false;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                error = "External handoff request must be a strict JSON object without duplicate fields.";
                return false;
            }
            try
            {
                request = root.Deserialize<ExternalHandoffRequest>(GuestJson.StrictOptions);
            }
            catch (JsonException)
            {
                error = "External handoff request has an invalid shape.";
                return false;
            }
            if (request is null)
            {
                error = "External handoff request is empty.";
                return false;
            }
            return true;
        }
    }

    private static bool TryParseExactShareSchemePrefix(string? prefix, out string scheme)
    {
        scheme = string.Empty;
        if (string.IsNullOrEmpty(prefix) || prefix.Length > 35
            || !prefix.EndsWith("://", StringComparison.Ordinal))
        {
            return false;
        }
        var candidate = prefix[..^3];
        if (candidate.Length is < 1 or > 32)
            return false;
        if (candidate[0] is < 'a' or > 'z')
            return false;
        foreach (var character in candidate)
        {
            if (!((character is >= 'a' and <= 'z')
                || (character is >= '0' and <= '9')
                || character is '+' or '.' or '-'))
            {
                return false;
            }
        }
        if (BlockedShareSchemes.Contains(candidate))
            return false;
        scheme = candidate;
        return true;
    }

    private static bool LooksLikeExternalUri(string target, string? scheme)
    {
        if (!string.IsNullOrEmpty(scheme))
            return true;
        if (Path.IsPathFullyQualified(target) || target.StartsWith('/') || target.StartsWith('\\'))
            return false;
        if (target.Length >= 3
            && char.IsAsciiLetter(target[0])
            && target[1] == ':'
            && (target[2] == '/' || target[2] == '\\'))
        {
            return false;
        }
        return target.Contains("://", StringComparison.Ordinal)
            || (target.Length >= 2 && char.IsAsciiLetter(target[0]) && target[1] == ':');
    }

    private static bool HasControl(string value) =>
        GuestJson.HasControl(value);

    /// <summary>True when this dispatch carries host-parsed consent for exactly this path.
    /// Directory and file inputs are user-selected values from the host command line; consent is
    /// scoped to this one dispatch and never widens to a parent or child path.</summary>
    internal bool AllowsReadPath(string fullPath) => AllowsPath(_readPaths, fullPath);

    /// <summary>True when this dispatch carries host-parsed output/write consent for exactly this
    /// path. Only file or directory parameters whose declared effect includes
    /// <see cref="ParamEffect.Write"/> or <see cref="ParamEffect.Delete"/> grant this consent;
    /// matching is exact after normalization and never widens to a parent, child or prefix.</summary>
    internal bool AllowsWritePath(string fullPath) => AllowsPath(_writePaths, fullPath);

    private static bool AllowsPath(HashSet<string> paths, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath))
            return false;
        string normalized;
        try
        {
            normalized = Path.GetFullPath(fullPath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return paths.Contains(normalized);
    }

    /// <summary>Derives process and selected-input/output consent solely from the host command
    /// declaration and the values the host CLI parsed for that invocation. A process-effect flag
    /// must be true; a process-effect option or argument must be present and non-empty. Directory
    /// or file inputs grant read consent only for their exact host-parsed path; directory or file
    /// parameters whose effect includes write or delete also grant write consent only for their
    /// exact host-parsed path. Absent consent means the guest command cannot authorize host
    /// launch, process, selected-path reads or selected-path exports.</summary>
    internal static GuestDispatchConsent? Derive(
        CommandDeclaration declaration,
        IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(values);
        var process = false;
        List<string>? readPaths = null;
        List<string>? writePaths = null;
        foreach (var parameter in declaration.Params)
        {
            if (!values.TryGetValue(parameter.Name, out var value) || value is null)
                continue;
            if ((parameter.Effect & ParamEffect.Process) != 0
                && IsPresent(parameter.Kind, value))
            {
                process = true;
            }

            if (parameter.Control is not (ParamControl.Directory or ParamControl.File))
                continue;
            var isWrite = (parameter.Effect & (ParamEffect.Write | ParamEffect.Delete)) != 0;
            foreach (var path in ReadPathTexts(value))
            {
                if (!TryNormalizePath(path, out var normalizedPath))
                    continue;
                readPaths ??= [];
                readPaths.Add(normalizedPath);
                if (isWrite)
                {
                    writePaths ??= [];
                    writePaths.Add(normalizedPath);
                }
            }
        }

        if (!process && readPaths is null && writePaths is null)
            return null;
        var consent = new GuestDispatchConsent(readPaths, writePaths);
        if (!process)
        {
            // No process capability was granted by this dispatch; leave all process-effect
            // counters consumed so a guest that later tries launch, process or handoff through
            // this same consent is refused.
            Interlocked.Exchange(ref consent._launch, 1);
            Interlocked.Exchange(ref consent._processSession, 1);
            Interlocked.Exchange(ref consent._externalHandoff, 1);
        }

        return consent;
    }

    private static IEnumerable<string> ReadPathTexts(object? value)
    {
        if (value is string textValue)
        {
            if (IsValidPathText(textValue))
                yield return textValue;
            yield break;
        }

        if (value is not JsonElement element)
            yield break;
        if (element.ValueKind == JsonValueKind.String)
        {
            var elementText = element.GetString();
            if (elementText is not null && IsValidPathText(elementText))
                yield return elementText;
            yield break;
        }

        if (element.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                continue;
            var itemText = item.GetString();
            if (itemText is not null && IsValidPathText(itemText))
                yield return itemText;
        }
    }

    private static bool IsValidPathText(string path) =>
        path.Length > 0
        && path.Length <= 4096
        && !path.Any(character => character < ' ' || character == '\x7f');

    private static bool TryNormalizePath(string path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return false;
        try
        {
            normalized = Path.GetFullPath(path);
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsPresent(ParamKind kind, object value)
    {
        if (value is JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => false,
                JsonValueKind.True => true,
                JsonValueKind.String => !string.IsNullOrEmpty(element.GetString()),
                _ => true,
            };
        }

        if (value is bool flag)
            return kind == ParamKind.Flag ? flag : flag;
        if (value is string text)
            return !string.IsNullOrEmpty(text);
        return true;
    }
}
