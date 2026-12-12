using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;

namespace Re.Cli.Tests;

/// <summary>The HTTP cache is the offline fallback. A fetched document may replace it only after
/// the loader's own signature and parse verification accepts it, and a child registry that does
/// not match the signed index digest is refetched before it is skipped.</summary>
public sealed class ModuleRegistryCacheTests
{
    [Fact]
    public async Task InvalidFetchedRegistry_LeavesTheLastKnownGoodCacheUntouched()
    {
        using var fixture = new HttpRegistryFixture();
        const string source = "https://example.invalid/registry.json";
        var knownGood = fixture.SignedRegistry("Known good");
        fixture.Handler.Respond(source, knownGood);

        var accepted = await fixture.Loader.LoadAsync(source, refresh: true, CancellationToken.None);

        accepted.Error.Should().BeNull();
        accepted.Registry.Should().NotBeNull();
        var cacheFile = fixture.CacheFile(source);
        File.ReadAllText(cacheFile).Should().Be(knownGood);

        var document = JsonSerializer.Deserialize<ModuleRegistryDocument>(knownGood)!;
        var signature = Convert.FromBase64String(document.Signature!);
        signature[0] ^= 0xFF;
        fixture.Handler.Respond(
            source,
            JsonSerializer.Serialize(document with
            {
                Signature = Convert.ToBase64String(signature),
            }));

        var rejected = await fixture.Loader.LoadAsync(source, refresh: true, CancellationToken.None);

        rejected.Registry.Should().BeNull();
        rejected.Error.Should().Contain("signature");
        File.ReadAllText(cacheFile).Should().Be(
            knownGood,
            "a document that fails verification must not displace the last known-good cache");

        fixture.Handler.Fail(source, new HttpRequestException("offline"));
        var offline = await fixture.Loader.LoadAsync(source, refresh: true, CancellationToken.None);

        offline.Error.Should().BeNull();
        offline.Registry.Should().NotBeNull();
        offline.Warning.Should().Contain("Using the cached registry");
        File.ReadAllText(cacheFile).Should().Be(knownGood);
    }

