using Re.Platform.Local;

namespace Re.Daemon.Tests.Server;

/// <summary>Serializes tests that temporarily point the host detector at throwaway override
/// paths, so no daemon test ever probes a real user home.</summary>
internal sealed class ApplicationInstallTriggerTestEnvironment : IDisposable
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly (string Name, string? Value)[] _previous;
    private int _disposed;

    private ApplicationInstallTriggerTestEnvironment((string Name, string? Value)[] previous)
    {
        _previous = previous;
    }

    internal static ApplicationInstallTriggerTestEnvironment Acquire(
        string steam,
        string discord,
        string epic)
    {
        Gate.Wait();
        try
        {
            (string Name, string? Value)[] values =
            [
                (ApplicationInstallDetector.SteamPathOverrideVariable, steam),
                (ApplicationInstallDetector.DiscordPathOverrideVariable, discord),
                (ApplicationInstallDetector.EpicPathOverrideVariable, epic),
            ];
            var previous = values
                .Select(value => (value.Name, Environment.GetEnvironmentVariable(value.Name)))
                .ToArray();
            foreach (var (name, value) in values)
                Environment.SetEnvironmentVariable(name, value);
            return new ApplicationInstallTriggerTestEnvironment(previous);
        }
        catch
        {
            Gate.Release();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try
        {
            foreach (var (name, value) in _previous)
                Environment.SetEnvironmentVariable(name, value);
        }
        finally
        {
            Gate.Release();
        }
    }
}
