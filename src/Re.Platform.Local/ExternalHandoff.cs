using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>The outcome of one host process start attempt. Kept injectable so handoff validation
/// and argument construction can be tested without opening an OS handler or executable.</summary>
internal sealed record ExternalHandoffStartResult(bool Started, int? ProcessId, string? Error);

/// <summary>The host-owned implementation of <see cref="IExternalHandoff"/>. External URIs are
/// opened through the OS shell with <see cref="ProcessStartInfo.UseShellExecute"/>; store-app
/// executables are started directly with an argument list and inherited shell disabled. Expected
/// process-start errors become a typed result instead of an exception. No PATH search is
/// performed: a bare executable token is resolved only when the host supplied an explicit
/// allowlist.</summary>
internal sealed class LocalExternalHandoff : IExternalHandoff
{
    private const int MaxTargetLength = 4096;
    private const int MaxArguments = 256;
    private const int MaxArgumentLength = 4096;
    private const int MaxErrorLength = 512;

    private static readonly HashSet<string> BlockedSchemes = new(StringComparer.Ordinal)
    {
        "file", "http", "https", "javascript", "data", "smb", "ftp", "ws", "wss", "mailto",
    };

    private readonly Func<ProcessStartInfo, ExternalHandoffStartResult> _start;
    private readonly IReadOnlyDictionary<string, string> _executableAllowlist;

    internal LocalExternalHandoff(
        Func<ProcessStartInfo, ExternalHandoffStartResult>? start = null,
        IReadOnlyDictionary<string, string>? executableAllowlist = null)
    {
        _start = start ?? StartProcess;
        _executableAllowlist = executableAllowlist is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(executableAllowlist, StringComparer.Ordinal);
    }

