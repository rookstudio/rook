using Re.LauncherHost;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using AbiCommandId = Re.Abi.CommandId;
using Re.Cli;
using Re.Cli.App;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Host;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class PassiveCommandSurfaceTests
{
    private const string Version = "test-version";

    [Fact]
    public void StoreRoundTripsAndRejectsInvalidCorruptAndOversizedSnapshots()
    {
        using var layout = new Layout();
        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var expected = Expected(layout.Paths, "Pinned", "gen-1");

        store.TryReadCommandSurface(expected, out var missing, out var missingError).Should().BeFalse();
        missing.Should().BeNull();
        missingError.Should().Contain("No command surface snapshot");
        Directory.Exists(store.Root).Should().BeFalse();
        File.Exists(layout.Paths.Store).Should().BeFalse();
        store.CommandSurfacePath.Should().StartWith(
            Path.Combine(layout.Paths.Data, "catalog", "v1", "read-models"));

        var declaration = CommandDeclarationBuilder.Build<SurfaceFixture.EchoInput>(
            new CommandAttribute("test.echo")
            {
                Summary = "Echo the message back",
                Description = "Print the message.",
                Examples = ["rl echo hello"],
            });
        var command = new CommandSurfaceCommand(
            SurfaceFixture.TestPlugin.Id.Value, declaration);
        var snapshot = new CommandSurfaceSnapshot(
            StaticReadModelStore.CommandSurfaceSchemaVersion,
            ActiveCompositionCapture.ActiveSurfaceOrigin,
            StaticReadModelStore.ScopeFor(layout.Paths),
            "gen-1",
            new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero),
            ReadModelValidationContext.Current("gen-1", "Pinned"),
            new CommandSurfaceRoots(["mod"], 3, ["dyn"]),
            [
                new CommandSurfaceGroup("echo", "Echo commands", 5),
                new CommandSurfaceGroup("tool", "Tool commands", 10),
            ],
            [command]);

        store.WriteCommandSurface(snapshot);
        Directory.EnumerateFiles(store.Root).Select(Path.GetFileName).Should()
            .Equal(StaticReadModelStore.CommandSurfaceFileName);
        File.Exists(layout.Paths.Store).Should().BeFalse();

        store.TryReadCommandSurface(expected, out var loaded, out var error).Should().BeTrue(error);
        loaded.Should().NotBeNull();
        loaded!.SchemaVersion.Should().Be(StaticReadModelStore.CommandSurfaceSchemaVersion);
        loaded.Origin.Should().Be(ActiveCompositionCapture.ActiveSurfaceOrigin);
        loaded.Scope.Should().Be(StaticReadModelStore.ScopeFor(layout.Paths));
        loaded.Generation.Should().Be("gen-1");
        loaded.ObservedAt.Should().Be(snapshot.ObservedAt);
        loaded.ValidationContext.ProductVersion.Should().Be(ReadModelCompatibilityRules.ProductVersion());
        loaded.ValidationContext.ModuleContractVersion.Should()
            .Be(ReadModelCompatibilityRules.ModuleContractVersion());
        loaded.ValidationContext.CatalogGeneration.Should().Be("gen-1");
        loaded.ValidationContext.TrustMode.Should().Be("Pinned");
        loaded.Roots.GameCommandRoots.Should().Equal("mod");
        loaded.Roots.LoadedModuleCount.Should().Be(3);
        loaded.Roots.DynamicCommandRoots.Should().Equal("dyn");
        loaded.Groups.Select(group => group.Name).Should().Equal("echo", "tool");
        loaded.Groups[0].Summary.Should().Be("Echo commands");
        loaded.Groups[0].Rank.Should().Be(5);
        loaded.Commands.Should().ContainSingle();
        loaded.Commands[0].SourceId.Should().Be(SurfaceFixture.TestPlugin.Id.Value);
        loaded.Commands[0].Declaration.Id.Value.Should().Be("test.echo");
        loaded.Commands[0].Declaration.Summary.Should().Be("Echo the message back");
        loaded.Commands[0].Declaration.Examples.Should().Equal("rl echo hello");
        loaded.Commands[0].Declaration.Params.Should().ContainSingle()
            .Which.Name.Should().Be("message");
        File.ReadAllText(store.CommandSurfacePath).Should().NotContain("TIn").And.NotContain("TOut");

        Action invalidExpired = () => store.WriteCommandSurface(snapshot with { ObservedAt = default });
        invalidExpired.Should().Throw<ArgumentException>();
        store.TryReadCommandSurface(expected, out var intact, out _).Should().BeTrue();
        intact!.Generation.Should().Be("gen-1");

        Action tooMany = () => store.WriteCommandSurface(snapshot with
        {
            Commands = Enumerable.Repeat(command, StaticReadModelStore.MaximumCommands + 1)
                .ToArray(),
        });
        tooMany.Should().Throw<ArgumentException>();

        var duplicate = command with
        {
            Declaration = CommandDeclarationBuilder.Build<SurfaceFixture.EchoInput>(
                new CommandAttribute("test.echo")),
        };
        Action duplicateRoute = () => store.WriteCommandSurface(snapshot with { Commands = [command, duplicate] });
        duplicateRoute.Should().Throw<ArgumentException>();

        var invalidId = command with
        {
            Declaration = new CommandDeclaration(
                new AbiCommandId("bad/"), "broken", Stability.Stable, []),
        };
        Action invalidCommand = () => store.WriteCommandSurface(snapshot with { Commands = [invalidId] });
        invalidCommand.Should().Throw<ArgumentException>();

        File.WriteAllText(store.CommandSurfacePath, "{ not json");
        store.TryReadCommandSurface(expected, out var corrupt, out var corruptError).Should().BeFalse();
        corrupt.Should().BeNull();
        corruptError.Should().Contain("corrupt");

        store.WriteCommandSurface(snapshot);
        var incompatible = File.ReadAllText(store.CommandSurfacePath)
            .Replace(
                $"\"schemaVersion\":{StaticReadModelStore.CommandSurfaceSchemaVersion}",
                "\"schemaVersion\":99",
                StringComparison.Ordinal);
        File.WriteAllText(store.CommandSurfacePath, incompatible);
        store.TryReadCommandSurface(
            expected,
            out var schema,
            out var schemaError,
            out var schemaStatus).Should().BeFalse();
        schema.Should().BeNull();
        schemaError.Should().Contain("schema");
        schemaStatus.Should().Be(SnapshotReadStatus.Incompatible,
            "a readable snapshot from another schema is an upgrade mismatch, not corruption");

        using (var stream = File.Open(store.CommandSurfacePath, FileMode.OpenOrCreate, FileAccess.Write))
            stream.SetLength(StaticReadModelStore.MaximumSnapshotBytes + 1);
        store.TryReadCommandSurface(expected, out var oversized, out var oversizedError).Should().BeFalse();
        oversized.Should().BeNull();
        oversizedError.Should().Contain("could not be read");
    }

    [Fact]
    public async Task ActiveCompositionPublishesSurfaceAndPassiveHelpMatchesActive()
    {
        using var layout = new Layout();
        var catalog = PublishCatalog(layout.Paths, "gen-1");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        ReCliGroup[] groups =
        [
            new("tool", "Tool commands", 10),
            new("echo", "Echo commands", 5),
        ];
        var gameRoots = new HashSet<string>(StringComparer.Ordinal) { "mod" };
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths);
        var surface = ReCliApplication.Surface(host);

        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            2,
            catalog.Generation,
            trustMode).Should().BeTrue();

        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var expected = ReadModelCompatibilityContext.ForProfile(
            layout.Paths, catalog.Generation, requireCatalogGeneration: true);
        store.TryReadCommandSurface(expected, out var snapshot, out var error).Should().BeTrue(error);
        snapshot!.Origin.Should().Be(ActiveCompositionCapture.ActiveSurfaceOrigin);
        snapshot.Scope.Should().Be(StaticReadModelStore.ScopeFor(layout.Paths));
        snapshot.Generation.Should().Be("gen-1");
        snapshot.ObservedAt.Should().NotBe(default);
        snapshot.ValidationContext.ProductVersion.Should()
            .Be(ReadModelCompatibilityRules.ProductVersion());
        snapshot.ValidationContext.ModuleContractVersion.Should()
            .Be(ReadModelCompatibilityRules.ModuleContractVersion());
        snapshot.ValidationContext.CatalogGeneration.Should().Be("gen-1");
        snapshot.ValidationContext.TrustMode.Should().Be(trustMode);
        snapshot.Roots.GameCommandRoots.Should().Equal("mod");
        snapshot.Roots.LoadedModuleCount.Should().Be(2);
        snapshot.Roots.DynamicCommandRoots.Should().BeEmpty();
        snapshot.Groups.Select(group => group.Name).Should().Equal("tool", "echo");
        snapshot.Commands.Select(command => command.Declaration.Id.Value)
            .Should().Contain("test.echo")
            .And.Contain("test.tool.cache.clear");
        snapshot.Commands.Should().OnlyContain(
            command => command.SourceId == SurfaceFixture.TestPlugin.Id.Value);
        snapshot.Commands.Should().HaveCount(ReCliApplication.Surface(host).Commands.Length);

        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            2,
            catalog.Generation,
            trustMode).Should().BeTrue();
        store.TryReadCommandSurface(expected, out snapshot, out error).Should().BeTrue(error);
        snapshot!.Generation.Should().Be(catalog.Generation);

        string[][] cases =
        [
            ["--help"],
            ["--no-color", "--help"],
            ["tool", "--help"],
            ["--no-color", "tool", "--help"],
            ["tool", "cache", "clear", "--help"],
            ["--json", "--help"],
            ["--json", "tool", "cache", "clear", "--help"],
        ];
        foreach (var args in cases)
        {
            var active = await CaptureAsync(() =>
            {
                var app = ReCliApplication.Create(host, Options(gameRoots, 2), groups);
                return app.RunAsync(args).AsTask();
            });
            var passive = await RunPassiveHelpAsync(layout.Paths, args);

            active.Exit.Should().Be(0, active.Error);
            passive.Exit.Should().Be(active.Exit, string.Join(' ', args));
            passive.Output.Should().Be(active.Output, string.Join(' ', args));
            passive.Error.Should().Be(active.Error, string.Join(' ', args));
        }

        var root = await RunPassiveHelpAsync(layout.Paths, "--no-color", "--help");
        root.Output.Should().Contain("rl tool --help").And.Contain("rl echo");
        var group = await RunPassiveHelpAsync(layout.Paths, "--no-color", "tool", "--help");
        group.Output.Should().Contain("Tool commands").And.Contain("cache");
        var leaf = await RunPassiveHelpAsync(
            layout.Paths, "--no-color", "tool", "cache", "clear", "--help");
        leaf.Output.Should().Contain("Clear the tool cache").And.NotContain("\u001b");
        var jsonLeaf = await RunPassiveHelpAsync(
            layout.Paths, "--json", "tool", "cache", "clear", "--help");
        using (var document = JsonDocument.Parse(jsonLeaf.Output))
        {
            document.RootElement.GetProperty("data").GetProperty("path").EnumerateArray()
                .Select(value => value.GetString())
                .Should().Equal("rl", "tool", "cache", "clear");
        }

        File.Exists(layout.Paths.Store).Should().BeFalse();
        Directory.Exists(layout.Paths.UserModules).Should().BeFalse();
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();
    }

    [Fact]
    public async Task MissingOrCorruptSnapshotStaysPassiveAndCreatesNoState()
    {
        using var layout = new Layout();
        var sentinelRoot = Path.Combine(layout.Root, "sentinel-modules");
        Directory.CreateDirectory(sentinelRoot);
        File.WriteAllText(Path.Combine(sentinelRoot, "module.json"), "{ not a valid manifest");
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        Environment.SetEnvironmentVariable("RL_MODULES", sentinelRoot);
        try
        {
            foreach (var args in new[]
            {
                new[] { "--help" },
                new[] { "-h" },
                new[] { "--no-color", "--help" },
                new[] { "module", "--help" },
                new[] { "--json", "--help" },
            })
            {
                var result = await RunPassiveHelpAsync(layout.Paths, args);
                result.Exit.Should().Be(0, result.Error);
                result.Error.Should().BeEmpty();
                result.Output.Should().NotBeEmpty();
            }
            Directory.EnumerateFileSystemEntries(sentinelRoot).Should().ContainSingle();
            File.Exists(layout.Paths.Store).Should().BeFalse();
            Directory.Exists(layout.Paths.UserModules).Should().BeFalse();
            Directory.Exists(layout.Paths.Config).Should().BeFalse();
            Directory.Exists(layout.Paths.Cache).Should().BeFalse();
            Directory.Exists(StaticReadModelStore.ForPaths(layout.Paths).Root)
                .Should().BeFalse("a passive help miss must not write a snapshot");

            var store = StaticReadModelStore.ForPaths(layout.Paths);
            Directory.CreateDirectory(store.Root);
            File.WriteAllText(store.CommandSurfacePath, "{ corrupt");
            var before = File.ReadAllBytes(store.CommandSurfacePath);
            foreach (var args in new[]
            {
                new[] { "--help" },
                new[] { "tool", "--help" },
                new[] { "--no-color", "tool", "cache", "clear", "--help" },
            })
            {
                var result = await RunPassiveHelpAsync(layout.Paths, args);
                result.Exit.Should().Be(0, result.Error);
                result.Error.Should().BeEmpty();
                result.Output.Should().NotBeEmpty();
            }
            File.ReadAllBytes(store.CommandSurfacePath).Should().Equal(before);
            File.Exists(layout.Paths.Store).Should().BeFalse();
            Directory.Exists(layout.Paths.UserModules).Should().BeFalse();
            Directory.Exists(layout.Paths.Config).Should().BeFalse();
            Directory.Exists(layout.Paths.Cache).Should().BeFalse();
            Directory.EnumerateFileSystemEntries(sentinelRoot).Should().ContainSingle();
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
        }
    }

    [Fact]
    public async Task HelpDoesNotInterceptNormalCommandsOrShadowedShortHelp()
    {
        using var layout = new Layout();
        var catalog = PublishCatalog(layout.Paths, "gen-1");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        ReCliGroup[] groups = [new("tool", "Tool commands", 10)];
        var gameRoots = new HashSet<string>(StringComparer.Ordinal);
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths);
        ActiveCompositionCapture.Publish(
            layout.Paths,
            ReCliApplication.Surface(host),
            groups,
            gameRoots,
            1,
            catalog.Generation,
            trustMode).Should().BeTrue();

        foreach (var args in new[]
        {
            new[] { "status" },
            new[] { "module", "list" },
            new[] { "echo", "--", "--help" },
            new[] { "echo", "--", "-h" },
        })
        {
            var remaining = CliArguments.Scan(args).Remaining.Select(token => token.Text).ToArray();
            (await PassiveHost.TryRunHelpAsync(args, remaining, layout.Paths, Version))
                .Should().BeNull(string.Join(' ', args));
        }

        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var expected = ReadModelCompatibilityContext.ForProfile(
            layout.Paths, catalog.Generation, requireCatalogGeneration: true);
        store.TryReadCommandSurface(expected, out var snapshot, out var error).Should().BeTrue(error);
        var local = new CommandSurfaceSnapshot(
            StaticReadModelStore.CommandSurfaceSchemaVersion,
            "test",
            "user",
            "gen-1",
            DateTimeOffset.UtcNow,
            ReadModelValidationContext.Current("gen-1", null),
            new CommandSurfaceRoots([], 0, []),
            [],
            [
                new CommandSurfaceCommand("test.plugin", new CommandDeclaration(
                    new AbiCommandId("test.local"),
                    "Report local state",
                    Stability.Stable,
                    [
                        new ParamDeclaration(
                            "history",
                            ParamKind.Option,
                            WireType.String,
                            Required: false,
                            Position: null,
                            LongName: "--history",
                            ShortName: "-h",
                            Help: null,
                            CompleterTypeName: null,
                            Dependencies: null,
                            IdTypeName: null),
                    ])),
            ]);
        CommandSurfaceReadModel.IsHelpRequest(["local", "--help"], snapshot!).Should().BeTrue();
        CommandSurfaceReadModel.IsHelpRequest(["-h", "local"], snapshot!).Should().BeTrue();
        CommandSurfaceReadModel.IsHelpRequest(["local", "-h"], local).Should().BeFalse();
    }

    [Fact]
    public void CompatibilityRejectsMismatchedScopeVersionContractTrustAndGeneration()
    {
        using var layout = new Layout();
        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var snapshot = MakeSnapshot(layout.Paths, "gen-1", "Pinned");
        store.WriteCommandSurface(snapshot);
        var expected = Expected(layout.Paths, "Pinned", "gen-1");

        store.TryReadCommandSurface(expected, out _, out _).Should().BeTrue();
        store.TryReadCommandSurface(expected with { Scope = "profile:/another-profile" }, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("scope");

        store.WriteCommandSurface(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ProductVersion = "other-product" },
        });
        store.TryReadCommandSurface(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("product version");

        store.WriteCommandSurface(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ModuleContractVersion = "999" },
        });
        store.TryReadCommandSurface(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("module contract version");

        store.WriteCommandSurface(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { TrustMode = "Pinned" },
        });
        store.TryReadCommandSurface(expected with { TrustMode = "Permissive" }, out _, out error)
            .Should().BeFalse();
        error.Should().Contain("trust mode");

        store.WriteCommandSurface(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { TrustMode = null },
        });
        store.TryReadCommandSurface(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("trust mode");

        store.WriteCommandSurface(snapshot);
        store.TryReadCommandSurface(expected with { CatalogGeneration = "gen-2" }, out _, out error)
            .Should().BeFalse();
        error.Should().Contain("catalog generation");

        Action mismatchedGeneration = () => store.WriteCommandSurface(snapshot with { Generation = "gen-2" });
        mismatchedGeneration.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task HelpUsesBundleSeedOnlyWithoutProfileCatalogState()
    {
        using var fresh = new Layout();
        using var release = new Layout();
        var now = DateTimeOffset.UtcNow;
        _ = new ModuleCatalogStore(Path.Combine(release.Root, "catalog"))
            .Publish([], now, "bundle-gen");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        var surface = ReCliApplication.Surface(host);
        ReCliGroup[] groups = [new("echo", "Echo commands", 5)];
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(fresh.Paths);
        var bundleSnapshot = ActiveCompositionCapture.Create(
            surface,
            groups,
            [],
            1,
            "bundle-gen",
            trustMode,
            "user");
        StaticReadModelStore.ForBundle(release.Root).WriteCommandSurface(bundleSnapshot);

        var served = await RunPassiveHelpWithBundleAsync(
            fresh.Paths, release.Root, "--no-color", "--help");
        served.Exit.Should().Be(0, served.Error);
        served.Output.Should().Contain("Echo the message back");
        Directory.Exists(Path.Combine(fresh.Paths.Data, "catalog")).Should().BeFalse(
            "a passive help read must not create profile catalog state");

        using var withCatalog = new Layout();
        PublishCatalog(withCatalog.Paths, "profile-gen");
        var withCatalogOutput = await RunPassiveHelpWithBundleAsync(
            withCatalog.Paths, release.Root, "--no-color", "--help");
        withCatalogOutput.Exit.Should().Be(0, withCatalogOutput.Error);
        withCatalogOutput.Output.Should().Contain("Usage");
        withCatalogOutput.Output.Should().NotContain("Echo the message back",
            "profile catalog state forbids serving the packaged seed");

        using var stale = new Layout();
        PublishCatalog(stale.Paths, "profile-gen");
        ActiveCompositionCapture.Publish(
            stale.Paths,
            surface,
            groups,
            [],
            1,
            "profile-gen",
            ReadModelCompatibilityContext.CurrentTrustMode(stale.Paths)).Should().BeTrue();
        _ = new ModuleCatalogStore(Path.Combine(stale.Paths.Data, "catalog"))
            .Publish([], now.AddSeconds(1), "profile-gen-2");
        string[] staleArgs = ["--no-color", "--help"];
        var staleRemaining = CliArguments.Scan(staleArgs).Remaining
            .Select(token => token.Text)
            .ToArray();
        var (staleExit, _, _) = await CaptureOptionalAsync(() =>
            PassiveHost.TryRunHelpAsync(
                staleArgs, staleRemaining, stale.Paths, Version, release.Root));
        staleExit.Should().BeNull(
            "an incompatible profile snapshot must fall through to the active composition "
            + "instead of rendering minimal help or serving the bundled seed");
    }

    [Fact]
    public async Task BundleSeedIsRejectedWhenTrustVersionContractOrGenerationMismatches()
    {
        using var fresh = new Layout();
        using var release = new Layout();
        var now = DateTimeOffset.UtcNow;
        _ = new ModuleCatalogStore(Path.Combine(release.Root, "catalog"))
            .Publish([], now, "bundle-gen");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        var surface = ReCliApplication.Surface(host);
        ReCliGroup[] groups = [new("echo", "Echo commands", 5)];
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(fresh.Paths);
        var oppositeTrust = string.Equals(trustMode, "Pinned", StringComparison.OrdinalIgnoreCase)
            ? "Permissive"
            : "Pinned";
        var valid = ActiveCompositionCapture.Create(
            surface,
            groups,
            [],
            1,
            "bundle-gen",
            trustMode,
            "user");
        var bundleStore = StaticReadModelStore.ForBundle(release.Root);

        CommandSurfaceSnapshot[] mismatches =
        [
            valid with
            {
                ValidationContext = valid.ValidationContext with { TrustMode = oppositeTrust },
            },
            valid with
            {
                ValidationContext = valid.ValidationContext with { TrustMode = null },
            },
            valid with
            {
                ValidationContext = valid.ValidationContext with { ProductVersion = "0.0.0-other" },
            },
            valid with
            {
                ValidationContext = valid.ValidationContext with { ModuleContractVersion = "999" },
            },
            valid with
            {
                Generation = "other-bundle-gen",
                ValidationContext = valid.ValidationContext with
                {
                    CatalogGeneration = "other-bundle-gen",
                },
            },
        ];

        foreach (var mismatch in mismatches)
        {
            bundleStore.WriteCommandSurface(mismatch);
            var output = await RunPassiveHelpWithBundleAsync(
                fresh.Paths, release.Root, "--no-color", "--help");
            output.Exit.Should().Be(0, output.Error);
            output.Output.Should().Contain("Usage")
                .And.NotContain("Echo the message back",
                    "an incompatible bundle seed must not answer passive help");
            Directory.Exists(Path.Combine(fresh.Paths.Data, "catalog")).Should().BeFalse();
        }
    }

    [Fact]
    public async Task PassiveHelpFallsThroughForReadableUnsupportedSchemaSnapshot()
    {
        using var layout = new Layout();
        var catalog = PublishCatalog(layout.Paths, "gen-1");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        var surface = ReCliApplication.Surface(host);
        ReCliGroup[] groups = [new("echo", "Echo commands", 5)];
        var gameRoots = new HashSet<string>(StringComparer.Ordinal);
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths);
        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            1,
            catalog.Generation,
            trustMode).Should().BeTrue();

        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var oldSchema = File.ReadAllText(store.CommandSurfacePath).Replace(
            $"\"schemaVersion\":{StaticReadModelStore.CommandSurfaceSchemaVersion}",
            "\"schemaVersion\":1",
            StringComparison.Ordinal);
        oldSchema.Should().Contain("\"schemaVersion\":1");
        File.WriteAllText(store.CommandSurfacePath, oldSchema);

        var expected = ReadModelCompatibilityContext.ForCommandSurface(
            layout.Paths, catalog.Generation);
        store.TryReadCommandSurface(
            expected,
            out _,
            out _,
            out var status).Should().BeFalse();
        status.Should().Be(SnapshotReadStatus.Incompatible);

        var remaining = CliArguments.Scan(["--no-color", "--help"]).Remaining
            .Select(token => token.Text)
            .ToArray();
        var (exit, _, _) = await CaptureOptionalAsync(
            () => PassiveHost.TryRunHelpAsync(
                ["--no-color", "--help"], remaining, layout.Paths, Version));
        exit.Should().BeNull(
            "an older readable schema falls through to the active composition instead of minimal help");
    }

    [Fact]
    public async Task PassiveHelpFallsThroughAfterCatalogGenerationChangeAndActiveModuleMutation()
    {
        using var layout = new Layout();
        var catalog = PublishCatalog(layout.Paths, "gen-1");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        var surface = ReCliApplication.Surface(host);
        ReCliGroup[] groups = [new("echo", "Echo commands", 5)];
        var gameRoots = new HashSet<string>(StringComparer.Ordinal);
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths);

        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            1,
            catalog.Generation,
            trustMode).Should().BeTrue();

        var compatible = await RunPassiveHelpAsync(layout.Paths, "--no-color", "--help");
        compatible.Exit.Should().Be(0, compatible.Error);
        compatible.Output.Should().Contain("Echo the message back");

        string[][] helpArgs =
        [
            ["--help"],
            ["--json", "--help"],
            ["--no-color", "echo", "--help"],
        ];
        async Task ExpectActiveFallthroughAsync(string reason)
        {
            foreach (var args in helpArgs)
            {
                var remaining = CliArguments.Scan(args).Remaining
                    .Select(token => token.Text)
                    .ToArray();
                var (exit, _, _) = await CaptureOptionalAsync(
                    () => PassiveHost.TryRunHelpAsync(
                        args, remaining, layout.Paths, Version));
                exit.Should().BeNull(
                    $"{reason}: '{string.Join(' ', args)}' must use the active composition");
            }
        }

        // A daemon reload publishes a new catalog generation and inventory without composing the
        // CLI platform surface; the previous command-surface snapshot is now incompatible.
        _ = new ModuleCatalogStore(Path.Combine(layout.Paths.Data, "catalog"))
            .Publish([], DateTimeOffset.UtcNow.AddSeconds(1), "gen-2");
        await ExpectActiveFallthroughAsync("catalog generation changed");

        // The active composition republished a fresh surface for the new generation.
        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            1,
            "gen-2",
            trustMode).Should().BeTrue();
        var refreshed = await RunPassiveHelpAsync(layout.Paths, "--no-color", "--help");
        refreshed.Exit.Should().Be(0, refreshed.Error);
        refreshed.Output.Should().Contain("Echo the message back");

        // An active module install/remove mutates the module set and bumps the catalog revision
        // without publishing a new generation from that process; the same-generation snapshot is
        // stale and must fall through until the next active startup republishes it.
        ProductCatalogRevision.Bump(layout.Paths).Should().BeTrue();
        await ExpectActiveFallthroughAsync("active module mutation bumped the catalog revision");

        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            1,
            "gen-2",
            trustMode).Should().BeTrue();
        var afterMutation = await RunPassiveHelpAsync(layout.Paths, "--no-color", "--help");
        afterMutation.Exit.Should().Be(0, afterMutation.Error);
        afterMutation.Output.Should().Contain("Echo the message back");

        // A trust mismatch is also a valid-but-incompatible profile snapshot.
        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var expected = ReadModelCompatibilityContext.ForCommandSurface(layout.Paths, "gen-2");
        store.TryReadCommandSurface(expected, out var stored, out var readError).Should().BeTrue(readError);
        var oppositeTrust = string.Equals(trustMode, "Pinned", StringComparison.OrdinalIgnoreCase)
            ? "Permissive"
            : "Pinned";
        store.WriteCommandSurface(stored! with
        {
            ValidationContext = stored.ValidationContext with { TrustMode = oppositeTrust },
        });
        await ExpectActiveFallthroughAsync("trust mode changed");
    }

    [Fact]
    public async Task PassiveHelpFallsThroughToActiveForDynamicRootsAndReusesBuiltSurface()
    {
        using var layout = new Layout();
        var catalog = PublishCatalog(layout.Paths, "gen-1");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        ReCliGroup[] groups =
        [
            new("tool", "Tool commands", 10),
            new("echo", "Echo commands", 5),
        ];
        var gameRoots = new HashSet<string>(StringComparer.Ordinal);
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths);
        var source = new FixtureDynamicSource();

        var app = ReCliApplication.CreateWithSurface(
            host,
            out var surface,
            Options(gameRoots, 1),
            groups,
            dynamicSources: [source]);
        source.ListCalls.Should().Be(1, "the active application queries the source once");
        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            1,
            catalog.Generation,
            trustMode).Should().BeTrue();
        source.ListCalls.Should().Be(1, "capture reuses the built surface instead of querying again");

        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var expected = ReadModelCompatibilityContext.ForProfile(
            layout.Paths, catalog.Generation, requireCatalogGeneration: true);
        store.TryReadCommandSurface(expected, out var snapshot, out var error).Should().BeTrue(error);
        snapshot!.Roots.DynamicCommandRoots.Should().Equal("tool");
        snapshot.Commands.Select(command => command.Declaration.Id.Value)
            .Should().NotContain("dyn.fixture/tool.cache",
                "the stored surface stays static and dynamic help falls through");

        foreach (var args in new[]
        {
            new[] { "tool", "--help" },
            new[] { "--no-color", "tool", "--help" },
            new[] { "--help" },
            new[] { "--no-color", "--help" },
            new[] { "--json", "--help" },
            new[] { "-h" },
            new[] { "tool", "-h" },
        })
        {
            var remaining = CliArguments.Scan(args).Remaining
                .Select(token => token.Text)
                .ToArray();
            var (exit, _, _) = await CaptureOptionalAsync(
                () => PassiveHost.TryRunHelpAsync(args, remaining, layout.Paths, Version));
            exit.Should().BeNull(
                $"dynamic roots must fall through to the active path for '{string.Join(' ', args)}'");
        }

        var activeDynamic = await CaptureAsync(() =>
            app.RunAsync(["--no-color", "tool", "--help"]).AsTask());
        activeDynamic.Exit.Should().Be(0, activeDynamic.Error);
        activeDynamic.Output.Should().Contain("Clear the dynamic cache");

        var passiveStatic = await RunPassiveHelpAsync(layout.Paths, "--no-color", "echo", "--help");
        var activeStatic = await CaptureAsync(() =>
            app.RunAsync(["--no-color", "echo", "--help"]).AsTask());
        passiveStatic.Output.Should().Be(activeStatic.Output);
    }

    [Fact]
    public async Task PassiveHelpFallsThroughForDynamicOnlyGroupAndJsonHelp()
    {
        using var layout = new Layout();
        var catalog = PublishCatalog(layout.Paths, "gen-1");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        ReCliGroup[] groups = [new("echo", "Echo commands", 5)];
        var gameRoots = new HashSet<string>(StringComparer.Ordinal);
        var trustMode = ReadModelCompatibilityContext.CurrentTrustMode(layout.Paths);
        var source = new FixtureDynamicSource(
            "dyn.only",
            "dyn.only",
            "dyn.only/gadget.list",
            "List dynamic gadgets");
        var app = ReCliApplication.CreateWithSurface(
            host,
            out var surface,
            Options(gameRoots, 1),
            groups,
            dynamicSources: [source]);
        ActiveCompositionCapture.Publish(
            layout.Paths,
            surface,
            groups,
            gameRoots,
            1,
            catalog.Generation,
            trustMode).Should().BeTrue();

        var store = StaticReadModelStore.ForPaths(layout.Paths);
        var expected = ReadModelCompatibilityContext.ForProfile(
            layout.Paths, catalog.Generation, requireCatalogGeneration: true);
        store.TryReadCommandSurface(expected, out var snapshot, out var error).Should().BeTrue(error);
        snapshot!.Roots.DynamicCommandRoots.Should().Equal("gadget");
        snapshot.Groups.Select(group => group.Name).Should().NotContain("gadget");

        foreach (var args in new[]
        {
            new[] { "gadget", "--help" },
            new[] { "--json", "gadget", "--help" },
            new[] { "--json", "--help" },
            new[] { "-h" },
        })
        {
            var remaining = CliArguments.Scan(args).Remaining
                .Select(token => token.Text)
                .ToArray();
            var (exit, _, _) = await CaptureOptionalAsync(
                () => PassiveHost.TryRunHelpAsync(args, remaining, layout.Paths, Version));
            exit.Should().BeNull(
                $"dynamic-only roots must fall through for '{string.Join(' ', args)}'");
        }

        var active = await CaptureAsync(() =>
            app.RunAsync(["--no-color", "gadget", "--help"]).AsTask());
        active.Exit.Should().Be(0, active.Error);
        active.Output.Should().Contain("List dynamic gadgets");
        var activeJson = await CaptureAsync(() =>
            app.RunAsync(["--json", "--help"]).AsTask());
        activeJson.Exit.Should().Be(0, activeJson.Error);
        using var document = JsonDocument.Parse(activeJson.Output);
        document.RootElement.GetProperty("data").GetProperty("path").EnumerateArray()
            .Select(value => value.GetString())
            .Should().Equal("rl");
    }

    private static ApplicationOptions Options(IReadOnlySet<string> gameRoots, int loadedModules) =>
        new()
        {
            Name = "rl",
            Version = Version,
            Summary = PlatformStatusCommand.ApplicationSummary,
            Description = PlatformStatusCommand.ApplicationDescription,
            Parser = CliArguments.ApplicationParser,
            Help = HelpOptions.Compact with
            {
                Theme = new HelpTheme
                {
                    Heading = "\u001b[1m",
                    Term = "\u001b[1;34m",
                    ShortForm = "\u001b[34m",
                },
                Renderer = LauncherGuide.CreateRenderer(gameRoots, loadedModules),
            },
        };

    private static Task<Captured> RunPassiveHelpAsync(ProductPaths paths, params string[] args) =>
        CaptureAsync(async () =>
        {
            var remaining = CliArguments.Scan(args).Remaining
                .Select(token => token.Text)
                .ToArray();
            PassiveHost.MayRequestHelp(remaining).Should().BeTrue(
                string.Join(' ', args));
            var exit = await PassiveHost.TryRunHelpAsync(args, remaining, paths, Version);
            return exit ?? throw new InvalidOperationException(
                $"Help request '{string.Join(' ', args)}' was not handled.");
        });

    private static Task<Captured> RunPassiveHelpWithBundleAsync(
        ProductPaths paths, string bundleRoot, params string[] args) =>
        CaptureAsync(async () =>
        {
            var remaining = CliArguments.Scan(args).Remaining
                .Select(token => token.Text)
                .ToArray();
            var exit = await PassiveHost.TryRunHelpAsync(
                args, remaining, paths, Version, bundleRoot);
            return exit ?? throw new InvalidOperationException(
                $"Help request '{string.Join(' ', args)}' was not handled.");
        });

    private static async Task<(int? Exit, string Output, string Error)> CaptureOptionalAsync(
        Func<Task<int?>> run)
    {
        var previousOut = Console.Out;
        var previousError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exit = await run();
            return (exit, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    private static ModuleCatalogSnapshot PublishCatalog(ProductPaths paths, string generation) =>
        new ModuleCatalogStore(Path.Combine(paths.Data, "catalog"))
            .Publish([], DateTimeOffset.UtcNow, generation);

    private static ReadModelCompatibility Expected(
        ProductPaths paths, string? trustMode, string? catalogGeneration) =>
        new(
            StaticReadModelStore.ScopeFor(paths),
            trustMode,
            catalogGeneration,
            RequireCatalogGeneration: true,
            RequireScope: true);

    private static CommandSurfaceSnapshot MakeSnapshot(
        ProductPaths paths, string generation, string? trustMode)
    {
        var declaration = CommandDeclarationBuilder.Build<SurfaceFixture.EchoInput>(
            new CommandAttribute("test.echo") { Summary = "Echo the message back" });
        return new CommandSurfaceSnapshot(
            StaticReadModelStore.CommandSurfaceSchemaVersion,
            ActiveCompositionCapture.ActiveSurfaceOrigin,
            StaticReadModelStore.ScopeFor(paths),
            generation,
            DateTimeOffset.UtcNow,
            ReadModelValidationContext.Current(generation, trustMode),
            new CommandSurfaceRoots([], 0, []),
            [],
            [new CommandSurfaceCommand(SurfaceFixture.TestPlugin.Id.Value, declaration)]);
    }

    private static async Task<Captured> CaptureAsync(Func<Task<int>> run)
    {
        var previousOut = Console.Out;
        var previousError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exit = await run();
            return new Captured(exit, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    private sealed record Captured(int Exit, string Output, string Error);

    private sealed class FixtureDynamicSource(
        string id = "dyn.fixture",
        string commandRoot = "dyn.fixture",
        string commandId = "dyn.fixture/tool.cache",
        string summary = "Clear the dynamic cache") : IDynamicCommandSource
    {
        public string Id => id;

        public string CommandRoot => commandRoot;

        public int ListCalls { get; private set; }

        public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
            CancellationToken ct = default)
        {
            ListCalls++;
            return ValueTask.FromResult<IReadOnlyList<CommandDeclaration>>(
            [
                new CommandDeclaration(
                    new AbiCommandId(commandId),
                    summary,
                    Stability.Stable,
                    [],
                    Execution: CommandExecution.ReadOnly),
            ]);
        }

        public ValueTask<object?> ExecuteAsync(
            DynamicCommandInvocation invocation, CancellationToken ct = default) =>
            ValueTask.FromResult<object?>(null);

        public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
            DynamicCompletionRequest request, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>([]);
    }

    private sealed class Layout : IDisposable
    {
        internal Layout()
        {
            Root = Directory.CreateTempSubdirectory("rook-command-surface-").FullName;
            Paths = new ProductPaths(
                Path.Combine(Root, "data"),
                Path.Combine(Root, "config"),
                Path.Combine(Root, "cache"),
                Path.Combine(Root, "run"));
        }

        internal string Root { get; }

        internal ProductPaths Paths { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
