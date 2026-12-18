using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules.Management;
using Re.Platform.Local;

namespace Re.Modules.Tests;

public sealed class ModuleRegistryCancellationTests
{
    [Fact]
    public async Task Cancelled_refresh_propagates_instead_of_returning_the_cached_registry()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-registry-cancel-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var data = Path.Combine(root, "data");
            var config = Path.Combine(root, "config");
            var cache = Path.Combine(root, "cache");
            var modules = Path.Combine(root, "modules");
            Directory.CreateDirectory(modules);
            var services = new ModuleServices();
            services.Provide(new ProductPaths(data, config, cache));
            var cacheRoot = ModuleRegistryLoader.CacheRootFor(services);
            Directory.CreateDirectory(cacheRoot);

            const string source = "https://example.invalid/registry.json";
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRegistryDocument(
                Name: "Cached Registry",
                IssuedAt: now.AddHours(-1),
                ExpiresAt: now.AddDays(1));
            var cacheFile = Path.Combine(
                cacheRoot,
                Convert.ToHexStringLower(
                    SHA256.HashData(Encoding.UTF8.GetBytes(source))) + ".json");
            File.WriteAllText(
                cacheFile,
                JsonSerializer.Serialize(document, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

            using var handler = new BlockingHandler();
            using var http = new HttpClient(handler);
            var loader = new ModuleRegistryLoader(
                new ModuleDeployment(modules, ModuleTrustPolicy.Permissive),
                services,
                http);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

            var refresh = () => loader.LoadAsync(source, refresh: true, cts.Token);

            await refresh.Should().ThrowAsync<OperationCanceledException>();
            handler.Cancelled.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public bool Cancelled { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
            throw new InvalidOperationException("The blocking handler resumed without cancellation.");
        }
    }
}