    public Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Target)
            || request.Target.Length > MaxTargetLength
            || HasControl(request.Target))
        {
            return Task.FromResult(Refused("external.invalid-request", "The handoff target is invalid."));
        }

        if (ArgumentsProblem(request.Arguments) is { } argumentsProblem)
            return Task.FromResult(Refused("external.invalid-request", argumentsProblem));

        if (TryReadUri(request, out var uri, out var schemeError))
        {
            if (schemeError is not null)
                return Task.FromResult(Refused("external.scheme-denied", schemeError));
            if (request.Arguments is { Count: > 0 })
            {
                return Task.FromResult(Refused(
                    "external.invalid-request",
                    "A URI handoff does not accept arguments."));
            }

            var uriStart = new ProcessStartInfo
            {
                FileName = uri!.AbsoluteUri,
                UseShellExecute = true,
                CreateNoWindow = true,
            };
            return Task.FromResult(Run(uriStart));
        }

        if (!string.IsNullOrWhiteSpace(request.Scheme))
        {
            return Task.FromResult(Refused(
                "external.invalid-request",
                "A store-app handoff does not accept a URI scheme."));
        }

        string executable;
        if (Path.IsPathFullyQualified(request.Target))
        {
            if (!TryResolveExecutable(request.Target, out executable))
            {
                return Task.FromResult(Refused(
                    "external.target-invalid",
                    "The handoff executable target is not a safe regular file."));
            }
        }
        else if (IsSimpleToken(request.Target)
            && _executableAllowlist.TryGetValue(request.Target, out var allowlisted)
            && Path.IsPathFullyQualified(allowlisted)
            && TryResolveExecutable(allowlisted, out executable))
        {
            // Host-owned allowlist only; no PATH search for arbitrary guest names.
        }
        else
        {
            return Task.FromResult(Refused(
                "external.target-invalid",
                "The handoff target is not an approved absolute executable or host-allowlisted name."));
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (request.Arguments is { } arguments)
        {
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
        }

        return Task.FromResult(Run(startInfo));
    }

    private ExternalHandoffResult Run(ProcessStartInfo startInfo)
    {
        try
        {
            var outcome = _start(startInfo);
            if (!outcome.Started)
            {
                return Refused(
                    "external.start-failed",
                    Bound(outcome.Error ?? "The operating system refused the handoff."),
                    outcome.ProcessId);
            }

            return new ExternalHandoffResult(
                Started: true,
                ProcessId: outcome.ProcessId);
        }
        catch (Exception exception) when (
            exception is Win32Exception
                or InvalidOperationException
                or PlatformNotSupportedException
                or IOException
                or UnauthorizedAccessException)
        {
            return Refused("external.start-failed", Bound(exception.Message));
        }
    }

    private static ExternalHandoffStartResult StartProcess(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return new ExternalHandoffStartResult(
                false,
                null,
                "The operating system started no handoff process.");
        }
        if (startInfo.RedirectStandardOutput)
            _ = DrainAsync(process.StandardOutput);
        if (startInfo.RedirectStandardError)
            _ = DrainAsync(process.StandardError);
        return new ExternalHandoffStartResult(true, process.Id, null);
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        try
        {
            var buffer = new char[4096];
            while (await reader.ReadAsync(buffer).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception exception) when (
            exception is IOException
                or ObjectDisposedException
                or InvalidOperationException)
        {
            // The handoff front process may close or dispose before its pipes drain.
        }
    }

    private static bool TryReadUri(
        ExternalHandoffRequest request,
        out Uri? uri,
        out string? schemeError)
    {
        uri = null;
        schemeError = null;
        var target = request.Target;
        var explicitScheme = request.Scheme is { Length: > 0 } scheme
            ? scheme
            : null;
        if (!LooksLikeUri(target, explicitScheme))
            return false;

        if (!Uri.TryCreate(target, UriKind.Absolute, out var parsed)
            || !parsed.IsAbsoluteUri)
        {
            schemeError = "The external URI target is not an absolute URI.";
            return true;
        }

        var actualScheme = parsed.Scheme.ToLowerInvariant();
        if (explicitScheme is not null
            && !string.Equals(explicitScheme, actualScheme, StringComparison.OrdinalIgnoreCase))
        {
            schemeError = "The external URI scheme does not match the requested scheme.";
            return true;
        }

        if (parsed.IsFile
            || BlockedSchemes.Contains(actualScheme)
            || parsed.IsLoopback
            || IsLocalhostOrIpLiteral(parsed))
        {
            schemeError = "The external URI scheme, host or address is not permitted.";
            return true;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            schemeError = "The external URI must not carry user info.";
            return true;
        }

        uri = parsed;
        return true;
    }

    private static bool LooksLikeUri(string target, string? explicitScheme)
    {
        if (explicitScheme is not null)
            return true;
        if (Path.IsPathFullyQualified(target) || target.StartsWith('/') || target.StartsWith('\\'))
            return false;
        if (target.Length >= 3 && char.IsAsciiLetter(target[0]) && target[1] == ':'
            && (target[2] == '/' || target[2] == '\\'))
        {
            return false;
        }

        return target.Contains("://", StringComparison.Ordinal)
            || (target.Length >= 2
                && char.IsAsciiLetter(target[0])
                && target[1] == ':');
    }

    private static bool IsLocalhostOrIpLiteral(Uri uri)
    {
        var host = uri.Host;
        if (string.IsNullOrEmpty(host))
            return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var candidate = host.StartsWith('[') && host.EndsWith(']')
            ? host[1..^1]
            : host;
        return IPAddress.TryParse(candidate, out _);
    }

    private static bool TryResolveExecutable(string path, out string full)
    {
        full = string.Empty;
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > MaxTargetLength
            || HasControl(path)
            || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            if (HasDotSegment(path))
                return false;
            var candidate = Path.GetFullPath(path);
            if (!File.Exists(candidate))
                return false;
            var info = new FileInfo(candidate);
            if (info.LinkTarget is not null)
                return false;
            if (OperatingSystem.IsWindows()
                && (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
            full = candidate;
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or IOException
                or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasDotSegment(string path)
    {
        foreach (var segment in path.Split(
                     ['/', '\\'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
                return true;
        }
        return false;
    }

    private static bool IsSimpleToken(string value)
    {
        if (value.Length is < 1 or > 128)
            return false;
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('-' or '_' or '.'))
            {
                return false;
            }
        }
        return true;
    }

    private static string? ArgumentsProblem(IReadOnlyList<string>? arguments)
    {
        if (arguments is null)
            return null;
        if (arguments.Count > MaxArguments)
            return $"The handoff request carries more than {MaxArguments} arguments.";
        foreach (var argument in arguments)
        {
            if (argument is null
                || argument.Length > MaxArgumentLength
                || HasControl(argument))
            {
                return "A handoff argument is invalid.";
            }
        }
        return null;
    }

    private static bool HasControl(string value)
    {
        foreach (var character in value)
        {
            if (character == '\0' || char.IsControl(character))
                return true;
        }
        return false;
    }

    private static ExternalHandoffResult Refused(
        string code,
        string message,
        int? processId = null) =>
        new(
            Started: false,
            ErrorCode: code,
            Error: Bound(message),
            ProcessId: processId);

    private static string Bound(string message) =>
        message.Length <= MaxErrorLength
            ? message
            : message[..MaxErrorLength];
}
