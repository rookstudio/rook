using System.Collections.Immutable;
using System.Text;

namespace Re.Platform.Local.Sandbox;

/// <summary>Sanitized environment contract for confined helper commands. The host builder starts
/// from a fixed minimal base (PATH/TMPDIR/LANG and the .NET runtime safety variables) and merges
/// only bounded guest variables after rejecting loader, hook, profiler and shell-injection keys
/// case-insensitively. The native helper enforces the same final contract.</summary>
internal static class SandboxCommandEnvironment
{
    internal const string LangName = "LANG";
    internal const string PathName = "PATH";
    internal const string TmpDirName = "TMPDIR";
    internal const string EnableDiagnosticsName = "DOTNET_EnableDiagnostics";
    internal const string NoLogoName = "DOTNET_NOLOGO";
    internal const string RootName = "DOTNET_ROOT";

    internal const string DefaultPath = "/usr/local/bin:/usr/bin:/bin";
    internal const string DefaultTmpDir = "/tmp";

    private static readonly ImmutableHashSet<string> GuestForbiddenExact =
        ImmutableHashSet.Create(
            StringComparer.OrdinalIgnoreCase,
            "JAVA_TOOL_OPTIONS",
            "_JAVA_OPTIONS",
            "JDK_JAVA_OPTIONS",
            "CLASSPATH",
            "GCONV_PATH",
            "LOCPATH",
            "HOSTALIASES",
            "BASH_ENV",
            "ENV",
            "ZDOTDIR",
            "SHELLOPTS",
            "BASHOPTS",
            "PROMPT_COMMAND",
            "PS4",
            "TMPDIR",
            "TEMP",
            "TMP",
            "COREHOST_TRACE",
            "COREHOST_TRACEFILE",
            "COREHOST_TRACE_VERBOSITY",
            "DOTNET_STARTUP_HOOKS",
            "DOTNET_STARTUP_HOOK",
            "DOTNET_PROFILER",
            "DOTNET_PROFILER_PATH",
            "DOTNET_ADDITIONAL_DEPS",
            "DOTNET_SHARED_STORE",
            "DOTNET_DbgEnableMiniDump",
            "COMPlus_DbgEnableMiniDump",
            "DOTNET_DbgMiniDumpName",
            "COMPlus_DbgMiniDumpName",
            "DOTNET_DbgMiniDumpType",
            "COMPlus_DbgMiniDumpType",
            "DOTNET_DiagnosticPorts",
            "DOTNET_DefaultDiagnosticPortSuspend",
            "DOTNET_WaitForDebugger",
            "COMPlus_EnableDiagnostics",
            "DOTNET_EnableCrashReport",
            "DOTNET_EnableEventPipe",
            "CORECLR_ENABLE_PROFILING",
            "CORECLR_PROFILER",
            "CORECLR_PROFILER_PATH",
            "CORECLR_PROFILER_PATH_32",
            "CORECLR_PROFILER_PATH_64");

    private static readonly string[] ForbiddenPrefixes =
    [
        "LD_",
        "DYLD_",
        "CORECLR_",
        "COMPLUS_",
        "COREHOST_",
        "PYTHON",
        "NODE_",
        "RUBY",
        "PERL",
    ];

