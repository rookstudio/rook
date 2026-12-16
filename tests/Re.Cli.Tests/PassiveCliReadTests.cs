using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.App;
using Re.Modules;
using Re.Modules.Management;
using Re.Module.Sdk;
using Re.Platform.Local;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class PassiveCliReadTests
{
    private const string Version = "test-version";

    [Fact]
    public void TrustModeReadModelRoundTripsAndFallsBackUntilPublished()
    {
        var root = Directory.CreateTempSubdirectory("rook-passive-model-").FullName;
        try
        {
            var paths = new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache"),
                Path.Combine(root, "run"));
            PassiveCliRead.CanReadWithoutStore(paths).Should().BeTrue(
                "a fresh profile has no product store to consult");

            Directory.CreateDirectory(Path.GetDirectoryName(paths.Store)!);
            File.WriteAllText(paths.Store, "existing");
            PassiveCliRead.CanReadWithoutStore(paths).Should().BeFalse(
                "an existing store without a read model uses the active fallback once");
            ProductSettingsReadModel.HasReadableModel(paths).Should().BeFalse();

            ProductSettingsReadModel.WriteTrustMode(paths, "pinned");
            ProductSettingsReadModel.TryReadTrustMode(paths, out var mode).Should().BeTrue();
            mode.Should().Be("pinned");
            PassiveCliRead.CanReadWithoutStore(paths).Should().BeTrue();

            ProductSettingsReadModel.WriteTrustMode(paths, null);
            ProductSettingsReadModel.TryReadTrustMode(paths, out mode).Should().BeTrue();
            mode.Should().BeNull();
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void MatchesModuleListAndShowWithGlobalOrLocalSwitches()
    {
        PassiveCliRead.Matches(["module", "list"]).Should().BeTrue();
        PassiveCliRead.Matches(["--json", "module", "list", "--details"]).Should().BeTrue();
        PassiveCliRead.Matches(["--no-color", "module", "show", "accounts"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "audit"]).Should().BeTrue();
        PassiveCliRead.Matches(["--json", "cache", "status"]).Should().BeTrue();
        PassiveCliRead.MatchesCacheStatus(["--json", "cache", "status"]).Should().BeTrue();
        PassiveCliRead.MatchesCacheStatus(["cache", "refresh"]).Should().BeFalse();
    }

    [Fact]
    public void MatchesModuleSchemaIncludingOutputOption()
    {
        PassiveCliRead.Matches(["module", "schema"]).Should().BeTrue();
        PassiveCliRead.Matches(["--json", "module", "schema"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "schema", "--output", "module.schema.json"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "schema", "--output=module.schema.json"]).Should().BeTrue();
        PassiveCliRead.Matches(["module", "schema", "--output", "out/schema.json", "--json"])
            .Should().BeTrue();
        PassiveCliRead.MatchesModuleSchema(["--no-color", "module", "schema", "--output", "schema.json"])
            .Should().BeTrue();
        PassiveCliRead.MatchesModuleSchema(["module", "show", "accounts"]).Should().BeFalse();
        PassiveCliRead.MatchesModuleSchema(["cache", "status"]).Should().BeFalse();
    }

    [Fact]
    public void MatchesCompletionShellScriptsButNotCompletionComplete()
    {
        foreach (var shell in new[] { "bash", "zsh", "fish", "powershell" })
        {
            PassiveCliRead.Matches(["completion", shell]).Should().BeTrue();
            PassiveCliRead.Matches(["--json", "completion", shell]).Should().BeTrue();
            PassiveCliRead.MatchesCompletionScript(
                ["completion", shell, "--frontend", "rl-complete", "--cache", "/tmp/completion.json"])
                .Should().BeTrue();
            PassiveCliRead.Matches(["completion", shell, "--help"]).Should().BeFalse();
            PassiveCliRead.Matches(["completion", shell, "-h"]).Should().BeFalse();
            PassiveCliRead.Matches(["completion", shell, "--version"]).Should().BeFalse();
        }

        PassiveCliRead.Matches(["completion", "complete", "rl "]).Should().BeFalse();
        PassiveCliRead.Matches(["completion"]).Should().BeFalse();
        PassiveCliRead.MatchesCompletionScript(["cache", "status"]).Should().BeFalse();
    }

    [Fact]
    public void DoesNotInterceptHelpVersionOrOtherSurfaces()
    {
        PassiveCliRead.Matches(["module", "list", "--help"]).Should().BeFalse(
            "help must render the full command manual");
        PassiveCliRead.Matches(["module", "show", "accounts", "--version"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "--help"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "-h"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "--version"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "schema", "extra"]).Should().BeFalse();
        PassiveCliRead.Matches(["module", "verify"]).Should().BeFalse();
        PassiveCliRead.Matches(["completion", "complete", "rl "]).Should().BeFalse();
        PassiveCliRead.Matches(["status"]).Should().BeFalse();
        PassiveCliRead.Matches(["--", "module", "list"]).Should().BeFalse();
        PassiveCliRead.Matches([]).Should().BeFalse();
    }

    [Fact]
    public async Task ModuleSchemaPassivelyMatchesActiveOutputWithoutStoreOrCatalog()
    {
        using var layout = new Layout();
        string[] args = ["--json", "module", "schema"];

        var passive = await RunPassiveAsync(layout.Paths, args);
        passive.Exit.Should().Be(0, passive.Error);
        passive.Error.Should().BeEmpty();
        AssertNoProductState(layout);

        using (var document = JsonDocument.Parse(passive.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("payloadType").GetString().Should().Be(nameof(ModuleSchemaView));
            var payload = data.GetProperty("payload");
            payload.GetProperty("manifestSchemaVersion").GetInt32()
                .Should().Be(ModuleManifest.CurrentSchemaVersion);
            payload.GetProperty("minimumManifestSchemaVersion").GetInt32()
                .Should().Be(ModuleManifest.MinimumSchemaVersion);
            payload.GetProperty("dialect").GetString().Should().Be(ModuleManifestSchema.Dialect);
            payload.GetProperty("path").GetString().Should().BeEmpty();
            payload.GetProperty("schema").GetString().Should().Be(ModuleManifestSchema.Text);
        }

        var active = await RunActiveAsync(layout.Paths, args);
        active.Exit.Should().Be(0, active.Error);
        passive.Output.Should().Be(active.Output);
        passive.Error.Should().Be(active.Error);
    }

    [Fact]
    public async Task ModuleSchemaPlainOutputMatchesActiveCommand()
    {
        using var layout = new Layout();
        string[] args = ["module", "schema"];

        var passive = await RunPassiveAsync(layout.Paths, args);
        passive.Exit.Should().Be(0, passive.Error);
        passive.Error.Should().BeEmpty();
        AssertNoProductState(layout);

        var active = await RunActiveAsync(layout.Paths, args);
        active.Exit.Should().Be(0, active.Error);
        passive.Output.Should().Be(active.Output);
        passive.Error.Should().Be(active.Error);
        passive.Output.Should().Contain("$schema");
    }

    [Fact]
    public async Task ModuleSchemaOutputWritesTheExactDocumentWithoutProductState()
    {
        using var layout = new Layout();
        var outputPath = Path.Combine(layout.Root, "schema-out", "module.schema.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        string[] args = ["--json", "module", "schema", "--output", outputPath];

        var passive = await RunPassiveAsync(layout.Paths, args);
        passive.Exit.Should().Be(0, passive.Error);
        passive.Error.Should().BeEmpty();
        File.ReadAllText(outputPath).Should().Be(ModuleManifestSchema.Text);
        using (var document = JsonDocument.Parse(passive.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data").GetProperty("payload");
            payload.GetProperty("path").GetString().Should().Be(Path.GetFullPath(outputPath));
            payload.GetProperty("schema").GetString().Should().Be(ModuleManifestSchema.Text);
        }
        AssertNoProductState(layout);

        var active = await RunActiveAsync(layout.Paths, args);
        active.Exit.Should().Be(0, active.Error);
        passive.Output.Should().Be(active.Output);
        passive.Error.Should().Be(active.Error);
        File.ReadAllText(outputPath).Should().Be(ModuleManifestSchema.Text);
    }

    [Fact]
    public async Task CompletionShellScriptsPassivelyMatchActiveOutputWithoutProductState()
    {
        using var layout = new Layout();
        foreach (var shell in new[] { "bash", "zsh", "fish", "powershell" })
        {
            string[] args = ["completion", shell];
            var passive = await RunPassiveAsync(layout.Paths, args);
            passive.Exit.Should().Be(0, passive.Error);
            passive.Error.Should().BeEmpty();
            AssertNoProductState(layout);

            var active = await RunActiveAsync(layout.Paths, args);
            active.Exit.Should().Be(0, active.Error);
            passive.Output.Should().Be(
                active.Output, $"the {shell} script is rendered from the same program name");
            passive.Error.Should().Be(active.Error);
        }
    }

    private static Task<Captured> RunPassiveAsync(ProductPaths paths, params string[] args) =>
        CaptureAsync(() => PassiveCliRead.RunAsync(args, paths, Version));

    private static Task<Captured> RunActiveAsync(ProductPaths paths, params string[] args) =>
        CaptureAsync(async () =>
        {
            var host = SurfaceFixture.NewHost();
            host.AddPlugin(
                ModuleManagementPlugin.Id,
                new ModuleManagementPlugin(
                    new ModuleDeployment(paths.UserModules, ModuleTrustPolicy.Permissive),
                    new ModuleServices()),
                TrustLevel.Trusted);
            await host.BuildAsync();
            var app = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl",
                Version = Version,
                Parser = CliArguments.ApplicationParser,
            });
            return await app.RunAsync(args);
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

    private static void AssertNoProductState(Layout layout)
    {
        File.Exists(layout.Paths.Store).Should().BeFalse(
            "the passive path must not create product.db");
        Directory.Exists(layout.Paths.Data).Should().BeFalse(
            "the passive path must not create the data or catalog store");
        Directory.Exists(layout.Paths.Config).Should().BeFalse();
        Directory.Exists(layout.Paths.Cache).Should().BeFalse();
    }

    private sealed record Captured(int Exit, string Output, string Error);

    private sealed class Layout : IDisposable
    {
        internal Layout()
        {
            Root = Directory.CreateTempSubdirectory("rook-passive-").FullName;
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
