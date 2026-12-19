using System.Runtime.CompilerServices;
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.PassiveSentinel;

/// <summary>An admissible module fixture whose only behavior is to trip when its code executes.
/// Passive commands may read its manifest, but any path that loads the assembly, runs the module
/// initializer, constructs the entry point or invokes registration writes the marker and exits
/// with the sentinel status.</summary>
public sealed class PassiveSentinelModule : ILauncherModule
{
    static PassiveSentinelModule() => SentinelTrip.Trip("entry.static-constructor");

    /// <inheritdoc />
    public string Id => "passive-sentinel";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("passive-sentinel", "Passive sentinel fixture", 500),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        SentinelTrip.Trip("entry.register");
    }
}

internal static class PassiveSentinelInitializer
{
    [ModuleInitializer]
    internal static void Initialize() => SentinelTrip.Trip("module-initializer");
}

internal static class SentinelTrip
{
    internal const int ExitCode = 97;

    internal static void Trip(string phase)
    {
        var marker = Environment.GetEnvironmentVariable("RL_PASSIVE_SENTINEL_MARKER");
        if (string.IsNullOrWhiteSpace(marker))
        {
            marker = Path.Combine(
                Path.GetTempPath(),
                $"rook-passive-sentinel-{Environment.ProcessId}.marker");
        }

        try
        {
            var directory = Path.GetDirectoryName(marker);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            File.AppendAllText(
                marker,
                $"tripped phase={phase} process={Environment.ProcessId}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The exit code still fails the command; the marker is the persisted evidence.
        }

        Environment.Exit(ExitCode);
    }
}
