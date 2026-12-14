using System.Net;
using FluentAssertions;
using Re.Platform;

namespace Re.GameKit.Tests;

public sealed class JavaRuntimeProvisionerTests
{
    [Fact]
    public async Task DiscoversExtraRootsAndSystemPathThroughEnvironment()
    {
        using var tree = new TempTree();
        var extra = CreateHome(tree.PathOf("extra-jdk"), "21.0.1");
        var system = CreateHome(tree.PathOf("system-jdk"), "25.0.2");
        var handler = new NoNetworkHandler();
        using var http = new HttpClient(handler);
        var provisioner = new JavaRuntimeProvisioner(
            http, new Probe(), new FakeEnvironment());
        var request = new JavaRuntimeRequest(
            17, "Eclipse Adoptium", "jdk", tree.PathOf("managed"), false, [])
        {
            ExtraRoots = [extra],
        };

        var fromExtra = await provisioner.FindAsync(request);

        fromExtra.Should().NotBeNull();
        fromExtra!.Installed.Should().BeTrue();
        fromExtra.JavaExecutable.Should().Be(JavaHomes.Executable(extra));
        fromExtra.Version.Should().Be("21.0.1");

        var withPath = new JavaRuntimeProvisioner(
            http,
            new Probe(),
            new FakeEnvironment(javaHome: system));
        var fromPath = await withPath.FindAsync(new JavaRuntimeRequest(
            17, "Eclipse Adoptium", "jdk", tree.PathOf("managed"), false, []));

        fromPath.Should().NotBeNull();
        fromPath!.JavaExecutable.Should().Be(JavaHomes.Executable(system));
        fromPath.Version.Should().Be("25.0.2");
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task PrefersManagedOnTieAndHighestMajorAcrossRoots()
    {
        using var tree = new TempTree();
        var root = tree.PathOf("managed");
        var managed = CreateHome(Path.Combine(root, "21.0.1"), "21.0.1");
        var extraSame = CreateHome(tree.PathOf("extra-21"), "21.0.9");
        var extraNewer = CreateHome(tree.PathOf("extra-25"), "25.0.1");
        var handler = new NoNetworkHandler();
        using var http = new HttpClient(handler);
        var provisioner = new JavaRuntimeProvisioner(
            http, new Probe(), new FakeEnvironment());

        var tied = await provisioner.FindAsync(new JavaRuntimeRequest(
            21, "Eclipse Adoptium", "jdk", root, false, [])
        {
            ExtraRoots = [extraSame],
        });
        tied.Should().NotBeNull();
        tied!.JavaExecutable.Should().Be(JavaHomes.Executable(managed));
        tied.Version.Should().Be("21.0.1");

        var newer = await provisioner.FindAsync(new JavaRuntimeRequest(
            21, "Eclipse Adoptium", "jdk", root, false, [])
        {
            ExtraRoots = [extraSame, extraNewer],
        });
        newer.Should().NotBeNull();
        newer!.JavaExecutable.Should().Be(JavaHomes.Executable(extraNewer));
        newer.Version.Should().Be("25.0.1");
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task FindUsesNoNetworkAndInstallReusesManagedRuntime()
    {
        using var tree = new TempTree();
        var root = tree.PathOf("managed");
        var installed = CreateHome(Path.Combine(root, "21.0.4"), "21.0.4");
        var handler = new NoNetworkHandler();
        using var http = new HttpClient(handler);
        var provisioner = new JavaRuntimeProvisioner(
            http, new Probe(), new FakeEnvironment());
        var request = new JavaRuntimeRequest(
            21, "Eclipse Adoptium", "jdk", root, false, []);

        var found = await provisioner.FindAsync(request);
        found.Should().NotBeNull();
        found!.JavaExecutable.Should().Be(JavaHomes.Executable(installed));

        var progress = new List<JavaRuntimeProgress>();
        var installedResult = await provisioner.InstallAsync(
            request,
            new RecordingProgress(progress));

        installedResult.Installed.Should().BeTrue();
        installedResult.JavaExecutable.Should().Be(JavaHomes.Executable(installed));
        progress.Should().Contain(item => item.Stage == "cached");
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task NullEnvironmentKeepsLegacyManagedScan()
    {
        using var tree = new TempTree();
        var root = tree.PathOf("managed");
        var installed = CreateHome(Path.Combine(root, "21.0.4"), "21.0.4");
        using var http = new HttpClient(new NoNetworkHandler());
        var provisioner = new JavaRuntimeProvisioner(http, new Probe());

        var found = await provisioner.FindAsync(new JavaRuntimeRequest(
            21, "Eclipse Adoptium", "jdk", root, false, []));

        found.Should().NotBeNull();
        found!.JavaExecutable.Should().Be(JavaHomes.Executable(installed));
        found.Version.Should().Be("21.0.4");
    }

    private static string CreateHome(string home, string version)
    {
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(JavaHomes.Executable(home), string.Empty);
        File.WriteAllText(
            Path.Combine(home, "release"),
            $"JAVA_VERSION=\"{version}\"\n");
        return home;
    }

    private sealed class RecordingProgress(List<JavaRuntimeProgress> reports)
        : IProgress<JavaRuntimeProgress>
    {
        public void Report(JavaRuntimeProgress value) => reports.Add(value);
    }

    private sealed class FakeEnvironment(
        string? javaHome = null,
        string? path = null) : IPlatformEnvironment
    {
        public string? GetEnvironmentVariable(string name) => name switch
        {
            "JAVA_HOME" => javaHome,
            "PATH" => path,
            _ => null,
        };

        public string GetFolderPath(Environment.SpecialFolder folder) => string.Empty;

        public string ExpandEnvironmentVariables(string value) => value;

        public string UserName => "test";

        public bool IsWindows => false;

        public bool IsLinux => false;
    }

    private sealed class Probe : IJavaRuntimeProbe
    {
        public Task<JavaRuntimeInfo> InspectAsync(
            string executable,
            int minimumMajor,
            CancellationToken ct = default) =>
            Task.FromResult(new JavaRuntimeInfo(
                executable,
                true,
                true,
                Math.Max(minimumMajor, 21),
                "Java"));
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("Network must not be used.");
        }
    }
}