    [Fact]
    public async Task InvalidFetchedIndex_LeavesTheLastKnownGoodIndexCacheUntouched()
    {
        using var fixture = new HttpRegistryFixture();
        const string indexUrl = "https://example.invalid/index.json";
        const string childUrl = "https://example.invalid/child/registry.json";
        var child = fixture.SignedRegistry("Child good");
        var index = fixture.SignedIndex(
            childUrl,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(child))));
        fixture.Handler.Respond(indexUrl, index);
        fixture.Handler.Respond(childUrl, child);

        var accepted = await fixture.Loader.LoadAsync(indexUrl, refresh: true, CancellationToken.None);

        accepted.Error.Should().BeNull();
        accepted.Registry.Should().NotBeNull();
        var cacheFile = fixture.CacheFile(indexUrl);
        File.ReadAllText(cacheFile).Should().Be(index);

        var document = JsonSerializer.Deserialize<ModuleRegistryIndexDocument>(index)!;
        var signature = Convert.FromBase64String(document.Signature!);
        signature[0] ^= 0xFF;
        fixture.Handler.Respond(
            indexUrl,
            JsonSerializer.Serialize(document with
            {
                Signature = Convert.ToBase64String(signature),
            }));

        var rejected = await fixture.Loader.LoadAsync(indexUrl, refresh: true, CancellationToken.None);

        rejected.Registry.Should().BeNull();
        rejected.Error.Should().Contain("signature");
        File.ReadAllText(cacheFile).Should().Be(
            index,
            "an invalid index must not displace the last known-good cache");
    }

    [Fact]
    public async Task ChildRegistryDigestMismatch_RefetchesOnceAndUsesTheMatchingDocument()
    {
        using var fixture = new HttpRegistryFixture();
        const string indexUrl = "https://example.invalid/index.json";
        const string childUrl = "https://example.invalid/child/registry.json";
        var knownGoodChild = fixture.SignedRegistry("Child good");
        var staleChild = fixture.SignedRegistry("Child stale");
        var index = fixture.SignedIndex(
            childUrl,
            Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(knownGoodChild))));

        // A fresh cache written before the index was updated: both documents look fresh, but the
        // cached child no longer matches the digest in the newly signed index.
        fixture.WriteCache(indexUrl, index);
        fixture.WriteCache(childUrl, staleChild);

        var childFetches = 0;
        fixture.Handler.Respond(indexUrl, index);
        fixture.Handler.Respond(childUrl, () =>
        {
            childFetches++;
            return HttpRegistryFixture.JsonResponse(knownGoodChild);
        });

        var loaded = await fixture.Loader.LoadAsync(indexUrl, refresh: false, CancellationToken.None);

        loaded.Error.Should().BeNull();
        loaded.Registry.Should().NotBeNull();
        loaded.Registry!.Document.Name.Should().Be("Child good");
        childFetches.Should().Be(1, "a stale cached child is refetched exactly once");
        fixture.Handler.Requests.Should().Equal(childUrl);
        File.ReadAllText(fixture.CacheFile(childUrl)).Should().Be(
            knownGoodChild,
            "the refetched document replaces the stale cache once its digest matches");
    }

    [Fact]
    public async Task TruncatedRegistryBody_IsRejected()
    {
        using var fixture = new HttpRegistryFixture();
        const string source = "https://example.invalid/registry.json";
        var knownGood = fixture.SignedRegistry("Known good");
        fixture.Handler.Respond(
            source,
            () => HttpRegistryFixture.TruncatedResponse(
                knownGood,
                Encoding.UTF8.GetByteCount(knownGood) + 64));

        var loaded = await fixture.Loader.LoadAsync(source, refresh: true, CancellationToken.None);

        loaded.Registry.Should().BeNull();
        loaded.Error.Should().Contain("truncated body");
        File.Exists(fixture.CacheFile(source)).Should().BeFalse(
            "a truncated body never reaches the cache");
    }

    private sealed class HttpRegistryFixture : IDisposable
    {
        public HttpRegistryFixture()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "rook-registry-cache-tests",
                Guid.NewGuid().ToString("N"));
            var data = Path.Combine(Root, "data");
            var config = Path.Combine(Root, "config");
            var cache = Path.Combine(Root, "cache");
            var modules = Path.Combine(Root, "modules");
            Directory.CreateDirectory(modules);
            Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            KeyPath = Path.Combine(Root, "registry-public.pem");
            File.WriteAllText(KeyPath, Key.ExportSubjectPublicKeyInfoPem());

            var services = new ModuleServices();
            services.Provide(new ProductPaths(data, config, cache));
            CacheRoot = ModuleRegistryLoader.CacheRootFor(services);
            Directory.CreateDirectory(CacheRoot);
            Client = new HttpClient(Handler);
            Loader = new ModuleRegistryLoader(
                new ModuleDeployment(
                    modules,
                    new ModuleTrustPolicy(ModuleTrustMode.Pinned, KeyPath)),
                services,
                Client);
        }

        public string Root { get; }

        public ECDsa Key { get; }

        public string KeyPath { get; }

        public string CacheRoot { get; }

        public ScriptedHandler Handler { get; } = new();

        public HttpClient Client { get; }

        public ModuleRegistryLoader Loader { get; }

        public string SignedRegistry(string name)
        {
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRegistryDocument(
                Name: name,
                IssuedAt: now,
                ExpiresAt: now.AddDays(30));
            return JsonSerializer.Serialize(document with
            {
                Signature = Convert.ToBase64String(Key.SignData(
                    document.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            });
        }

        public string SignedIndex(string registryUrl, string registrySha256)
        {
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRegistryIndexDocument(
                Name: "Test index",
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Registries:
                [
                    new ModuleRegistryIndexEntry(
                        "child",
                        "Child registry",
                        registryUrl,
                        "Test publisher",
                        Sha256: registrySha256),
                ]);
            return JsonSerializer.Serialize(document with
            {
                Signature = Convert.ToBase64String(Key.SignData(
                    document.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            });
        }

        public string CacheFile(string url) =>
            Path.Combine(
                CacheRoot,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url))) + ".json");

        public void WriteCache(string url, string json)
        {
            var file = CacheFile(url);
            File.WriteAllText(file, json);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        }

        public static HttpResponseMessage JsonResponse(string json) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };

        public static HttpResponseMessage TruncatedResponse(string json, long declaredBytes)
        {
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            content.Headers.ContentLength = declaredBytes;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        public void Dispose()
        {
            Client.Dispose();
            Key.Dispose();
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> responses =
            new(StringComparer.Ordinal);

        public List<string> Requests { get; } = [];

        public void Respond(string url, string json) =>
            responses[url] = () => HttpRegistryFixture.JsonResponse(json);

        public void Respond(string url, Func<HttpResponseMessage> response) =>
            responses[url] = response;

        public void Fail(string url, Exception error) =>
            responses[url] = () => throw error;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            if (!responses.TryGetValue(url, out var response))
            {
                return Task.FromException<HttpResponseMessage>(
                    new HttpRequestException($"No scripted response for '{url}'."));
            }

            try
            {
                return Task.FromResult(response());
            }
            catch (Exception exception)
            {
                return Task.FromException<HttpResponseMessage>(exception);
            }
        }
    }
}
