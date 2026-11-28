using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sharing;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

public sealed class SharingModuleTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-sharing-module-tests", Guid.NewGuid().ToString("n"));

    public SharingModuleTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ConformancePassesAndDeclaresEveryShareCommand()
    {
        var services = Services("conformance");
        services.Provide<IStore>(new InMemoryStore());

        var report = ModuleConformance.Inspect(new SharingModule(), services);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.Commands.Select(command => command.Name)
            .Should().BeEquivalentTo(
            [
                "ShareListCommand",
                "ShareTargetsCommand",
                "ShareShowCommand",
                "ShareCreateCommand",
                "ShareCodeCommand",
                "SharePreviewCommand",
                "ShareImportCommand",
                "ShareUpdateCommand",
                "ShareSyncCommand",
                "SharePublishCommand",
                "ShareRefreshCommand",
                "ShareRemoveCommand",
            ]);
    }

    [Fact]
    public async Task CommandsCreatePreviewImportAndRemoveThroughTheRealSurface()
    {
        await using var owner = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("owner") });
        await using var follower = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("follower") });

        var targets = await follower.RunAsync("--json", "share", "targets");
        targets.Succeeded.Should().BeTrue(targets.StandardError);
        Payload(targets.StandardOutput).GetProperty("targets").GetArrayLength()
            .Should().Be(1);

        var create = await owner.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        create.Succeeded.Should().BeTrue(create.StandardError);
        Payload(create.StandardOutput).GetProperty("name").GetString().Should().Be("Coop");

        var code = await owner.RunAsync("--json", "share", "code", "Coop");
        code.Succeeded.Should().BeTrue(code.StandardError);
        var codePayload = Payload(code.StandardOutput);
        var shareCode = codePayload.GetProperty("code").GetString();
        shareCode.Should().NotBeNull().And.StartWith(ShareCodec.Prefix);

        var preview = await follower.RunAsync("--json", "share", "preview", shareCode!);
        preview.Succeeded.Should().BeTrue(preview.StandardError);
        Payload(preview.StandardOutput).GetProperty("canApply").GetBoolean().Should().BeTrue();

        var imported = await follower.RunAsync(
            "--json", "share", "import", shareCode!,
            "--yes", "--allow-sources", "all");
        imported.Succeeded.Should().BeTrue(imported.StandardError);
        var profile = Payload(imported.StandardOutput).GetProperty("profile");
        profile.GetProperty("role").GetString().Should().Be("followed");
        profile.GetProperty("localTarget").GetString().Should().Be("demo");

        var sync = await follower.RunAsync("--json", "share", "sync", "--check");
        sync.Succeeded.Should().BeTrue(sync.StandardError);
        Payload(sync.StandardOutput).GetProperty("items")[0]
            .GetProperty("status").GetString().Should().Be(ShareStatuses.Pinned);

        var remove = await follower.RunAsync("--json", "share", "remove", "Coop", "--yes");
        remove.Succeeded.Should().BeTrue(remove.StandardError);
        var list = await follower.RunAsync("--json", "share", "list");
        list.Succeeded.Should().BeTrue(list.StandardError);
        Payload(list.StandardOutput).GetProperty("profiles").GetArrayLength().Should().Be(0);
    }

    private ModuleServices Services(string name)
    {
        var registry = new ShareGameRegistry();
        registry.Add(new FakeShareGame());
        var services = new ModuleServices();
        services.Provide(registry);
        services.Provide(new ProductPaths(
            Path.Combine(_root, name, "data"),
            Path.Combine(_root, name, "config"),
            Path.Combine(_root, name, "cache")));
        services.Provide(new HttpClient(new NoNetworkHandler()));
        services.Provide(new ModuleOptions(false, null,
            new Dictionary<string, string>(StringComparer.Ordinal)));
        return services;
    }

    private static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output);
        return document.RootElement.GetProperty("data").GetProperty("payload").Clone();
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway));
    }
}
