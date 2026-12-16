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
using Re.Platform.Local;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class PassiveCommandSurfaceTests
{
    private const string Version = "test-version";

    [Fact]
    public void StoreRoundTripsAndRejectsInvalidCorruptAndOversizedSnapshots()
    {
        using var layout = new Layout();
        var store = CommandSurfaceReadModelStore.ForPaths(layout.Paths);

        store.TryRead(out var missing, out var missingError).Should().BeFalse();
        missing.Should().BeNull();
        missingError.Should().Contain("No command surface snapshot");
        Directory.Exists(store.Root).Should().BeFalse();
        File.Exists(layout.Paths.Store).Should().BeFalse();
        store.SnapshotPath.Should().StartWith(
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
            CommandSurfaceReadModelStore.CurrentSchemaVersion,
            CommandSurfaceReadModelCapture.ActiveSurfaceOrigin,
            CommandSurfaceReadModelStore.ScopeFor(layout.Paths),
            2,
            new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero),
            new CommandSurfaceValidationContext(
                "1.2.3", ModuleContract.Version.ToString(), "gen-1", "Pinned"),
            new CommandSurfaceRoots(["mod"], 3),
            [
                new CommandSurfaceGroup("echo", "Echo commands", 5),
                new CommandSurfaceGroup("tool", "Tool commands", 10),
            ],
            [command]);

        store.Write(snapshot);
        Directory.EnumerateFiles(store.Root).Select(Path.GetFileName).Should()
            .Equal(CommandSurfaceReadModelStore.SnapshotFileName);
        File.Exists(layout.Paths.Store).Should().BeFalse();

        store.TryRead(out var loaded, out var error).Should().BeTrue(error);
        loaded.Should().NotBeNull();
        loaded!.SchemaVersion.Should().Be(CommandSurfaceReadModelStore.CurrentSchemaVersion);
        loaded.Origin.Should().Be(CommandSurfaceReadModelCapture.ActiveSurfaceOrigin);
        loaded.Scope.Should().Be(CommandSurfaceReadModelStore.ScopeFor(layout.Paths));
        loaded.Generation.Should().Be(2);
        loaded.ObservedAt.Should().Be(snapshot.ObservedAt);
        loaded.ValidationContext.ProductVersion.Should().Be("1.2.3");
        loaded.ValidationContext.ModuleContractVersion.Should().Be(ModuleContract.Version.ToString());
        loaded.ValidationContext.CatalogGeneration.Should().Be("gen-1");
        loaded.ValidationContext.TrustMode.Should().Be("Pinned");
        loaded.Roots.GameCommandRoots.Should().Equal("mod");
        loaded.Roots.LoadedModuleCount.Should().Be(3);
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
        File.ReadAllText(store.SnapshotPath).Should().NotContain("TIn").And.NotContain("TOut");

        Action invalidExpired = () => store.Write(snapshot with { ObservedAt = default });
        invalidExpired.Should().Throw<ArgumentException>();
        store.TryRead(out var intact, out _).Should().BeTrue();
        intact!.Generation.Should().Be(2);

        Action tooMany = () => store.Write(snapshot with
        {
            Commands = Enumerable.Repeat(command, CommandSurfaceReadModelStore.MaximumCommands + 1)
                .ToArray(),
        });
        tooMany.Should().Throw<ArgumentException>();

        var duplicate = command with
        {
            Declaration = CommandDeclarationBuilder.Build<SurfaceFixture.EchoInput>(
                new CommandAttribute("test.echo")),
        };
        Action duplicateRoute = () => store.Write(snapshot with { Commands = [command, duplicate] });
        duplicateRoute.Should().Throw<ArgumentException>();

        var invalidId = command with
        {
            Declaration = new CommandDeclaration(
                new AbiCommandId("bad/"), "broken", Stability.Stable, []),
        };
        Action invalidCommand = () => store.Write(snapshot with { Commands = [invalidId] });
        invalidCommand.Should().Throw<ArgumentException>();

        File.WriteAllText(store.SnapshotPath, "{ not json");
        store.TryRead(out var corrupt, out var corruptError).Should().BeFalse();
        corrupt.Should().BeNull();
        corruptError.Should().Contain("corrupt");

        store.Write(snapshot);
        var incompatible = File.ReadAllText(store.SnapshotPath)
            .Replace("\"schemaVersion\":1", "\"schemaVersion\":99", StringComparison.Ordinal);
        File.WriteAllText(store.SnapshotPath, incompatible);
        store.TryRead(out var schema, out var schemaError).Should().BeFalse();
        schema.Should().BeNull();
        schemaError.Should().Contain("schema");

        using (var stream = File.Open(store.SnapshotPath, FileMode.OpenOrCreate, FileAccess.Write))
            stream.SetLength(CommandSurfaceReadModelStore.MaximumSnapshotBytes + 1);
        store.TryRead(out var oversized, out var oversizedError).Should().BeFalse();
        oversized.Should().BeNull();
        oversizedError.Should().Contain("could not be read");
    }

    [Fact]
    public async Task ActiveCompositionPublishesSurfaceAndPassiveHelpMatchesActive()
    {
        using var layout = new Layout();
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

        CommandSurfaceReadModelCapture.Publish(
            layout.Paths,
            host,
            groups,
            gameRoots,
            2,
            Version,
            ModuleContract.Version.ToString(),
            "gen-1",
            "Permissive").Should().BeTrue();

        var store = CommandSurfaceReadModelStore.ForPaths(layout.Paths);
        store.TryRead(out var snapshot, out var error).Should().BeTrue(error);
        snapshot!.Origin.Should().Be(CommandSurfaceReadModelCapture.ActiveSurfaceOrigin);
        snapshot.Scope.Should().Be(CommandSurfaceReadModelStore.ScopeFor(layout.Paths));
        snapshot.Generation.Should().Be(1);
        snapshot.ObservedAt.Should().NotBe(default);
        snapshot.ValidationContext.ProductVersion.Should().Be(Version);
        snapshot.ValidationContext.ModuleContractVersion.Should()
            .Be(ModuleContract.Version.ToString());
        snapshot.ValidationContext.CatalogGeneration.Should().Be("gen-1");
        snapshot.ValidationContext.TrustMode.Should().Be("Permissive");
        snapshot.Roots.GameCommandRoots.Should().Equal("mod");
        snapshot.Roots.LoadedModuleCount.Should().Be(2);
        snapshot.Groups.Select(group => group.Name).Should().Equal("tool", "echo");
        snapshot.Commands.Select(command => command.Declaration.Id.Value)
            .Should().Contain("test.echo")
            .And.Contain("test.tool.cache.clear");
        snapshot.Commands.Should().OnlyContain(
            command => command.SourceId == SurfaceFixture.TestPlugin.Id.Value);
        snapshot.Commands.Should().HaveCount(ReCliApplication.Surface(host).Commands.Length);

        CommandSurfaceReadModelCapture.Publish(
            layout.Paths,
            host,
            groups,
            gameRoots,
            2,
            Version,
            ModuleContract.Version.ToString(),
            "gen-1",
            "Permissive").Should().BeTrue();
        store.TryRead(out snapshot, out error).Should().BeTrue(error);
        snapshot!.Generation.Should().Be(2);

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
            Directory.Exists(CommandSurfaceReadModelStore.ForPaths(layout.Paths).Root)
                .Should().BeFalse("a passive help miss must not write a snapshot");

            var store = CommandSurfaceReadModelStore.ForPaths(layout.Paths);
            Directory.CreateDirectory(store.Root);
            File.WriteAllText(store.SnapshotPath, "{ corrupt");
            var before = File.ReadAllBytes(store.SnapshotPath);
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
            File.ReadAllBytes(store.SnapshotPath).Should().Equal(before);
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
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            SurfaceFixture.TestPlugin.Id,
            new SurfaceFixture.TestPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();
        ReCliGroup[] groups = [new("tool", "Tool commands", 10)];
        var gameRoots = new HashSet<string>(StringComparer.Ordinal);
        CommandSurfaceReadModelCapture.Publish(
            layout.Paths,
            host,
            groups,
            gameRoots,
            1,
            Version,
            ModuleContract.Version.ToString(),
            null,
            "Permissive").Should().BeTrue();

        foreach (var args in new[]
        {
            new[] { "status" },
            new[] { "module", "list" },
            new[] { "echo", "--", "--help" },
            new[] { "echo", "--", "-h" },
        })
        {
            var remaining = CliArguments.Scan(args).Remaining.Select(token => token.Text).ToArray();
            (await PassiveCliRead.TryRunHelpAsync(args, remaining, layout.Paths, Version))
                .Should().BeNull(string.Join(' ', args));
        }

        var store = CommandSurfaceReadModelStore.ForPaths(layout.Paths);
        store.TryRead(out var snapshot, out var error).Should().BeTrue(error);
        var local = new CommandSurfaceSnapshot(
            CommandSurfaceReadModelStore.CurrentSchemaVersion,
            "test",
            "user",
            1,
            DateTimeOffset.UtcNow,
            new CommandSurfaceValidationContext("1.2.3", "4", null, null),
            new CommandSurfaceRoots([], 0),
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
            PassiveCliRead.MayRequestHelp(remaining).Should().BeTrue(
                string.Join(' ', args));
            var exit = await PassiveCliRead.TryRunHelpAsync(args, remaining, paths, Version);
            return exit ?? throw new InvalidOperationException(
                $"Help request '{string.Join(' ', args)}' was not handled.");
        });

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
