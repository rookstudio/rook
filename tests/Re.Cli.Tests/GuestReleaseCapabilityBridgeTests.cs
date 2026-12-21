using System.Collections.Immutable;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Host;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

internal sealed record ReleaseCapabilityCommandInput(
    [property: Argument("source", Control = ParamControl.Directory)] string? Source = null,
    [property: Option("--file", Control = ParamControl.File)] string? File = null,
    [property: Flag("--allow-launch", Effect = ParamEffect.Process)] bool AllowLaunch = false,
    [property: Option("--process", Effect = ParamEffect.Process)] string? Process = null);

internal static class ReleaseCapabilityTestSupport
{
    internal static readonly CommandDeclaration Declaration = CommandDeclarationBuilder.Build<
        ReleaseCapabilityCommandInput>(
        new CommandAttribute("test.release-capability") { Summary = "Release capability fixture." });

    internal static GuestDispatchConsent? Derive(IReadOnlyDictionary<string, object?> values) =>
        GuestDispatchConsent.Derive(Declaration, values);

    internal static GuestDispatchConsent ConsentForDirectory(string path) =>
        Derive(new Dictionary<string, object?> { ["source"] = path })
        ?? throw new InvalidOperationException("Directory consent was not derived.");
}

internal sealed class ReleaseCapabilityTempRoot : IDisposable
{
    public ReleaseCapabilityTempRoot()
    {
        Root = Directory.CreateTempSubdirectory("rook-release-capability-").FullName;
    }

    public string Root { get; }

    public string Dir(params string[] parts)
    {
        var path = Path.Combine([Root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    public string WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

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

public sealed class GuestReleaseCapabilityBridgeTests
{
    [Fact]
    public void Derive_CapturesExactDirectoryAndFilePathsFromJsonElementAndStringValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rook-consent-dir");
        var file = Path.Combine(directory, "sub", "input.txt");
        var consent = ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
        {
            ["source"] = JsonSerializer.SerializeToElement(directory),
            ["file"] = file,
        });

        consent.Should().NotBeNull();
        consent!.AllowsReadPath(directory).Should().BeTrue();
        consent.AllowsReadPath(file).Should().BeTrue();

        consent.AllowsReadPath(Path.GetDirectoryName(directory)!).Should().BeFalse();
        consent.AllowsReadPath(Path.Combine(directory, "child")).Should().BeFalse();
        consent.AllowsReadPath(Path.Combine(directory, "sub")).Should().BeFalse();
        consent.AllowsReadPath(file + Path.DirectorySeparatorChar + "child").Should().BeFalse();
        consent.AllowsReadPath(file + "\u0001").Should().BeFalse();
        consent.AllowsReadPath("relative/path").Should().BeFalse();
        consent.AllowsReadPath(string.Empty).Should().BeFalse();
    }

    [Fact]
    public void Derive_ProcessFlagFalseAndEmptyProcessOptionDoNotAllowLaunchOrProcess()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rook-consent-dir");
        var consent = ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
        {
            ["source"] = directory,
            ["allow-launch"] = JsonSerializer.SerializeToElement(false),
            ["process"] = string.Empty,
        });

        consent.Should().NotBeNull();
        consent!.AllowsReadPath(directory).Should().BeTrue();
        consent.TryConsumeLaunch().Should().BeFalse();
        consent.TryConsumeProcessSession().Should().BeFalse();
    }

