using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

internal static class SandboxTestSupport
{
    internal static LinuxSandboxHostSnapshot AvailableSnapshot() => new(
        true,
        Architecture.X64,
        Architecture.X64,
        "6.17.9-arch1-1",
        new LandlockSnapshot(6, null),
        SeccompMode.Filter,
        new UserNamespaceSnapshot(true, 65536, true, true),
        new AppArmorSnapshot(true, "unconfined", false, false),
        new CgroupV2Snapshot(
            true,
            "/user.slice/test",
            ImmutableArray.Create("cpu", "memory", "pids"),
            true,
            true,
            null));
}

internal sealed class SandboxFixture : IDisposable
{
    internal string Root { get; }
    internal string RuntimeRoot { get; }
    internal string PackageRoot { get; }
    internal string Executable { get; }

    internal SandboxFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "rook-sandbox-" + Guid.NewGuid().ToString("N"));
        RuntimeRoot = Path.Combine(Root, "runtime");
        PackageRoot = Path.Combine(Root, "package");
        Directory.CreateDirectory(RuntimeRoot);
        Directory.CreateDirectory(PackageRoot);
        Executable = Path.Combine(RuntimeRoot, "worker");
        File.WriteAllText(Executable, "#!/bin/sh\nexit 0\n");
        MakeExecutable(Executable);
    }

    internal SandboxLaunchRequest Request(
        string? executable = null,
        string? runtimeRoot = null,
        ImmutableArray<string>? roots = null,
        ImmutableDictionary<string, string>? environment = null) =>
        new(
            executable ?? Executable,
            runtimeRoot ?? RuntimeRoot,
            roots ?? ImmutableArray.Create(RuntimeRoot, PackageRoot),
            environment ?? DotnetDiagnosticsEnvironment.CreateMinimal(RuntimeRoot));

    internal ImmutableDictionary<string, string> EnvironmentWith(
        params (string Key, string? Value)[] changes)
    {
        var builder = DotnetDiagnosticsEnvironment.CreateMinimal(RuntimeRoot).ToBuilder();
        foreach (var (key, value) in changes)
        {
            if (value is null)
            {
                builder.Remove(key);
            }
            else
            {
                builder[key] = value;
            }
        }

        return builder.ToImmutable();
    }

    internal static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
