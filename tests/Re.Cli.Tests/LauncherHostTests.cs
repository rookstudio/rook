using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Application.Operations;
using Re.Cli.App;
using Re.Kernel;
using Re.LauncherHost;
using Launcher = Re.LauncherHost.LauncherHost;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Cli.Tests;

/// <summary>Guards for Slice S1: the single host composition root, the thin entrypoint and the
/// passive router that must serve read models without composing the active runtime.</summary>
public sealed class LauncherHostTests
{
    [Fact]
    public async Task PassiveEntrypointServesReadModelsWithoutComposingTheHost()
    {
        var root = Directory.CreateTempSubdirectory("rook-launcher-host-passive-").FullName;
        try
        {
            var composed = false;
            var options = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = _ => composed = true,
                BundleRoot = Path.Combine(root, "missing-bundle"),
                Clock = () => new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero),
            };

            var status = await RunAsync(
                ["--profile", root, "--no-color", "--json", "status"], options);
            status.Exit.Should().Be(0, status.Error);
            status.Error.Should().BeEmpty();
            using (var document = JsonDocument.Parse(status.Output))
            {
                var data = document.RootElement.GetProperty("data");
                data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
                data.GetProperty("payloadType").GetString().Should().Be("LauncherGameList");
            }

            var schema = await RunAsync(
                ["--profile", root, "--no-color", "module", "schema"], options);
            schema.Exit.Should().Be(0, schema.Error);
            schema.Output.Should().Contain("$schema");

            var help = await RunAsync(["--profile", root, "--no-color", "--help"], options);
            help.Exit.Should().Be(0, help.Error);
            help.Output.Should().Contain("Usage");

