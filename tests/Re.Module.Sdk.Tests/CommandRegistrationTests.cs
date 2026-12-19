using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Sdk.Tests;

/// <summary>Assembly scanning must register every attributed command for the plugin's service and
/// leave another plugin's commands alone. The [Command] attribute stays the one route source.</summary>
public sealed class CommandRegistrationTests
{
    [Fact]
    public void RegistersOnlyCommandsForTheRequestedService()
    {
        var report = ModuleConformance.Inspect(new ScannedModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.Commands.Should().BeEquivalentTo([typeof(ScanOneCommand), typeof(ScanTwoCommand)]);
        report.Commands.Should().NotContain(typeof(OtherCommand));
    }

    private sealed class ScannedModule : ILauncherModule
    {
        public string Id => "scanned";

        public IReadOnlyList<ModuleCommandGroup> Groups => [new("scan", "Scanned commands")];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("scanned"), new ScannedPlugin());
    }

    private sealed class ScannedPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommandsFromAssembly(
                typeof(ScannedModule).Assembly, typeof(IScannedService));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private interface IScannedService : IProductOperations;

    private interface IOtherService : IProductOperations;

    private sealed record ScanInput(
        [property: Argument("value")] string Value);

    [Command("re.product/scan.one", Summary = "First scanned command")]
    private sealed class ScanOneCommand(IScannedService service)
        : ProductCommand<IScannedService, ScanInput>(service, "scan.one");

    [Command("re.product/scan.two", Summary = "Second scanned command")]
    private sealed class ScanTwoCommand(IScannedService service)
        : ProductCommand<IScannedService, ScanInput>(service, "scan.two");

    [Command("re.product/other.one", Summary = "Another plugin's command")]
    private sealed class OtherCommand(IOtherService service)
        : ProductCommand<IOtherService, ScanInput>(service, "other.one");
}
