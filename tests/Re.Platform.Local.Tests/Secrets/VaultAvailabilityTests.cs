using FluentAssertions;
using Re.Platform.Local.Secrets;

namespace Re.Platform.Local.Tests.Secrets;

// PATH is process-global; this class mutates and restores it, so it must not run beside another test
// that also reads the environment.
[CollectionDefinition(nameof(VaultAvailabilityTests), DisableParallelization = true)]
public sealed class VaultAvailabilityCollection;

[Collection(nameof(VaultAvailabilityTests))]
public sealed class VaultAvailabilityTests : IDisposable
{
    private readonly string? _originalPath = Environment.GetEnvironmentVariable("PATH");
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "relauncher-vault-path-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void InspectAvailability_ClientOnPath_IsAvailable()
    {
        Directory.CreateDirectory(_root);
        var client = Path.Combine(_root, "secret-tool");
        File.WriteAllText(client, string.Empty);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(client,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Environment.SetEnvironmentVariable("PATH", _root);

        SecretServiceVault.InspectAvailability().Should().Be(VaultClientAvailability.Available);
    }

    [Fact]
    public void InspectAvailability_NonExecutableClient_IsUnavailable()
    {
        if (OperatingSystem.IsWindows())
            return;

        Directory.CreateDirectory(_root);
        var client = Path.Combine(_root, "secret-tool");
        File.WriteAllText(client, string.Empty);
        File.SetUnixFileMode(client, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Environment.SetEnvironmentVariable("PATH", _root);

        SecretServiceVault.InspectAvailability().Should().Be(VaultClientAvailability.Unavailable);
    }

    [Fact]
    public void InspectAvailability_ClientAbsent_IsUnavailable()
    {
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("PATH", _root);

        SecretServiceVault.InspectAvailability().Should().Be(VaultClientAvailability.Unavailable);
    }

    [Fact]
    public void InspectAvailability_EmptyPath_IsUnavailable()
    {
        Environment.SetEnvironmentVariable("PATH", string.Empty);

        SecretServiceVault.InspectAvailability().Should().Be(VaultClientAvailability.Unavailable);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _originalPath);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