            composed.Should().BeFalse("passive reads must not compose platform plugins or the host");
            Directory.EnumerateFileSystemEntries(root).Should().BeEmpty(
                "passive reads must not create product, catalog or cache state");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task PassiveModuleRoutesKeepUsageErrorsOnThePassivePath()
    {
        var root = Directory.CreateTempSubdirectory("rook-launcher-host-usage-").FullName;
        try
        {
            var options = new LauncherHostOptions
            {
                BundleRoot = Path.Combine(root, "missing-bundle"),
                Clock = () => new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero),
            };
            foreach (var args in new[]
            {
                new[] { "--profile", root, "--no-color", "module", "show" },
                new[] { "--profile", root, "--no-color", "module", "show", "one", "extra" },
                new[] { "--profile", root, "--no-color", "module", "audit", "extra" },
            })
            {
                var result = await RunAsync(args, options);
                result.Exit.Should().Be(2, string.Join(' ', args));
                result.Error.Should().NotContain("Unhandled exception");
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ActiveEntrypointComposesOnceAndPublishesOneCatalogBoundSurface()
    {
        var root = Directory.CreateTempSubdirectory("rook-launcher-host-active-").FullName;
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        try
        {
            var paths = ProductPaths.FromProfileRoot(root);
            Directory.CreateDirectory(paths.UserModules);
            Environment.SetEnvironmentVariable("RL_MODULES", null);
            var kinds = new List<CompositionKind>();
            var options = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = composition =>
                {
                    kinds.Add(composition.Kind);
                    PlatformComposition.Register(composition);
                },
            };

            var result = await RunAsync(
                ["--profile", root, "--no-color", "plugin", "list"], options);
            result.Exit.Should().Be(0, result.Error);
            kinds.Should().Equal(CompositionKind.ActiveCli);

            var snapshotPath = Path.Combine(
                paths.Data, "catalog", "v1", "read-models", "command-surface.json");
            File.Exists(snapshotPath).Should().BeTrue(
                "active startup publishes the surface it built for the run");
            using (var document = JsonDocument.Parse(File.ReadAllText(snapshotPath)))
            {
                document.RootElement.GetProperty("origin").GetString()
                    .Should().Be(ActiveCompositionCapture.ActiveSurfaceOrigin);
                document.RootElement.GetProperty("commands").GetArrayLength()
                    .Should().BeGreaterThan(0);
            }
            var catalog = new ModuleCatalogStore(Path.Combine(paths.Data, "catalog"));
            catalog.TryReadCurrentGeneration(out var generation).Should().BeTrue();
            File.Exists(Path.Combine(
                paths.Data, "catalog", "v1", "read-models", "module-inventory.json"))
                .Should().BeTrue();

            // The published snapshot answers the next process's help without active composition,
            // and a catalog mutation makes it incompatible so help falls through to the host.
            var passiveOptions = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = _ => throw new InvalidOperationException(
                    "passive help must not compose the host"),
            };
            var passiveHelp = await RunAsync(
                ["--profile", root, "--no-color", "--help"], passiveOptions);
            passiveHelp.Exit.Should().Be(0, passiveHelp.Error);
            passiveHelp.Output.Should().Contain("Usage");

            ProductCatalogRevision.Bump(paths).Should().BeTrue();
            PassiveHost.TryRunHelpAsync(
                    ["--no-color", "--help"],
                    ["--no-color", "--help"],
                    paths,
                    "test-version")
                .GetAwaiter().GetResult()
                .Should().BeNull("a catalog mutation invalidates the stored surface");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task DefaultOptionsFailFastForActiveCompositionButStillServePassiveHelp()
    {
        var root = Directory.CreateTempSubdirectory("rook-launcher-host-default-").FullName;
        try
        {
            var passive = await RunAsync(
                ["--profile", root, "--no-color", "--help"], LauncherHostOptions.Default);
            passive.Exit.Should().Be(0, passive.Error);
            passive.Output.Should().Contain("Usage");
            Directory.EnumerateFileSystemEntries(root).Should().BeEmpty();

            var act = () => RunAsync(
                ["--profile", root, "--no-color", "plugin", "list"],
                LauncherHostOptions.Default);
            var exception = await act.Should().ThrowAsync<InvalidOperationException>();
            exception.Which.Message.Should().Contain("ConfigurePlatformPlugins");
            Directory.EnumerateFileSystemEntries(root).Should().BeEmpty(
                "the composition fails before opening profile state");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task DaemonHostAndGenerationUseHostOwnedComponentsWithoutCliCallbacks()
    {
        var root = Directory.CreateTempSubdirectory("rook-launcher-host-daemon-").FullName;
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULES", null);
            var paths = ProductPaths.FromProfileRoot(root);
            var callbackInvoked = false;
            var options = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = _ => callbackInvoked = true,
            };
            var creation = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "daemon", "run"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                options,
                configurePlatformPlugins: null);
            creation.RecoveryError.Should().BeNull();
            using var runtime = creation.Runtime!;

            var host = await DaemonComposition.ComposeHostAsync(runtime);
            callbackInvoked.Should().BeFalse("the daemon path never invokes CLI platform plugins");
            host.InstalledPlugins.Select(plugin => plugin.Id.Value).Should().Contain(
                    ["re.vocab", "re.launcher.operations"])
                .And.NotContain("re.cli")
                .And.NotContain("re.daemon");
            host.IsComponentRegistered(StoreOperationStore.ComponentIds[0]).Should().BeTrue(
                "the duplicate operation store aggregate must be registered on the process host");
            host.IsComponentRegistered(StoreOperationStore.ComponentIds[1]).Should().BeTrue();
            host.IsComponentRegistered("re.daemon/operation").Should().BeTrue(
                "the legacy daemon ledger component stays registered until Cut 3");
            host.IsComponentRegistered(DaemonCommandHistoryRecord.ComponentId).Should().BeTrue();

            await using var launcher = await LauncherRuntime.CreateAsync(runtime);
            var generation = launcher.Generations.Current;
            generation.Host.InstalledPlugins.Select(plugin => plugin.Id.Value).Should().Contain(
                    ["re.vocab", "re.platform.playstats"])
                .And.NotContain("re.cli")
                .And.NotContain("re.daemon");
            foreach (var component in new[]
                     { "play.session", "play.game", "play.instance", "play.finish" })
            {
                generation.Host.IsComponentRegistered(component).Should().BeTrue(
                    $"the daemon generation must register the '{component}' play-time component");
            }
            generation.Api.Should().NotBeNull();
            var catalog = new ModuleCatalogStore(Path.Combine(paths.Data, "catalog"));
            catalog.TryReadCurrentGeneration(out _).Should().BeTrue(
                "the generation publishes its catalog pointer");
            File.Exists(Path.Combine(
                    paths.Data, "catalog", "v1", "read-models", "module-inventory.json"))
                .Should().BeTrue();
            File.Exists(Path.Combine(
                    paths.Data, "catalog", "v1", "read-models", "command-surface.json"))
                .Should().BeFalse(
                    "a daemon generation publishes modules and read models, not the CLI surface");
            callbackInvoked.Should().BeFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task DaemonHostCompositionNeedsNoPlatformPluginCallback()
    {
        var root = Directory.CreateTempSubdirectory("rook-launcher-host-daemon-gap-").FullName;
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULES", null);
            var paths = ProductPaths.FromProfileRoot(root);
            var options = new LauncherHostOptions();
            var creation = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "daemon", "run"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                options,
                configurePlatformPlugins: null);
            using var runtime = creation.Runtime!;
            var host = await DaemonComposition.ComposeHostAsync(runtime);
            host.IsComponentRegistered(StoreOperationStore.ComponentIds[0]).Should().BeTrue();
            host.IsComponentRegistered(StoreOperationStore.ComponentIds[1]).Should().BeTrue();
            host.IsComponentRegistered("re.daemon/operation").Should().BeTrue();
            host.IsComponentRegistered(DaemonCommandHistoryRecord.ComponentId).Should().BeTrue();
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task OldSchemaSnapshotFallsThroughToActiveHelpAndRepublishes()
    {
        var root = Directory.CreateTempSubdirectory("rook-launcher-host-upgrade-").FullName;
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULES", null);
            var paths = ProductPaths.FromProfileRoot(root);
            Directory.CreateDirectory(paths.UserModules);
            var kinds = new List<CompositionKind>();
            var options = new LauncherHostOptions
            {
                ConfigurePlatformPlugins = composition =>
                {
                    kinds.Add(composition.Kind);
                    PlatformComposition.Register(composition);
                },
            };
            var first = await RunAsync(
                ["--profile", root, "--no-color", "plugin", "list"], options);
            first.Exit.Should().Be(0, first.Error);
            kinds.Should().Equal(CompositionKind.ActiveCli);

            var snapshotPath = Path.Combine(
                paths.Data, "catalog", "v1", "read-models", "command-surface.json");
            var upgraded = File.ReadAllText(snapshotPath).Replace(
                $"\"schemaVersion\":{StaticReadModelStore.CommandSurfaceSchemaVersion}",
                "\"schemaVersion\":1",
                StringComparison.Ordinal);
            upgraded.Should().Contain("\"schemaVersion\":1");
            File.WriteAllText(snapshotPath, upgraded);

            var help = await RunAsync(["--profile", root, "--no-color", "--help"], options);
            help.Exit.Should().Be(0, help.Error);
            help.Output.Should().Contain("Usage");
            kinds.Should().HaveCount(
                    2,
                    "an unsupported-schema snapshot must use active fallthrough, not minimal help")
                .And.Equal(CompositionKind.ActiveCli, CompositionKind.ActiveCli);
            using (var document = JsonDocument.Parse(File.ReadAllText(snapshotPath)))
            {
                document.RootElement.GetProperty("schemaVersion").GetInt32()
                    .Should().Be(StaticReadModelStore.CommandSurfaceSchemaVersion);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
            TryDelete(root);
        }
    }

    [Fact]
    public void HostAssemblyOwnsCompositionAndPassiveTypes()
    {
        var host = typeof(Launcher).Assembly;
        host.GetName().Name.Should().Be("Re.LauncherHost");
        foreach (var type in new[]
        {
            "Re.LauncherHost.LauncherHost",
            "Re.LauncherHost.PassiveHost",
            "Re.LauncherHost.StaticReadModelStore",
            "Re.LauncherHost.ActiveCompositionCapture",
        })
        {
            host.GetType(type).Should().NotBeNull($"{type} belongs to the host");
        }
        host.GetReferencedAssemblies().Select(reference => reference.Name).Should()
            .NotContain("Re.Cli.App")
            .And.NotContain("Re.Daemon");

        var entrypoint = typeof(PlatformComposition).Assembly;
        entrypoint.GetName().Name.Should().Be("rl");
        entrypoint.GetReferencedAssemblies().Select(reference => reference.Name).Should()
            .Contain("Re.LauncherHost");
        foreach (var retired in new[]
        {
            "Re.Cli.App.PassiveCliRead",
            "Re.Cli.App.PassiveLibraryRead",
            "Re.Cli.App.CommandSurfaceReadModel",
            "Re.Cli.App.CommandSurfaceReadModelCapture",
            "Re.Cli.App.PlatformStatusReadModel",
            "Re.Cli.App.CompletionQueryFastPath",
            "Re.Cli.App.ProductSettingsReadModel",
            "Re.Cli.App.PlatformCommandRoots",
            "Re.Cli.App.CompletionCachePlugin",
        })
        {
            entrypoint.GetType(retired).Should().BeNull($"{retired} was replaced by the host");
        }
    }

    [Fact]
    public void PlatformCompositionRefusesDaemonCompositionKinds()
    {
        foreach (var kind in new[] { CompositionKind.DaemonHost, CompositionKind.DaemonGeneration })
        {
            var composition = new LauncherComposition(
                kind,
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                null!,
                null,
                null!,
                null!,
                Re.Modules.ModuleTrustPolicy.Permissive,
                machineReadable: false,
                operationProgress: null);
            var act = () => PlatformComposition.Register(composition);
            act.Should().Throw<InvalidOperationException>()
                .WithMessage($"*{kind}*daemon-owned*");
        }
    }

    private static async Task<Captured> RunAsync(string[] args, LauncherHostOptions options)
    {
        var previousOut = Console.Out;
        var previousError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exit = await Launcher.RunAsync(args, options);
            return new Captured(exit, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    private static void TryDelete(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record Captured(int Exit, string Output, string Error);
}
