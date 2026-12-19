using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using FluentAssertions;
using Re.Contracts.Commands;
using Re.Modules;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>A module generation owns exactly one collectible load context. Unloading it must clear
/// every module-owned reference the set holds, release the assembly for replacement, and let the
/// next generation load a fresh copy with the same identity.</summary>
public sealed class ModuleUnloadTests
{
    [Fact]
    public void Unload_releases_the_generation_and_allows_a_fresh_copy()
    {
        var root = NewModuleRoot();
        try
        {
            var old = LoadAndUnload(root);
            ForceCollection(old.Module, old.Assembly);

            old.Module.IsAlive.Should().BeFalse("the unloaded generation must not retain its module");
            old.Assembly.IsAlive.Should().BeFalse(
                "the unloaded assembly load context must release the module assembly");

            // LoadFromAssemblyPath keeps the file mapped on Windows until the collectible context
            // unloads. Overwriting proves the release without relying on a Unix-only delete; the
            // runtime finishes the unload asynchronously, so wait for the mapping to drop.
            WaitForWritable(old.AssemblyPath);
            File.WriteAllBytes(old.AssemblyPath, [0x4d, 0x5a]);
            File.Copy(typeof(ExternalModule).Assembly.Location, old.AssemblyPath, overwrite: true);

            var set = LauncherModuleLoader.Load(root, new ModuleServices());
            try
            {
                set.Errors.Should().BeEmpty(string.Join("; ", set.Errors));
                var reloaded = set.Modules.Should().ContainSingle().Subject.Module;
                reloaded.GetType().Assembly.GetName().Name.Should().Be("Re.Sample.ExternalModule");
            }
            finally
            {
                set.Dispose();
            }
        }
        finally
        {
            if (Directory.Exists(root))
                DeleteDirectory(Path.GetDirectoryName(root)!);
        }
    }

    [Fact]
    public void Unload_is_idempotent_and_clears_the_generation_lists()
    {
        var root = NewModuleRoot();
        try
        {
            var set = LauncherModuleLoader.Load(root, new ModuleServices());
            set.IsLoaded.Should().BeTrue();

            set.Unload().Should().BeTrue();
            set.Unload().Should().BeFalse();
            set.IsLoaded.Should().BeFalse();
            set.Modules.Should().BeEmpty();
            set.Plugins.Should().BeEmpty();
            set.DaemonHandlers.Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(root))
                DeleteDirectory(Path.GetDirectoryName(root)!);
        }
    }

    [Fact]
    public void Unload_removes_dynamic_sources_from_the_host_registry()
    {
        var registry = new DynamicCommandSourceRegistry();
        var source = new EmptyDynamicSource("dyn.unload");
        registry.Add(source);

        var set = new LauncherModuleSet();
        set.AttachContext(new AssemblyLoadContext("unload-test", isCollectible: true));
        set.AttachDynamicSourceRegistry(registry);
        registry.Add(source);
        set.GrantDynamicSources("unload-test", [source]);
        registry.Sources.Should().ContainSingle();
        set.AdmittedDynamicSources.Should().ContainSingle();

        set.Unload().Should().BeTrue();

        registry.Sources.Should().BeEmpty(
            "a module generation must not leave its commands reachable after unload");
        set.AdmittedDynamicSources.Should().BeEmpty();
    }

    private sealed class EmptyDynamicSource(string id) : IDynamicCommandSource
    {
        public string Id => id;

        public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
            CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<CommandDeclaration>>([]);

        public ValueTask<object?> ExecuteAsync(
            DynamicCommandInvocation invocation, CancellationToken ct = default) =>
            ValueTask.FromResult<object?>(null);

        public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
            DynamicCompletionRequest request, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>([]);
    }

    private static (WeakReference Module, WeakReference Assembly, string AssemblyPath) LoadAndUnload(
        string root)
    {
        using var set = LauncherModuleLoader.Load(root, new ModuleServices());
        set.Errors.Should().BeEmpty(string.Join("; ", set.Errors));
        var loaded = set.Modules.Should().ContainSingle().Subject;
        var module = loaded.Module;
        var assembly = module.GetType().Assembly;
        var path = Path.Combine(root, "external-sample", "Re.Sample.ExternalModule.dll");
        set.Unload().Should().BeTrue();
        return (new WeakReference(module), new WeakReference(assembly), path);
    }

    private static string NewModuleRoot()
    {
        var basePath = Path.Combine(
            Path.GetTempPath(),
            "re-sdk-unload-tests",
            Guid.NewGuid().ToString("n"));
        var root = Path.Combine(basePath, "modules");
        var moduleDirectory = Path.Combine(root, "external-sample");
        Directory.CreateDirectory(moduleDirectory);
        var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(moduleDirectory, Path.GetFileName(file)));
        File.WriteAllText(
            Path.Combine(moduleDirectory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "external-sample",
              "assembly": "Re.Sample.ExternalModule.dll",
              "entry": "Re.Sample.ExternalModule.ExternalModule"
            }
            """);
        return root;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ForceCollection(params WeakReference[] references)
    {
        for (var attempt = 0; attempt < 20 && references.Any(reference => reference.IsAlive); attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>Waits until the runtime has released the loaded image so the file accepts a write.
    /// A collectible context unloads cooperatively: the assembly and module objects can be dead
    /// while the loader's section is still mapped.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WaitForWritable(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var probe = new FileStream(
                    path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                return;
            }
            catch (Exception exception) when (attempt < 100
                && exception is IOException or UnauthorizedAccessException)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(25);
            }
        }
    }

    private static void DeleteDirectory(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestDirectory.Delete(path);
                return;
            }
            catch (Exception exception) when (attempt < 19
                && exception is IOException or UnauthorizedAccessException)
            {
                // Windows releases a collectible assembly mapping after a finalizer and GC pass.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(25);
            }
        }
    }
}