    [Fact]
    public void Derive_DirectoryOnlyConsentConsumesLaunchAndProcessCounters()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rook-consent-dir");
        var consent = ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
        {
            ["source"] = directory,
        });

        consent.Should().NotBeNull();
        consent!.AllowsReadPath(directory).Should().BeTrue();
        consent.TryConsumeLaunch().Should().BeFalse();
        consent.TryConsumeProcessSession().Should().BeFalse();
    }

    [Fact]
    public void Derive_ProcessFlagTrueAllowsLaunchAndProcessOnce()
    {
        var consent = ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
        {
            ["allow-launch"] = JsonSerializer.SerializeToElement(true),
        });

        consent.Should().NotBeNull();
        consent!.TryConsumeLaunch().Should().BeTrue();
        consent.TryConsumeLaunch().Should().BeFalse();
        consent.TryConsumeProcessSession().Should().BeTrue();
        consent.TryConsumeProcessSession().Should().BeFalse();
    }

    [Fact]
    public void Derive_PresentProcessOptionAllowsProcessEffects()
    {
        var consent = ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
        {
            ["process"] = "run",
        });

        consent.Should().NotBeNull();
        consent!.TryConsumeProcessSession().Should().BeTrue();
        consent.TryConsumeProcessSession().Should().BeFalse();
    }

    [Fact]
    public void Derive_ReturnsNullWithoutProcessEffectOrAbsoluteSelectedPath()
    {
        ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>())
            .Should().BeNull();
        ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
            {
                ["source"] = "relative/directory",
            })
            .Should().BeNull();
        ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
            {
                ["source"] = "/tmp/selected\u0001directory",
            })
            .Should().BeNull();
        ReleaseCapabilityTestSupport.Derive(new Dictionary<string, object?>
            {
                ["source"] = null,
                ["allow-launch"] = null,
            })
            .Should().BeNull();
    }

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ImportStageDirectory_ExactConsentedSourceCopiesIntoWritableRoot()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var source = temp.Dir("selected");
        temp.WriteFile("selected/alpha.txt", "hello");
        temp.WriteFile("selected/nested/beta.bin", "xyz");
        var writableRoot = temp.Dir("module-writable");
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(source);
        var bridge = CreateBridge(resolvedWritableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });

        var outcome = await CallImportAsync(bridge, source, writableRoot, consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReply(outcome).Value!.Value;
        var stagedPath = value.GetProperty("path").GetString()!;
        stagedPath.Should().NotBe(writableRoot);
        Path.GetFullPath(stagedPath).Should().StartWith(
            writableRoot + Path.DirectorySeparatorChar);
        Directory.Exists(stagedPath).Should().BeTrue();
        Directory.EnumerateDirectories(writableRoot, ".import-stage-*").Should().ContainSingle();
        File.ReadAllText(Path.Combine(stagedPath, "alpha.txt")).Should().Be("hello");
        File.ReadAllText(Path.Combine(stagedPath, "nested", "beta.bin")).Should().Be("xyz");
        value.GetProperty("files").GetInt32().Should().Be(2);
        value.GetProperty("bytes").GetInt64().Should().Be(8);

        // Staging copies the tree; the selected source stays untouched.
        File.ReadAllText(Path.Combine(source, "alpha.txt")).Should().Be("hello");
        File.ReadAllText(Path.Combine(source, "nested", "beta.bin")).Should().Be("xyz");
    }

    [Fact]
    public async Task ImportStageDirectory_WithoutConsentOrReadGrantIsDenied()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var source = temp.Dir("unconsented");
        temp.WriteFile("unconsented/file.txt", "data");
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(resolvedWritableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });

        var noConsent = await CallImportAsync(bridge, source, writableRoot, consent: null);

        noConsent.Succeeded.Should().BeFalse();
        noConsent.Code.Should().Be("host.grant-denied");
        Directory.EnumerateDirectories(writableRoot, ".import-stage-*").Should().BeEmpty();

        var other = temp.Dir("other-selected");
        var wrongConsent = ReleaseCapabilityTestSupport.ConsentForDirectory(other);
        var wrongPath = await CallImportAsync(
            bridge,
            source,
            writableRoot,
            wrongConsent);

        wrongPath.Succeeded.Should().BeFalse();
        wrongPath.Code.Should().Be("host.grant-denied");
        Directory.EnumerateDirectories(writableRoot, ".import-stage-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ImportStageDirectory_SourceUnderGrantedReadRootSucceedsWithoutConsent()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var readRoot = temp.Dir("read-root");
        var source = temp.Dir("read-root", "selected");
        temp.WriteFile("read-root/selected/file.txt", "12345");
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(
            grantsJson: """
                {"schemaVersion":1,"roots":[{"name":"runtime","role":"runtime","access":"read"}]}
                """,
            resolvedRoots: new Dictionary<string, string>
            {
                ["runtime"] = readRoot,
            },
            resolvedWritableRoots: new Dictionary<string, string>
            {
                ["writes"] = writableRoot,
            });

        var outcome = await CallImportAsync(bridge, source, writableRoot, consent: null);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReply(outcome).Value!.Value;
        value.GetProperty("files").GetInt32().Should().Be(1);
        value.GetProperty("bytes").GetInt64().Should().Be(5);
        File.ReadAllText(Path.Combine(value.GetProperty("path").GetString()!, "file.txt"))
            .Should().Be("12345");
    }

    [Fact]
    public async Task ImportStageDirectory_DestinationOutsideWritableRootsIsDenied()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var source = temp.Dir("selected");
        temp.WriteFile("selected/file.txt", "x");
        var writableRoot = temp.Dir("module-writable");
        var outsideDestination = temp.Dir("outside-destination");
        var bridge = CreateBridge(resolvedWritableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(source);

        var outcome = await CallImportAsync(
            bridge,
            source,
            outsideDestination,
            consent);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        Directory.EnumerateDirectories(outsideDestination).Should().BeEmpty();
    }

    [Fact]
    public async Task ImportStageDirectory_SourceInsideModuleWritableRootIsDenied()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var writableA = temp.Dir("writable-a");
        var source = temp.Dir("writable-a", "state");
        temp.WriteFile("writable-a/state/file.txt", "x");
        var writableB = temp.Dir("writable-b");
        var bridge = CreateBridge(resolvedWritableRoots: new Dictionary<string, string>
        {
            ["a"] = writableA,
            ["b"] = writableB,
        });
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(source);

        var outcome = await CallImportAsync(bridge, source, writableB, consent);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        Directory.EnumerateDirectories(writableB, ".import-stage-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ImportStageDirectory_ContainedSourceAndDestinationAreDenied()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var source = temp.Dir("selected");
        temp.WriteFile("selected/file.txt", "x");
        var nestedDestination = temp.Dir("selected", "nested-destination");
        var bridge = CreateBridge(resolvedWritableRoots: new Dictionary<string, string>
        {
            ["writes"] = nestedDestination,
        });
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(source);

        var outcome = await CallImportAsync(
            bridge,
            source,
            nestedDestination,
            consent);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        Directory.EnumerateDirectories(nestedDestination, ".import-stage-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ImportStageDirectory_SourceSymlinkIsDenied()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new ReleaseCapabilityTempRoot();
        var real = temp.Dir("real");
        temp.WriteFile("real/file.txt", "x");
        var link = temp.PathOf("linked-source");
        Directory.CreateSymbolicLink(link, real);
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(resolvedWritableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(link);

        var outcome = await CallImportAsync(bridge, link, writableRoot, consent);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.invalid-request");
        Directory.EnumerateDirectories(writableRoot, ".import-stage-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ImportStageDirectory_NestedSymlinkFailsAndCleansStagingTree()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new ReleaseCapabilityTempRoot();
        var source = temp.Dir("selected");
        temp.WriteFile("selected/real.txt", "copied");
        temp.WriteFile("outside/target.txt", "target");
        File.CreateSymbolicLink(
            Path.Combine(source, "link.txt"),
            temp.PathOf("outside", "target.txt"));
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(resolvedWritableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(source);

        var outcome = await CallImportAsync(bridge, source, writableRoot, consent);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        Directory.EnumerateDirectories(writableRoot, ".import-stage-*").Should().BeEmpty();
        Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();
    }

    [Fact]
    public async Task JavaInspectHome_ExactConsentUsesReleaseFastPathAndReportsCompatibility()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var home = temp.Dir("selected-java");
        temp.WriteFile("selected-java/bin/java", "fake");
        temp.WriteFile("selected-java/release", "JAVA_VERSION=\"25.0.1\"\n");
        var probe = new FakeJavaProbe();
        var services = new ModuleServices();
        services.Provide<IJavaRuntimeProbe>(probe);
        var bridge = CreateBridge(services);
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(home);

        var outcome = await CallJavaHomeAsync(bridge, home, minimumMajor: 25, consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReply(outcome).Value!.Value;
        value.GetProperty("executable").GetString().Should().Be(JavaHomes.Executable(home));
        value.GetProperty("exists").GetBoolean().Should().BeTrue();
        value.GetProperty("compatible").GetBoolean().Should().BeTrue();
        value.GetProperty("major").GetInt32().Should().Be(25);
        value.GetProperty("detail").GetString().Should().Be("Java 25");
        probe.CallCount.Should().Be(0, "the release file is read host-side first");
    }

    [Fact]
    public async Task JavaInspectHome_IncompatibleReleaseReportsExistsButNotCompatible()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var home = temp.Dir("selected-java");
        temp.WriteFile("selected-java/bin/java", "fake");
        temp.WriteFile("selected-java/release", "JAVA_VERSION=\"17.0.1\"\n");
        var probe = new FakeJavaProbe();
        var services = new ModuleServices();
        services.Provide<IJavaRuntimeProbe>(probe);
        var bridge = CreateBridge(services);
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(home);

        var outcome = await CallJavaHomeAsync(bridge, home, minimumMajor: 25, consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReply(outcome).Value!.Value;
        value.GetProperty("exists").GetBoolean().Should().BeTrue();
        value.GetProperty("compatible").GetBoolean().Should().BeFalse();
        value.GetProperty("major").GetInt32().Should().Be(17);
        probe.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task JavaInspectHome_ModuleWritableRootIsDeniedEvenWithConsent()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var writableRoot = temp.Dir("module-writable");
        var home = temp.Dir("module-writable", "jre");
        temp.WriteFile("module-writable/jre/bin/java", "fake");
        temp.WriteFile("module-writable/jre/release", "JAVA_VERSION=\"25.0.1\"\n");
        var probe = new FakeJavaProbe();
        var services = new ModuleServices();
        services.Provide<IJavaRuntimeProbe>(probe);
        var bridge = CreateBridge(
            services,
            resolvedWritableRoots: new Dictionary<string, string>
            {
                ["writes"] = writableRoot,
            });
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(home);

        var outcome = await CallJavaHomeAsync(bridge, home, minimumMajor: 17, consent);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        probe.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task JavaInspectHome_OutsideGrantsWithoutConsentIsDenied()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var home = temp.Dir("unconsented-java");
        temp.WriteFile("unconsented-java/bin/java", "fake");
        temp.WriteFile("unconsented-java/release", "JAVA_VERSION=\"25.0.1\"\n");
        var probe = new FakeJavaProbe();
        var services = new ModuleServices();
        services.Provide<IJavaRuntimeProbe>(probe);
        var bridge = CreateBridge(services);

        var outcome = await CallJavaHomeAsync(bridge, home, minimumMajor: 17, consent: null);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        probe.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task JavaInspectHome_GrantedReadRootAllowsWithoutConsent()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var readRoot = temp.Dir("read-root");
        var home = temp.Dir("read-root", "jre");
        temp.WriteFile("read-root/jre/bin/java", "fake");
        temp.WriteFile("read-root/jre/release", "JAVA_VERSION=\"25.0.1\"\n");
        var probe = new FakeJavaProbe();
        var services = new ModuleServices();
        services.Provide<IJavaRuntimeProbe>(probe);
        var bridge = CreateBridge(
            services,
            grantsJson: """
                {"schemaVersion":1,"roots":[{"name":"runtime","role":"runtime","access":"read"}]}
                """,
            resolvedRoots: new Dictionary<string, string>
            {
                ["runtime"] = readRoot,
            });

        var outcome = await CallJavaHomeAsync(bridge, home, minimumMajor: 25, consent: null);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReply(outcome).Value!.Value;
        value.GetProperty("exists").GetBoolean().Should().BeTrue();
        value.GetProperty("compatible").GetBoolean().Should().BeTrue();
        value.GetProperty("major").GetInt32().Should().Be(25);
        probe.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task JavaInspectHome_SymlinkedExecutableIsNotAccepted()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new ReleaseCapabilityTempRoot();
        var home = temp.Dir("selected-java");
        temp.WriteFile("selected-java/bin/placeholder", string.Empty);
        var realJava = temp.WriteFile("real-java", "fake");
        temp.WriteFile("selected-java/release", "JAVA_VERSION=\"25.0.1\"\n");
        File.CreateSymbolicLink(Path.Combine(home, "bin", JavaHomes.ExecutableName), realJava);
        var probe = new FakeJavaProbe();
        var services = new ModuleServices();
        services.Provide<IJavaRuntimeProbe>(probe);
        var bridge = CreateBridge(services);
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(home);

        var outcome = await CallJavaHomeAsync(bridge, home, minimumMajor: 17, consent);

        if (outcome.Succeeded)
        {
            var value = ParseReply(outcome).Value!.Value;
            value.GetProperty("exists").GetBoolean().Should().BeFalse();
            value.GetProperty("compatible").GetBoolean().Should().BeFalse();
            value.GetProperty("major").ValueKind.Should().Be(JsonValueKind.Null);
        }
        else
        {
            outcome.Code.Should().BeOneOf("host.grant-denied", "host.invalid-request");
        }

        probe.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task JavaInspectHome_WithoutReleaseFallsBackToProbe()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var home = temp.Dir("selected-java");
        temp.WriteFile("selected-java/bin/java", "fake");
        var probe = new FakeJavaProbe
        {
            Reply = new JavaRuntimeInfo(
                "placeholder",
                Exists: true,
                Compatible: true,
                Major: 25,
                Detail: "Probed Java 25"),
        };
        var services = new ModuleServices();
        services.Provide<IJavaRuntimeProbe>(probe);
        var bridge = CreateBridge(services);
        var consent = ReleaseCapabilityTestSupport.ConsentForDirectory(home);

        var outcome = await CallJavaHomeAsync(bridge, home, minimumMajor: 21, consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReply(outcome).Value!.Value;
        value.GetProperty("executable").GetString().Should().Be(JavaHomes.Executable(home));
        value.GetProperty("exists").GetBoolean().Should().BeTrue();
        value.GetProperty("compatible").GetBoolean().Should().BeTrue();
        value.GetProperty("major").GetInt32().Should().Be(25);
        value.GetProperty("detail").GetString().Should().Be("Probed Java 25");
        probe.CallCount.Should().Be(1);
        probe.LastExecutable.Should().Be(JavaHomes.Executable(home));
        probe.LastMinimumMajor.Should().Be(21);
    }

    [Fact]
    public void EnsureGrantedReadablePath_AcceptsResolvedStateAndCacheRoots()
    {
        using var temp = new ReleaseCapabilityTempRoot();
        var state = temp.Dir("state");
        var cache = temp.Dir("cache");
        var stateFile = temp.WriteFile("state/result.bin", "x");
        var cacheDirectory = temp.Dir("cache", "captures");
        var outside = temp.WriteFile("outside/file.txt", "x");
        var session = CreateSession(temp, state, cache);

        session.EnsureGrantedReadablePath(stateFile, directory: false, "diagnostic source");
        session.EnsureGrantedReadablePath(cacheDirectory, directory: true, "capture root");

        FluentActions.Invoking(
                () => session.EnsureGrantedReadablePath(outside, directory: false, "diagnostic source"))
            .Should().Throw<GuestModuleFailure>()
            .Which.Code.Should().Be("guest.invalid-result");
        FluentActions.Invoking(
                () => session.EnsureGrantedReadablePath(stateFile, directory: true, "capture root"))
            .Should().Throw<GuestModuleFailure>()
            .Which.Code.Should().Be("guest.invalid-result");
    }

    [Fact]
    public void EnsureGrantedReadablePath_RejectsSymlinkUnderStateRoot()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new ReleaseCapabilityTempRoot();
        var state = temp.Dir("state");
        var cache = temp.Dir("cache");
        var outside = temp.WriteFile("outside/file.txt", "x");
        var link = Path.Combine(state, "link.txt");
        File.CreateSymbolicLink(link, outside);
        var session = CreateSession(temp, state, cache);

        FluentActions.Invoking(
                () => session.EnsureGrantedReadablePath(link, directory: false, "diagnostic source"))
            .Should().Throw<GuestModuleFailure>()
            .Which.Code.Should().Be("guest.invalid-result");
    }

    private static GuestHostServiceBridge CreateBridge(
        ModuleServices? services = null,
        string grantsJson = """{"schemaVersion":1}""",
        IReadOnlyDictionary<string, string>? resolvedRoots = null,
        IReadOnlyDictionary<string, string>? resolvedWritableRoots = null)
    {
        ModuleSandboxGrants.TryParse(grantsJson, out var grants, out var error)
            .Should().BeTrue(error);
        return new GuestHostServiceBridge(
            services ?? new ModuleServices(),
            grants!,
            resolvedRoots ?? new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false,
            resolvedWritableRoots: resolvedWritableRoots);
    }

    private static Task<SandboxHostCallOutcome> CallImportAsync(
        GuestHostServiceBridge bridge,
        string sourcePath,
        string destinationRoot,
        GuestDispatchConsent? consent)
    {
        var arguments = JsonSerializer.Serialize(
            new { sourcePath, destinationRoot },
            WebJson);
        return bridge.HandleAsync(
            new SandboxHostCallRequest("import.stage-directory", null, arguments),
            CancellationToken.None,
            consent);
    }

    private static Task<SandboxHostCallOutcome> CallJavaHomeAsync(
        GuestHostServiceBridge bridge,
        string home,
        int minimumMajor,
        GuestDispatchConsent? consent)
    {
        var arguments = JsonSerializer.Serialize(
            new { home, minimumMajor },
            WebJson);
        return bridge.HandleAsync(
            new SandboxHostCallRequest("java.inspect-home", null, arguments),
            CancellationToken.None,
            consent);
    }

    private static GuestHostCallReply ParseReply(SandboxHostCallOutcome outcome)
    {
        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Should().NotBeNull();
        return reply;
    }

    private static GuestModuleSession CreateSession(
        ReleaseCapabilityTempRoot temp,
        string stateRoot,
        string cacheRoot)
    {
        var manifest = new ModuleManifest
        {
            Id = "fixture",
            Assembly = "Re.Sandbox.Guest.Fixture.dll",
            Entry = "Re.Sandbox.Guest.Fixture.FixtureModule",
            Version = "1.0.0",
            SchemaVersion = ModuleManifest.CurrentSchemaVersion,
        };
        var bootstrap = new GuestBootstrapConfig
        {
            ModuleId = manifest.Id,
            ModulePath = AppContext.BaseDirectory,
            Assembly = manifest.Assembly,
            Entry = manifest.Entry,
            StateRoot = stateRoot,
            CacheRoot = cacheRoot,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal),
                DeclaredSettings = [],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = OperatingSystem.IsWindows(),
                IsLinux = OperatingSystem.IsLinux(),
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal),
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "fixture",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = temp.Root,
                DataHome = temp.Dir("data"),
                ConfigHome = temp.Dir("config"),
                CacheHome = cacheRoot,
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = "rl",
                BaseDirectory = AppContext.BaseDirectory,
                ProductData = temp.Root,
                ActiveRoot = null,
                DaemonSocket = "/tmp/rook.sock",
                IsDaemon = false,
            },
        };
        var grants = ModuleSandboxGrants.Empty;
        var launch = new SandboxGuestModule(
            manifest.Id,
            AppContext.BaseDirectory,
            manifest.Assembly,
            manifest.Entry,
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["state"] = stateRoot,
                ["cache"] = cacheRoot,
            },
            ImmutableArray<string>.Empty);
        var bridge = new GuestHostServiceBridge(
            new ModuleServices(),
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        return new GuestModuleSession(
            manifest,
            bootstrap,
            launch,
            new UnusedDispatcher(),
            "Signed",
            bridge);
    }

    private sealed class FakeJavaProbe : IJavaRuntimeProbe
    {
        public int CallCount { get; private set; }

        public string? LastExecutable { get; private set; }

        public int LastMinimumMajor { get; private set; }

        public JavaRuntimeInfo Reply { get; init; } =
            new("placeholder", Exists: false, Compatible: false, Major: null, Detail: null);

        public Task<JavaRuntimeInfo> InspectAsync(
            string executable,
            int minimumMajor,
            CancellationToken ct = default)
        {
            CallCount++;
            LastExecutable = executable;
            LastMinimumMajor = minimumMajor;
            return Task.FromResult(Reply with { Executable = executable });
        }
    }

    private sealed class UnusedDispatcher : ISandboxModuleDispatcher
    {
        public Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct) =>
            throw new InvalidOperationException("The test session must not dispatch guest work.");
    }
}
