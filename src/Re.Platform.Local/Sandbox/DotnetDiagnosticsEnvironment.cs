using System.Collections.Immutable;

namespace Re.Platform.Local.Sandbox;

/// <summary>The closed minimal environment for a .NET worker. It is rebuilt from scratch rather
/// than inherited from the supervisor, disables diagnostics and has no slot for startup hooks,
/// profilers, crash dumps or runtime configuration.</summary>
internal static class DotnetDiagnosticsEnvironment
{
    internal const string EnableDiagnosticsName = "DOTNET_EnableDiagnostics";
    internal const string NoLogoName = "DOTNET_NOLOGO";
    internal const string RootName = "DOTNET_ROOT";
    internal const string LangName = "LANG";
    internal const string PathName = "PATH";

    private static readonly ImmutableHashSet<string> Allowed = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        EnableDiagnosticsName,
        NoLogoName,
        RootName,
        LangName,
        PathName);

    private static readonly ImmutableHashSet<string> Forbidden = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "DOTNET_STARTUP_HOOKS",
        "DOTNET_STARTUP_HOOK",
        "DOTNET_PROFILER",
        "DOTNET_PROFILER_PATH",
        "CORECLR_ENABLE_PROFILING",
        "CORECLR_PROFILER",
        "CORECLR_PROFILER_PATH",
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
        "COREHOST_TRACE",
        "COREHOST_TRACEFILE",
        "COREHOST_TRACE_VERBOSITY");

    /// <summary>Builds the only environment shape a worker may receive: no inherited secrets,
    /// no ambient search path beyond an absolute minimal PATH and diagnostics disabled.</summary>
    internal static ImmutableDictionary<string, string> CreateMinimal(string runtimeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeRoot);
        return ImmutableDictionary.CreateRange(
            StringComparer.Ordinal,
            new KeyValuePair<string, string>[]
            {
                new(LangName, "C"),
                new(EnableDiagnosticsName, "0"),
                new(NoLogoName, "1"),
                new(PathName, "/usr/bin:/bin"),
                new(RootName, runtimeRoot),
            });
    }

    /// <summary>Validates an environment against the closed minimal contract. Diagnostics must be
    /// explicitly disabled, forbidden hook/profiler/dump variables must be absent even if they
    /// would otherwise be unknown, and <c>DOTNET_ROOT</c> must point at the private read-only
    /// runtime root when one is known.</summary>
    internal static ImmutableArray<SandboxRefusal> Validate(
        IReadOnlyDictionary<string, string>? environment,
        string? expectedRuntimeRoot)
    {
        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (environment is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "environment is null"));
            return refusals.ToImmutable();
        }

        var exact = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in environment)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 256)
            {
                refusals.Add(new(
                    SandboxRefusalReason.EnvironmentNotMinimal,
                    "environment variable name is invalid"));
                continue;
            }

            if (key.Contains('\0') || key.Contains('='))
            {
                refusals.Add(new(
                    SandboxRefusalReason.EnvironmentUnsafe,
                    "environment variable name contains an invalid character"));
                continue;
            }

            if (value is null || ContainsControlCharacter(value))
            {
                refusals.Add(new(
                    SandboxRefusalReason.EnvironmentUnsafe,
                    "environment variable value contains a control character"));
                continue;
            }

            if (Forbidden.Contains(key))
            {
                refusals.Add(new(
                    SandboxRefusalReason.EnvironmentUnsafe,
                    "forbidden diagnostics, hook or profiler variable is present"));
                continue;
            }

            if (!Allowed.Contains(key))
            {
                var isRuntimeVariable =
                    key.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase);
                refusals.Add(new(
                    isRuntimeVariable
                        ? SandboxRefusalReason.EnvironmentUnsafe
                        : SandboxRefusalReason.EnvironmentNotMinimal,
                    isRuntimeVariable
                        ? "unexpected runtime environment variable"
                        : "unexpected environment variable"));
                continue;
            }

            exact[key] = value;
        }

        if (!exact.TryGetValue(EnableDiagnosticsName, out var enable) || enable != "0")
            refusals.Add(new(
                SandboxRefusalReason.DiagnosticsNotDisabled,
                "DOTNET_EnableDiagnostics must be 0"));
        if (!exact.TryGetValue(NoLogoName, out var noLogo) || noLogo != "1")
            refusals.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "DOTNET_NOLOGO must be 1"));
        if (!exact.TryGetValue(LangName, out var lang) || lang != "C")
            refusals.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "LANG must be C"));
        if (!exact.TryGetValue(PathName, out var path) || !IsAbsolutePathList(path))
            refusals.Add(new(
                SandboxRefusalReason.EnvironmentNotMinimal,
                "PATH must be a colon-separated list of canonical absolute paths"));
        if (!exact.TryGetValue(RootName, out var root))
            refusals.Add(new(
                SandboxRefusalReason.EnvironmentRuntimeMismatch,
                "DOTNET_ROOT is missing"));
        else if (expectedRuntimeRoot is not null &&
            !string.Equals(root, expectedRuntimeRoot, StringComparison.Ordinal))
            refusals.Add(new(
                SandboxRefusalReason.EnvironmentRuntimeMismatch,
                "DOTNET_ROOT must equal the private runtime root"));

        return refusals.ToImmutable();
    }

    internal static ImmutableDictionary<string, string> Copy(
        IReadOnlyDictionary<string, string> environment) =>
        ImmutableDictionary.CreateRange(StringComparer.Ordinal, environment);

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var character in value)
        {
            if (character < ' ' || character == '\x7f')
                return true;
        }

        return false;
    }

    private static bool IsAbsolutePathList(string value)
    {
        if (value.Length == 0)
            return false;
        foreach (var segment in value.Split(':'))
        {
            if (segment.Length == 0 || !Path.IsPathFullyQualified(segment))
                return false;
            string canonical;
            try
            {
                canonical = Path.GetFullPath(segment);
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }

            if (!string.Equals(canonical, segment, StringComparison.Ordinal))
                return false;
        }

        return true;
    }
}
