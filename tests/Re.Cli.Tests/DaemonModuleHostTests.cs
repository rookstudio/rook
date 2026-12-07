using System.Runtime.CompilerServices;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Cli.App;
using Re.Host;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Product.Sharing;
using Re.Sample.ExternalModule;

namespace Re.Cli.Tests;

/// <summary>The daemon's module generation owns both an assembly context and the plugin host that
/// activates its plugins. A swap must release both, or the old host keeps the module objects alive
/// even after the ALC was marked unloadable.</summary>
public sealed class DaemonModuleHostTests
{
    [Fact]
    public async Task Reload_deactivates_the_previous_host_and_releases_its_assembly()
    {
        var root = NewModuleRoot();
        try
        {
            WeakReference hostReference = null!;
            await using var generation = await NewHostAsync(
                root, reference => hostReference = reference);
            var first = generation.Modules;
            var (moduleReference, assemblyReference) = WeakReferences(first);

            var next = await generation.ReloadAsync();

            generation.Modules.Should().BeSameAs(next.Modules);
            first.IsLoaded.Should().BeFalse();
            first.Modules.Should().BeEmpty();
            next.Modules.IsLoaded.Should().BeTrue();
            next.Modules.Modules.Should().ContainSingle();
            next.Host.InstalledPlugins.Should().Contain(plugin =>
                plugin.Id.Value == "re.sample.external");
            next.Modules.DaemonHandlers.Should().ContainKey("external.sample");

            ForceCollection(hostReference, moduleReference, assemblyReference);
            hostReference.IsAlive.Should().BeFalse("the previous host must not root the generation");
            moduleReference.IsAlive.Should().BeFalse();
            assemblyReference.IsAlive.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                DeleteDirectory(Path.GetDirectoryName(root)!);
        }
    }

    private static async Task<DaemonModuleHost> NewHostAsync(
        string root, Action<WeakReference> captureHost)
    {
        var initial = await LoadAsync(root);
        captureHost(new WeakReference(initial.Host));
        return new DaemonModuleHost(initial, () => LoadAsync(root));
    }

    private static async Task<DaemonModuleHost.Generation> LoadAsync(string root)
    {
        var host = SurfaceFixture.NewHost();
        var services = new ModuleServices();
        services.Provide(new AccountProviderRegistry());
        services.Provide(new ShareGameRegistry());
        services.Provide(new PartyInviteRegistry());
        services.Provide<IStore>(host.Store);
        var loaded = LauncherModuleLoader.Load(root, services);
        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        foreach (var (id, plugin) in loaded.Plugins)
            host.AddPlugin(id, plugin, loaded.TrustLevelOf(id));
        await host.BuildAsync();
        return new DaemonModuleHost.Generation(loaded, host, services);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Module, WeakReference Assembly) WeakReferences(
        LauncherModuleSet set)
    {
        var module = set.Modules.Should().ContainSingle().Subject.Module;
        return (new WeakReference(module), new WeakReference(module.GetType().Assembly));
    }

    private static string NewModuleRoot()
    {
        var basePath = Path.Combine(
            Path.GetTempPath(),
            "re-cli-generation-tests",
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
              "schemaVersion": 1,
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

    private static void DeleteDirectory(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception exception) when (attempt < 19
                && exception is IOException or UnauthorizedAccessException)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(25);
            }
        }
    }
}