    /// <summary>Builds the final command environment from a host runtime root and the guest's
    /// requested variables. Dangerous guest keys are refused rather than dropped.</summary>
    internal static ImmutableDictionary<string, string> BuildForGuest(
        IReadOnlyDictionary<string, string>? guestEnvironment,
        string runtimeRoot,
        out ImmutableArray<SandboxRefusal> refusals)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeRoot);
        var builder = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (guestEnvironment is not null &&
            guestEnvironment.Count > SandboxHelperProtocol.MaximumEnvironmentCount)
        {
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "environment count is out of range"));
            refusals = builder.ToImmutable();
            return ImmutableDictionary<string, string>.Empty;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [LangName] = "C",
            [PathName] = DefaultPath,
            [TmpDirName] = DefaultTmpDir,
            [EnableDiagnosticsName] = "0",
            [NoLogoName] = "1",
            [RootName] = runtimeRoot,
        };

        if (guestEnvironment is not null)
        {
            foreach (var (key, value) in guestEnvironment)
            {
                if (string.IsNullOrEmpty(key) ||
                    key.Length > SandboxHelperProtocol.MaximumEnvironmentKeyLength)
                {
                    builder.Add(new(
                        SandboxRefusalReason.EnvironmentNotMinimal,
                        "environment variable name is invalid"));
                    continue;
                }

                if (key.Contains('\0') || key.Contains('=') || ContainsControl(key))
                {
                    builder.Add(new(
                        SandboxRefusalReason.EnvironmentUnsafe,
                        "environment variable name contains an invalid character"));
                    continue;
                }

                if (value is null ||
                    Encoding.UTF8.GetByteCount(value) >
                    SandboxHelperProtocol.MaximumEnvironmentValueLength ||
                    ContainsControl(value))
                {
                    builder.Add(new(
                        SandboxRefusalReason.EnvironmentUnsafe,
                        "environment variable value is invalid"));
                    continue;
                }

                if (IsGuestForbiddenKey(key))
                {
                    builder.Add(new(
                        SandboxRefusalReason.EnvironmentUnsafe,
                        "forbidden injection or runtime variable is present"));
                    continue;
                }

                if (string.Equals(key, PathName, StringComparison.Ordinal) &&
                    !IsAbsolutePathList(value))
                {
                    builder.Add(new(
                        SandboxRefusalReason.EnvironmentNotMinimal,
                        "PATH must be a colon-separated list of canonical absolute paths"));
                    continue;
                }

                if (string.Equals(key, LangName, StringComparison.Ordinal) &&
                    value.Length == 0)
                {
                    builder.Add(new(
                        SandboxRefusalReason.EnvironmentNotMinimal,
                        "LANG must not be empty"));
                    continue;
                }

                result[key] = value;
            }
        }

        if (result.Count > SandboxHelperProtocol.MaximumEnvironmentCount)
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "environment count is out of range"));

        refusals = builder.ToImmutable();
        return refusals.IsEmpty
            ? ImmutableDictionary.CreateRange(StringComparer.Ordinal, result)
            : ImmutableDictionary<string, string>.Empty;
    }

    /// <summary>Validates a complete command mode environment exactly as the native helper does.
    /// The host builder supplies PATH, TMPDIR and LANG; runtime variables are restricted to the
    /// three safe .NET controls.</summary>
    internal static ImmutableArray<SandboxRefusal> Validate(
        IReadOnlyDictionary<string, string>? environment,
        string? runtimeRoot)
    {
        var builder = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (environment is null)
        {
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "environment is null"));
            return builder.ToImmutable();
        }

        if (environment.Count > SandboxHelperProtocol.MaximumEnvironmentCount)
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "environment count is out of range"));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in environment)
        {
            if (string.IsNullOrEmpty(key) ||
                key.Length > SandboxHelperProtocol.MaximumEnvironmentKeyLength)
            {
                builder.Add(new(
                    SandboxRefusalReason.EnvironmentNotMinimal,
                    "environment variable name is invalid"));
                continue;
            }

            if (key.Contains('\0') || key.Contains('=') || ContainsControl(key))
            {
                builder.Add(new(
                    SandboxRefusalReason.EnvironmentUnsafe,
                    "environment variable name contains an invalid character"));
                continue;
            }

            if (value is null ||
                Encoding.UTF8.GetByteCount(value) >
                SandboxHelperProtocol.MaximumEnvironmentValueLength ||
                ContainsControl(value))
            {
                builder.Add(new(
                    SandboxRefusalReason.EnvironmentUnsafe,
                    "environment variable value is invalid"));
                continue;
            }

            if (IsFinalForbiddenKey(key))
            {
                builder.Add(new(
                    SandboxRefusalReason.EnvironmentUnsafe,
                    "forbidden injection or runtime variable is present"));
                continue;
            }

            if (!seen.Add(key))
                builder.Add(new(
                    SandboxRefusalReason.EnvironmentUnsafe,
                    "duplicate environment variable"));
        }

        if (!environment.TryGetValue(PathName, out var path))
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "PATH is missing"));
        else if (!IsAbsolutePathList(path))
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "PATH must be a colon-separated list of canonical absolute paths"));

        if (!environment.TryGetValue(TmpDirName, out var tmpDir))
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "TMPDIR is missing"));
        else if (!IsCanonicalAbsolute(tmpDir))
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "TMPDIR must be a canonical absolute path"));

        if (!environment.TryGetValue(LangName, out var lang))
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "LANG is missing"));
        else if (lang.Length == 0)
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "LANG must not be empty"));

        if (environment.TryGetValue(EnableDiagnosticsName, out var diagnostics) &&
            diagnostics != "0")
            builder.Add(new(
                SandboxRefusalReason.DiagnosticsNotDisabled,
                "DOTNET_EnableDiagnostics must be 0"));
        if (environment.TryGetValue(NoLogoName, out var noLogo) && noLogo != "1")
            builder.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "DOTNET_NOLOGO must be 1"));
        if (environment.TryGetValue(RootName, out var root))
        {
            if (runtimeRoot is not null &&
                !string.Equals(root, runtimeRoot, StringComparison.Ordinal))
                builder.Add(new(
                    SandboxRefusalReason.EnvironmentRuntimeMismatch,
                    "DOTNET_ROOT must equal the private runtime root"));
        }

        return builder.ToImmutable();
    }

    internal static bool IsGuestForbiddenKey(string key)
    {
        if (GuestForbiddenExact.Contains(key))
            return true;
        var upper = key.ToUpperInvariant();
        if (upper.StartsWith("DOTNET_", StringComparison.Ordinal))
            return true;
        foreach (var prefix in ForbiddenPrefixes)
        {
            if (upper.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    internal static bool IsFinalForbiddenKey(string key)
    {
        if (string.Equals(key, EnableDiagnosticsName, StringComparison.Ordinal) ||
            string.Equals(key, NoLogoName, StringComparison.Ordinal) ||
            string.Equals(key, RootName, StringComparison.Ordinal))
            return false;
        if (key.Equals("TMPDIR", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("TEMP", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("TMP", StringComparison.OrdinalIgnoreCase))
            return false;
        if (GuestForbiddenExact.Contains(key))
            return true;
        var upper = key.ToUpperInvariant();
        if (upper.StartsWith("DOTNET_", StringComparison.Ordinal))
            return true;
        foreach (var prefix in ForbiddenPrefixes)
        {
            if (upper.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    internal static bool IsCanonicalAbsolute(string? value)
    {
        if (string.IsNullOrEmpty(value) ||
            value.Length > SandboxHelperProtocol.MaximumPathLength ||
            value[0] != '/' ||
            ContainsControl(value))
            return false;
        if (value == "/")
            return true;
        if (value.EndsWith('/'))
            return false;
        foreach (var segment in value[1..].Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }

        return true;
    }

    internal static bool IsAbsolutePathList(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;
        foreach (var segment in value.Split(':'))
        {
            if (segment.Length == 0 || !IsCanonicalAbsolute(segment))
                return false;
        }

        return true;
    }

    private static bool ContainsControl(string value)
    {
        foreach (var character in value)
        {
            if (character < ' ' || character == '\x7f')
                return true;
        }

        return false;
    }
}
