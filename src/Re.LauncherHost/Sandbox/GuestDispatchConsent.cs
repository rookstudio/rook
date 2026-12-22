using System.Text.Json;
using Re.Contracts.Commands;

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
        IReadOnlyList<string>? writePaths)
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
    }

    internal bool TryConsumeLaunch() => Interlocked.Exchange(ref _launch, 1) == 0;

    internal bool TryConsumeProcessSession() => Interlocked.Exchange(ref _processSession, 1) == 0;

    internal bool TryConsumeExternalHandoff() => Interlocked.Exchange(ref _externalHandoff, 1) == 0;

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
