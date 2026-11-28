using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>The external sample must compile against one SDK reference and pass the same shape
/// checks a CI gate runs before a module is admitted.</summary>
public sealed class ModuleConformanceTests
{
    [Fact]
    public void ExternalSampleRegistersItsDeclaredCommand()
    {
        var report = ModuleConformance.Inspect(new ExternalModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(i => i.Message)));
        report.ModuleId.Should().Be("external-sample");
        report.Commands.Should().ContainSingle()
            .Which.Name.Should().Be(nameof(HelloCommand));
    }

    [Fact]
    public void ModuleContractTypesLiveInTheSdkAssembly()
    {
        typeof(ILauncherModule).Assembly.GetName().Name.Should().Be("Re.Module.Sdk");
        typeof(IModuleBuilder).Assembly.GetName().Name.Should().Be("Re.Module.Sdk");
        typeof(ModuleCommandGroup).Assembly.GetName().Name.Should().Be("Re.Module.Sdk");
        typeof(ModuleServices).Assembly.GetName().Name.Should().Be("Re.Module.Sdk");
        typeof(LauncherModuleContractAttribute).Assembly.GetName().Name.Should().Be("Re.Module.Sdk");
        ModuleContract.Version.Should().Be(3);
    }

    [Fact]
    public void ExternalSampleLoadsThroughTheRealModuleLoader()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sdk-load-tests", Guid.NewGuid().ToString("n"));
        var module = Path.Combine(root, "external-sample");
        try
        {
            Directory.CreateDirectory(module);
            var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(module, Path.GetFileName(file)));

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be("external-sample");
            loaded.Plugins.Should().ContainSingle();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DuplicatePluginIdsAndUndeclaredRootsAreReported()
    {
        var report = ModuleConformance.Inspect(new BadModule());

        report.IsValid.Should().BeFalse();
        report.Issues.Select(issue => issue.Code).Should().Contain(
            "plugin.duplicate", "command.root-undeclared");
    }

    [Fact]
    public void GameModuleWithoutReadinessOrLauncherGameIsReported()
    {
        var game = ModuleConformance.Inspect(new NoPresenceModule(), kind: ModuleKind.Game);
        game.Issues.Select(issue => issue.Code).Should().Contain("game.no-presence");

        var extension = ModuleConformance.Inspect(new NoPresenceModule());
        extension.Issues.Select(issue => issue.Code).Should().NotContain("game.no-presence");
        extension.IsValid.Should().BeTrue();
    }

    [Fact]
    public void GameManifestWithoutPresenceIsDiagnosedButStillLoads()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sdk-load-tests", Guid.NewGuid().ToString("n"));
        var module = Path.Combine(root, "external-sample");
        try
        {
            Directory.CreateDirectory(module);
            var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(module, Path.GetFileName(file)));
            var manifestPath = Path.Combine(module, "module.json");
            File.WriteAllText(
                manifestPath,
                File.ReadAllText(manifestPath).Replace(
                    "\"schemaVersion\": 2,",
                    "\"schemaVersion\": 2,\n  \"kind\": \"game\","));

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Errors.Should().Contain(error =>
                error.Contains("declares kind 'game'", StringComparison.Ordinal)
                && error.Contains("readiness", StringComparison.Ordinal));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be("external-sample");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class NoPresenceModule : ILauncherModule
    {
        public string Id => "no-presence";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Register(IModuleBuilder builder)
        {
        }
    }

    private sealed class BadModule : ILauncherModule
    {
        public string Id => "bad";

        public IReadOnlyList<ModuleCommandGroup> Groups => [new("good", "declared root")];

        public void Register(IModuleBuilder builder)
        {
            var id = new PluginId("re.sample.bad");
            builder.AddPlugin(id, new BadPlugin());
            builder.AddPlugin(id, new BadPlugin());
        }
    }

    private sealed class BadPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<BadCommand, BadInput, ProductCommandResult>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Command("re.product/other.hello")]
    private sealed class BadCommand : ICommand<BadInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            BadInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("ok", "yes"));
    }

    private sealed record BadInput;
}
