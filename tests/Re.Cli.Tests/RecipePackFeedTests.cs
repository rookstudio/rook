using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.App;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.Tests;

/// <summary>The signed pack-feed installer is failure-atomic: the exact index bytes are verified
/// before parsing, every pack digest and revocation is checked before the swap, and any failure
/// leaves the previous feed live with no staging or backup tree behind.</summary>
public sealed class RecipePackFeedTests
{
    [Fact]
    public async Task Local_feed_installs_the_exact_signed_documents()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        var feed = WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var data = Path.Combine(root.Path, "data");

        var result = await RecipePackFeedInstaller.InstallAsync(
            source,
            data,
            new TestAdmission(key),
            new HttpClient(new FeedHandler()),
            CancellationToken.None);

        var installed = Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName);
        result.Directory.Should().Be(installed);
        result.Packs.Should().ContainSingle().Which.Id.Should().Be("alpha");
        File.ReadAllBytes(Path.Combine(installed, "index.json")).Should().Equal(feed.IndexBytes);
        File.ReadAllBytes(Path.Combine(installed, "index.sig")).Should().Equal(feed.SignatureBytes);
        File.ReadAllBytes(Path.Combine(installed, "alpha.json"))
            .Should().Equal(Encoding.UTF8.GetBytes("alpha"));
        NoFeedWorkDirectories(data);
    }

    [Fact]
    public async Task Empty_source_is_a_named_refusal()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var data = Path.Combine(root.Path, "data");

        var act = () => RecipePackFeedInstaller.InstallAsync(
            " ",
            data,
            new TestAdmission(key),
            new HttpClient(new FeedHandler()),
            CancellationToken.None);

        var exception = await act.Should().ThrowAsync<RecipePackFeedException>();
        exception.Which.Code.Should().Be("pack-feed.source-invalid");
    }

    [Fact]
    public async Task Https_feed_installs_and_bounds_every_request_to_the_declared_files()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var staged = Path.Combine(root.Path, "source");
        var feed = WriteFeed(staged, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        const string baseUrl = "https://feeds.test/recipe-packs";
        var responses = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"{baseUrl}/index.json"] = feed.IndexBytes,
            [$"{baseUrl}/index.sig"] = feed.SignatureBytes,
            [$"{baseUrl}/alpha.json"] = Encoding.UTF8.GetBytes("alpha"),
        };
        var handler = new FeedHandler(responses);
        using var http = new HttpClient(handler);
        var data = Path.Combine(root.Path, "data");

        await RecipePackFeedInstaller.InstallAsync(
            baseUrl,
            data,
            new TestAdmission(key),
            http,
            CancellationToken.None);

        File.ReadAllBytes(Path.Combine(data, "recipe-packs", "alpha.json"))
            .Should().Equal(Encoding.UTF8.GetBytes("alpha"));
        handler.Requests.Should().Contain(new Uri($"{baseUrl}/index.json"));
        handler.Requests.Should().Contain(new Uri($"{baseUrl}/index.sig"));
        handler.Requests.Should().OnlyContain(uri => uri.Host == "feeds.test");
        NoFeedWorkDirectories(data);
    }

    [Fact]
    public async Task Valid_install_replaces_the_previous_feed()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        var feed = WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);

        await RecipePackFeedInstaller.InstallAsync(
            source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
            CancellationToken.None);

        var live = Path.Combine(data, "recipe-packs");
        File.ReadAllBytes(Path.Combine(live, "index.json")).Should().Equal(feed.IndexBytes);
        File.Exists(Path.Combine(live, "old.json")).Should().BeFalse();
        NoFeedWorkDirectories(data);
    }

    [Fact]
    public async Task Tampered_index_signature_keeps_the_previous_feed()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        File.AppendAllText(Path.Combine(source, "index.json"), " ");
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.signature-invalid");
        AssertOldFeed(data);
    }

    [Fact]
    public async Task Tampered_pack_digest_keeps_the_previous_feed()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        File.WriteAllText(Path.Combine(source, "alpha.json"), "tampered");
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.digest-mismatch");
        AssertOldFeed(data);
    }

    [Fact]
    public async Task Unsafe_pack_file_name_is_refused_before_any_read()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        Directory.CreateDirectory(source);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("{}")));
        WriteSignedIndex(
            source,
            key,
            $$"""
            {"schema":1,"packs":[{"id":"alpha","version":"1.0.0","sha256":"{{digest}}","file":"../escape.json"}]}
            """);
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.index-invalid");
        AssertOldFeed(data);
        File.Exists(Path.Combine(root.Path, "escape.json")).Should().BeFalse();
    }

    [Fact]
    public async Task Extra_local_file_is_refused()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        File.WriteAllText(Path.Combine(source, "unlisted.json"), "{}");
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.extra-file");
        AssertOldFeed(data);
    }

    [Fact]
    public async Task Duplicate_pack_file_is_refused()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        Directory.CreateDirectory(source);
        var one = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("one")));
        var two = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("two")));
        WriteSignedIndex(
            source,
            key,
            $$"""
            {"schema":1,"packs":[
              {"id":"alpha","version":"1.0.0","sha256":"{{one}}","file":"same.json"},
              {"id":"beta","version":"1.0.0","sha256":"{{two}}","file":"SAME.json"}]}
            """);
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.index-invalid");
        AssertOldFeed(data);
    }

    [Fact]
    public async Task Symlinked_destination_is_refused_on_linux()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var data = Path.Combine(root.Path, "data");
        Directory.CreateDirectory(data);
        var outside = Path.Combine(root.Path, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "index.json"), "outside");
        var destination = Path.Combine(data, "recipe-packs");
        Directory.CreateSymbolicLink(destination, outside);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.destination-linked");
        File.ReadAllText(Path.Combine(outside, "index.json")).Should().Be("outside");
        new DirectoryInfo(destination).LinkTarget.Should().Be(outside);
        NoFeedWorkDirectories(data);
    }

    [Fact]
    public async Task Redirect_loop_is_refused_and_keeps_the_previous_feed()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);
        var handler = new LoopHandler();
        using var http = new HttpClient(handler);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                "https://feeds.test/recipe-packs/",
                data,
                new TestAdmission(key),
                http,
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.fetch-failed");
        handler.Requests.Should().Be(4);
        AssertOldFeed(data);
    }

    [Fact]
    public async Task Offline_failure_keeps_the_previous_feed_and_leaves_no_staging()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);
        var handler = new FeedHandler { Offline = true };
        using var http = new HttpClient(handler);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                "https://feeds.test/recipe-packs/",
                data,
                new TestAdmission(key),
                http,
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.fetch-failed");
        AssertOldFeed(data);
    }

    [Fact]
    public async Task Unavailable_revocation_keeps_the_previous_feed()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var data = Path.Combine(root.Path, "data");
        SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source,
                data,
                new TestAdmission(key, "no pack revocation list is configured"),
                new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.revoked");
        AssertOldFeed(data);
    }

    [Fact]
    public async Task Command_previews_then_installs_and_is_listed_on_the_feed_root()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        var feed = WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var paths = NewPaths(root.Path);
        using var http = new HttpClient(new FeedHandler());
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (RecipeFeedProductPlugin.Id,
                new RecipeFeedProductPlugin(paths, new TestAdmission(key), http),
                TrustLevel.Trusted));

        var feedCommand = ReCliApplication.Surface(harness.Host).Commands
            .Single(command => command.CommandId.Value == "re.product/feed.install");
        feedCommand.Path.Should().Equal("feed", "install");

        var preview = await harness.RunAsync(["feed", "install", "--from", source]);
        preview.Exit.Should().Be(0);
        Directory.Exists(Path.Combine(paths.Data, "recipe-packs")).Should().BeFalse();

        var installed = await harness.RunAsync(["feed", "install", "--from", source, "--yes"]);
        installed.Exit.Should().Be(0);
        var live = Path.Combine(paths.Data, "recipe-packs");
        File.ReadAllBytes(Path.Combine(live, "index.json")).Should().Equal(feed.IndexBytes);
        File.Exists(Path.Combine(live, "alpha.json")).Should().BeTrue();
    }

    [Fact]
    public async Task Command_installs_from_an_https_directory()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var staged = Path.Combine(root.Path, "source");
        var feed = WriteFeed(staged, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        const string baseUrl = "https://feeds.test/recipe-packs";
        var responses = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"{baseUrl}/index.json"] = feed.IndexBytes,
            [$"{baseUrl}/index.sig"] = feed.SignatureBytes,
            [$"{baseUrl}/alpha.json"] = Encoding.UTF8.GetBytes("alpha"),
        };
        var handler = new FeedHandler(responses);
        var paths = NewPaths(root.Path);
        using var http = new HttpClient(handler);
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (RecipeFeedProductPlugin.Id,
                new RecipeFeedProductPlugin(paths, new TestAdmission(key), http),
                TrustLevel.Trusted));

        var captured = await harness.RunAsync(
            ["feed", "install", "--from", baseUrl, "--yes"]);

        captured.Exit.Should().Be(0);
        File.ReadAllBytes(Path.Combine(paths.Data, "recipe-packs", "index.json"))
            .Should().Equal(feed.IndexBytes);
        handler.Requests.Should().Contain(new Uri($"{baseUrl}/index.json"));
    }

    [Fact]
    public async Task Command_refuses_without_admission_instead_of_fetching()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var paths = NewPaths(root.Path);
        var handler = new FeedHandler();
        using var http = new HttpClient(handler);
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (RecipeFeedProductPlugin.Id,
                new RecipeFeedProductPlugin(paths, null, http),
                TrustLevel.Trusted));

        var captured = await harness.RunAsync(
            ["feed", "install", "--from", source, "--yes"]);

        captured.Exit.Should().Be(1);
        (captured.Written + captured.Error).Should().Contain("no pack admission verifier");
        handler.Requests.Should().BeEmpty();
        Directory.Exists(Path.Combine(paths.Data, "recipe-packs")).Should().BeFalse();
    }

    [Fact]
    public async Task Command_refuses_when_revocation_is_unavailable()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var paths = NewPaths(root.Path);
        using var http = new HttpClient(new FeedHandler());
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (RecipeFeedProductPlugin.Id,
                new RecipeFeedProductPlugin(
                    paths,
                    new TestAdmission(key, "no pack revocation list is configured"),
                    http),
                TrustLevel.Trusted));

        var captured = await harness.RunAsync(["feed", "install", "--from", source, "--yes"]);

        captured.Exit.Should().Be(1);
        (captured.Written + captured.Error).Should().Contain("revocation");
        Directory.Exists(Path.Combine(paths.Data, "recipe-packs")).Should().BeFalse();
    }

    private static ProductPaths NewPaths(string root) => new(
        Path.Combine(root, "data-home"),
        Path.Combine(root, "config-home"),
        Path.Combine(root, "cache-home"));

    private static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static PackSpec Pack(string id, string version, string file, string content) =>
        new(id, version, file, Encoding.UTF8.GetBytes(content));

    private static Feed WriteFeed(string directory, ECDsa key, params PackSpec[] packs)
    {
        Directory.CreateDirectory(directory);
        var entries = packs.Select(pack => new
        {
            id = pack.Id,
            version = pack.Version,
            sha256 = Convert.ToHexStringLower(SHA256.HashData(pack.Bytes)),
            file = pack.File,
        }).ToArray();
        var indexBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            schema = 1,
            packs = entries,
        }));
        var signature = key.SignData(
            indexBytes,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        File.WriteAllBytes(Path.Combine(directory, "index.json"), indexBytes);
        File.WriteAllBytes(
            Path.Combine(directory, "index.sig"),
            Encoding.UTF8.GetBytes(Convert.ToBase64String(signature)));
        foreach (var pack in packs)
            File.WriteAllBytes(Path.Combine(directory, pack.File), pack.Bytes);
        return new Feed(indexBytes, Encoding.UTF8.GetBytes(Convert.ToBase64String(signature)));
    }

    private static void WriteSignedIndex(string directory, ECDsa key, string json)
    {
        var indexBytes = Encoding.UTF8.GetBytes(json);
        var signature = key.SignData(
            indexBytes,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        File.WriteAllBytes(Path.Combine(directory, "index.json"), indexBytes);
        File.WriteAllBytes(
            Path.Combine(directory, "index.sig"),
            Encoding.UTF8.GetBytes(Convert.ToBase64String(signature)));
    }

    private static void SeedOldFeed(string data)
    {
        var feed = Path.Combine(data, "recipe-packs");
        Directory.CreateDirectory(feed);
        File.WriteAllText(Path.Combine(feed, "index.json"), "{\"old\":true}");
        File.WriteAllText(Path.Combine(feed, "old.json"), "old");
    }

    private static void AssertOldFeed(string data)
    {
        var feed = Path.Combine(data, "recipe-packs");
        File.ReadAllText(Path.Combine(feed, "index.json")).Should().Be("{\"old\":true}");
        NoFeedWorkDirectories(data);
    }

    private static void NoFeedWorkDirectories(string data) =>
        Directory.EnumerateDirectories(data, ".recipe-packs-*", SearchOption.TopDirectoryOnly)
            .Should().BeEmpty();

    private sealed record PackSpec(string Id, string Version, string File, byte[] Bytes);

    private sealed record Feed(byte[] IndexBytes, byte[] SignatureBytes);

    private sealed class TestAdmission(ECDsa key, string? revocationError = null) : IPackAdmission
    {
        public string? VerifyDocument(byte[] document, string? signatureBase64)
        {
            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(signatureBase64?.Trim() ?? string.Empty);
            }
            catch (FormatException)
            {
                return "signature is not valid base64.";
            }

            if (signature.Length == 0)
                return "signature is empty.";
            return key.VerifyData(
                document,
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? null
                : "signature does not match.";
        }

        public string? RevocationReason(string id, string version, string sha256) =>
            revocationError;
    }

    private sealed class FeedHandler : HttpMessageHandler
    {
        private readonly IReadOnlyDictionary<string, byte[]> _responses;

        public FeedHandler()
            : this(new Dictionary<string, byte[]>(StringComparer.Ordinal))
        {
        }

        public FeedHandler(IReadOnlyDictionary<string, byte[]> responses) => _responses = responses;

        public bool Offline { get; init; }

        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (Offline)
                throw new HttpRequestException("offline");
            var uri = request.RequestUri!;
            Requests.Add(uri);
            if (!_responses.TryGetValue(uri.AbsoluteUri, out var bytes))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        }
    }

    private sealed class LoopHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("/again", UriKind.Relative);
            return Task.FromResult(response);
        }
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "rook-pack-feed-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temp tree is harmless; do not mask the test result.
            }
        }
    }
}
