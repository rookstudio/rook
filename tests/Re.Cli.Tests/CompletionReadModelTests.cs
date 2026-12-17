using Re.LauncherHost;
using FluentAssertions;
using Re.Cli.App;
using Re.Modules;
using Re.Platform.Local;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class CompletionReadModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rook-completion-").FullName;

    public void Dispose()
    {
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void ProfileResolutionHonoursExplicitPortableAndXdgRoots()
    {
        var explicitPath = Path.Combine(_root, "explicit.json");
        CompletionProfilePaths.FromEnvironment(
                name => name switch
                {
                    CompletionProfilePaths.ExplicitVariable => explicitPath,
                    _ => null,
                },
                _root)
            .Should().Be(Path.GetFullPath(explicitPath));

        var portable = Path.Combine(_root, "portable");
        CompletionProfilePaths.FromEnvironment(
                name => name switch
                {
                    ProductPaths.PortableRootVariable => portable,
                    _ => null,
                },
                _root)
            .Should().Be(Path.Combine(portable, "cache", "rook", "completion.json"));

        var profile = Path.Combine(_root, "profile");
        CompletionProfilePaths.FromEnvironment(
                name => name switch
                {
                    ProductPaths.ProfileRootVariable => profile,
                    ProductPaths.PortableRootVariable => portable,
                    _ => null,
                },
                _root)
            .Should().Be(Path.Combine(profile, "cache", "rook", "completion.json"));

        var cacheHome = Path.Combine(_root, "cache-home");
        CompletionProfilePaths.FromEnvironment(
                name => name switch
                {
                    "XDG_CACHE_HOME" => cacheHome,
                    "HOME" => Path.Combine(_root, "home"),
                    _ => null,
                },
                _root,
                windows: false)
            .Should().Be(Path.Combine(cacheHome, "rook", "completion.json"));

        // A relative XDG root is ignored exactly as ProductPaths ignores it.
        CompletionProfilePaths.FromEnvironment(
                name => name switch
                {
                    "XDG_CACHE_HOME" => "relative/cache",
                    "HOME" => Path.Combine(_root, "home"),
                    _ => null,
                },
                _root,
                windows: false)
            .Should().Be(Path.Combine(_root, "home", ".cache", "rook", "completion.json"));

        // The live CLI writes under ProductPaths.Cache, which is LocalApplicationData\rook\cache
        // on Windows. The AOT frontend must resolve that same file, not LocalApplicationData\rook.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            CompletionProfilePaths.FromEnvironment(_ => null, _root, windows: true)
                .Should().Be(Path.Combine(local, "rook", "cache", "completion.json"));
        }
    }

    [Fact]
    public void ProfileResolutionFallsBackToThePortableMarker()
    {
        File.WriteAllText(Path.Combine(_root, "rook.portable"), string.Empty);

        CompletionProfilePaths.FromEnvironment(
                _ => null,
                _root)
            .Should().Be(Path.Combine(_root, "cache", "rook", "completion.json"));
    }

    [Fact]
    public async Task RevisionInvalidatesAFreshSnapshotAndRefreshRepublishesIt()
    {
        var paths = Paths();
        var cache = new CompletionReadModel(paths, ModuleRoot(), BundledRoot(), ModuleTrustPolicy.Permissive, Revocation());
        var app = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
        {
            Name = "rl",
            StandardOutput = TextWriter.Null,
            StandardError = TextWriter.Null,
            HandleConsoleCancellation = false,
        }).AddCompletion();
        cache.Attach(app);

        (await cache.RefreshAsync()).Should().BeTrue();
        cache.Inspect().Fresh.Should().BeTrue();

        ProductCatalogRevision.Bump(paths).Should().BeTrue();
        cache.Inspect().Fresh.Should().BeFalse("the revision marker is a declared snapshot input");

        (await cache.RefreshIfStaleAsync()).Should().BeTrue();
        cache.Inspect().Fresh.Should().BeTrue();
    }

    [Fact]
    public async Task AFreshSnapshotIsNotRewritten()
    {
        var paths = Paths();
        var cache = new CompletionReadModel(paths, ModuleRoot(), BundledRoot(), ModuleTrustPolicy.Permissive, Revocation());
        var app = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
        {
            Name = "rl",
            StandardOutput = TextWriter.Null,
            StandardError = TextWriter.Null,
            HandleConsoleCancellation = false,
        }).AddCompletion();
        cache.Attach(app);

        (await cache.RefreshAsync()).Should().BeTrue();
        var stamp = File.GetLastWriteTimeUtc(cache.SnapshotPath);
        await Task.Delay(20);

        (await cache.RefreshIfStaleAsync()).Should().BeFalse();
        File.GetLastWriteTimeUtc(cache.SnapshotPath).Should().Be(stamp);
    }

    [Fact]
    public void CompletionCompletionDetectionHonorsBootstrapOptions()
    {
        CompletionReadModel.IsCompletionComplete(["--profile", "dev", "completion", "complete", "--", "rl "])
            .Should().BeTrue();
        CompletionReadModel.IsCompletionComplete(["--root=/tmp/rook", "--json", "completion", "complete"])
            .Should().BeTrue();
        CompletionReadModel.IsCompletionComplete(["completion", "bash"]).Should().BeFalse();
        CompletionReadModel.IsCompletionComplete(["--", "completion", "complete"]).Should().BeFalse();
    }

    [Fact]
    public void InputsDeclareTheRevisionAndDirectModuleEntries()
    {
        var paths = Paths();
        var moduleRoot = ModuleRoot();
        var module = Directory.CreateDirectory(Path.Combine(moduleRoot, "game")).FullName;
        var cache = new CompletionReadModel(paths, moduleRoot, BundledRoot(), ModuleTrustPolicy.Permissive, Revocation());

        var inputs = cache.Inputs();

        inputs.Files.Should().Contain(cache.RevisionPath);
        inputs.Directories.Select(directory => directory.Path).Should().Contain(module);
    }

    [Fact]
    public void InputsUseThePublishedCatalogGenerationInsteadOfModuleDirectories()
    {
        var paths = Paths();
        var moduleRoot = ModuleRoot();
        Directory.CreateDirectory(Path.Combine(moduleRoot, "game"));
        var bundledRoot = BundledRoot();
        var cache = new CompletionReadModel(
            paths, moduleRoot, bundledRoot, ModuleTrustPolicy.Permissive, Revocation());
        var descriptor = ModuleDescriptor.FromManifest(new ModuleManifest
        {
            Id = "game",
            Version = "1.0.0",
            Assembly = "Game.dll",
            Entry = "Game.Entry",
            MinHostApi = 4,
        });
        var store = ModuleCatalogStore.ForPaths(paths);
        store.PublishIfChanged([descriptor]);

        var inputs = cache.Inputs();

        inputs.Files.Should().Contain(store.CurrentPath);
        inputs.Files.Should().Contain(cache.RevisionPath);
        inputs.Directories.Should().BeEmpty(
            "module, bundled and config directory metadata is omitted for a catalog generation");
        inputs.EnvironmentVariables.Should().Contain(ProductPaths.PortableRootVariable);
    }

    [Fact]
    public void MissingCacheIsReportedWithoutCreatingIt()
    {
        var paths = Paths();
        var cache = new CompletionReadModel(paths, ModuleRoot(), BundledRoot(), ModuleTrustPolicy.Permissive, Revocation());

        var status = cache.Inspect();

        status.Exists.Should().BeFalse();
        status.Fresh.Should().BeFalse();
        status.State.Should().Be("missing");
        File.Exists(cache.SnapshotPath).Should().BeFalse();
    }

    private ProductPaths Paths() => new(
        Path.Combine(_root, "data"),
        Path.Combine(_root, "config"),
        Path.Combine(_root, "cache"),
        Path.Combine(_root, "run"));

    private string ModuleRoot() => Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;

    private string BundledRoot() => Directory.CreateDirectory(Path.Combine(_root, "bundled")).FullName;

    private string Revocation() => Path.Combine(_root, "cache", "revocations.json");
}
