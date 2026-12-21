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
    private readonly HashSet<string> _readPaths;

    internal GuestDispatchConsent() : this(null)
    {
    }

    private GuestDispatchConsent(IReadOnlyList<string>? readPaths = null)
    {
        _readPaths = readPaths is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(readPaths, OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
    }

    internal bool TryConsumeLaunch() => Interlocked.Exchange(ref _launch, 1) == 0;

    internal bool TryConsumeProcessSession() => Interlocked.Exchange(ref _processSession, 1) == 0;

    /// <summary>True when this dispatch carries host-parsed consent for exactly this path.
    /// Directory and file inputs are user-selected values from the host command line; consent is
    /// scoped to this one dispatch and never widens to a parent or child path.</summary>
    internal bool AllowsReadPath(string fullPath)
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

        return _readPaths.Contains(normalized);
    }

    /// <summary>Derives process and selected-input consent solely from the host command
    /// declaration and the values the host CLI parsed for that invocation. A process-effect flag
    /// must be true; a process-effect option or argument must be present and non-empty. Directory
    /// or file inputs grant read consent only for their exact host-parsed path. Absent consent
    /// means the guest command cannot authorize host launch, process, or selected-path reads.</summary>
    internal static GuestDispatchConsent? Derive(
        CommandDeclaration declaration,
        IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(values);
        var process = false;
        List<string>? readPaths = null;
        foreach (var parameter in declaration.Params)
        {
            if (!values.TryGetValue(parameter.Name, out var value) || value is null)
                continue;
            if ((parameter.Effect & ParamEffect.Process) != 0
                && IsPresent(parameter.Kind, value))
            {
                process = true;
            }

            if (parameter.Control is ParamControl.Directory or ParamControl.File
                && TryGetPathText(value, out var path)
                && TryNormalizePath(path, out var normalizedPath))
            {
                readPaths ??= [];
                readPaths.Add(normalizedPath);
            }
        }

        if (!process && readPaths is null)
            return null;
        var consent = new GuestDispatchConsent(readPaths);
        if (!process)
        {
            // No process capability was granted by this dispatch; leave both counters consumed so
            // a guest that later tries launch/process through this same consent is refused.
            Interlocked.Exchange(ref consent._launch, 1);
            Interlocked.Exchange(ref consent._processSession, 1);
        }

        return consent;
    }

    private static bool TryGetPathText(object? value, out string path)
    {
        path = string.Empty;
        if (value is string text)
        {
            path = text;
        }
        else if (value is JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                path = element.GetString() ?? string.Empty;
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        path = item.GetString() ?? string.Empty;
                }
            }
        }

        return path.Length > 0
            && path.Length <= 4096
            && !path.Any(character => character < ' ' || character == '\x7f');
    }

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
