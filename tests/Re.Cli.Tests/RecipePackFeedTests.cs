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

/// <summary>The signed pack-feed installer is failure-atomic and writes the same immutable
/// generation store the recipes module reads: <c>recipe-packs/generations/&lt;index-sha256&gt;</c>
/// selected by <c>recipe-packs/feed.json</c>. The exact index bytes are verified before parsing,
/// every pack digest and revocation is checked before the pointer moves, and any failure leaves
/// the active generation live with no staging tree behind.</summary>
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
        var id = GenerationId(feed.IndexBytes);

        var result = await RecipePackFeedInstaller.InstallAsync(
            source,
            data,
            new TestAdmission(key),
            new HttpClient(new FeedHandler()),
            CancellationToken.None);

        var installed = Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName);
        result.Directory.Should().Be(installed);
        result.Packs.Should().ContainSingle().Which.Id.Should().Be("alpha");
        AssertInstalledGeneration(data, id, feed, source: "source", previous: null);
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
        var id = GenerationId(feed.IndexBytes);

        await RecipePackFeedInstaller.InstallAsync(
            baseUrl,
            data,
            new TestAdmission(key),
            http,
            CancellationToken.None);

        var generation = Path.Combine(
            data, RecipePackFeedInstaller.FeedDirectoryName,
            RecipePackFeedInstaller.GenerationsDirectoryName, id);
        File.ReadAllBytes(Path.Combine(generation, "index.json")).Should().Equal(feed.IndexBytes);
        File.ReadAllBytes(Path.Combine(generation, "alpha.json"))
            .Should().Equal(Encoding.UTF8.GetBytes("alpha"));
        ReadState(data).Active.Should().Be(id);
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
        var oldId = SeedOldFeed(data);
        var id = GenerationId(feed.IndexBytes);

        await RecipePackFeedInstaller.InstallAsync(
            source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
            CancellationToken.None);

        AssertInstalledGeneration(data, id, feed, source: "source", previous: oldId);
        AssertOldGenerationStillPresent(data, oldId);
        NoFeedWorkDirectories(data);
    }

    [Fact]
    public async Task Second_install_records_the_previous_generation_and_keeps_it()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var firstSource = Path.Combine(root.Path, "feed-v9");
        var secondSource = Path.Combine(root.Path, "feed-v10");
        var first = WriteFeed(firstSource, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha-one")]);
        var second = WriteFeed(secondSource, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha-two")]);
        var data = Path.Combine(root.Path, "data");
        var firstId = GenerationId(first.IndexBytes);
        var secondId = GenerationId(second.IndexBytes);
        using var http = new HttpClient(new FeedHandler());

        await RecipePackFeedInstaller.InstallAsync(
            firstSource, data, new TestAdmission(key), http, CancellationToken.None);
        await RecipePackFeedInstaller.InstallAsync(
            secondSource, data, new TestAdmission(key), http, CancellationToken.None);

        AssertInstalledGeneration(data, secondId, second, source: "feed-v10", previous: firstId);
        var firstGeneration = Path.Combine(
            data, RecipePackFeedInstaller.FeedDirectoryName,
            RecipePackFeedInstaller.GenerationsDirectoryName, firstId);
        File.ReadAllBytes(Path.Combine(firstGeneration, "index.json"))
            .Should().Equal(first.IndexBytes);
        File.ReadAllBytes(Path.Combine(firstGeneration, "index.sig"))
            .Should().Equal(first.SignatureBytes);
        Directory.EnumerateDirectories(
                Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName, "generations"))
            .Should().HaveCount(2);
        NoFeedWorkDirectories(data);
    }

    [Fact]
    public async Task Legacy_flat_feed_is_not_adopted_by_install()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "feed-v9");
        var feed = WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var data = Path.Combine(root.Path, "data");
        var legacy = Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName);
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "index.json"), "{\"legacy\":true}");
        File.WriteAllText(Path.Combine(legacy, "index.sig"), "legacy");
        File.WriteAllText(Path.Combine(legacy, "old.json"), "old");
        var id = GenerationId(feed.IndexBytes);

        await RecipePackFeedInstaller.InstallAsync(
            source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
            CancellationToken.None);

        AssertInstalledGeneration(
            data, id, feed, source: "feed-v9", previous: null, noFlatRoot: false);
        Directory.EnumerateDirectories(
                Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName, "generations"))
            .Should().ContainSingle();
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
        var oldId = SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.signature-invalid");
        AssertOldFeed(data, oldId);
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
        var oldId = SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.digest-mismatch");
        AssertOldFeed(data, oldId);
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
        var oldId = SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.index-invalid");
        AssertOldFeed(data, oldId);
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
        var oldId = SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.extra-file");
        AssertOldFeed(data, oldId);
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
        var oldId = SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.index-invalid");
        AssertOldFeed(data, oldId);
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
    public async Task Existing_generation_with_tampered_bytes_is_refused_without_moving_the_pointer()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        var feed = WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var data = Path.Combine(root.Path, "data");
        var oldId = SeedOldFeed(data);
        var id = GenerationId(feed.IndexBytes);
        var generation = Path.Combine(
            data, RecipePackFeedInstaller.FeedDirectoryName,
            RecipePackFeedInstaller.GenerationsDirectoryName, id);
        Directory.CreateDirectory(generation);
        File.WriteAllBytes(Path.Combine(generation, "index.json"), feed.IndexBytes);
        File.WriteAllBytes(Path.Combine(generation, "index.sig"), feed.SignatureBytes);
        File.WriteAllText(Path.Combine(generation, "alpha.json"), "tampered");

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source, data, new TestAdmission(key), new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.generation-invalid");
        var state = ReadState(data);
        state.Active.Should().Be(oldId);
        state.Previous.Should().BeNull();
        state.Source.Should().Be("seed");
        AssertOldGenerationStillPresent(data, oldId);
        NoFeedWorkDirectories(data);
    }

    [Fact]
    public async Task Redirect_loop_is_refused_and_keeps_the_previous_feed()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var data = Path.Combine(root.Path, "data");
        var oldId = SeedOldFeed(data);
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
        AssertOldFeed(data, oldId);
    }

    [Fact]
    public async Task Offline_failure_keeps_the_previous_feed_and_leaves_no_staging()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var data = Path.Combine(root.Path, "data");
        var oldId = SeedOldFeed(data);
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
        AssertOldFeed(data, oldId);
    }

    [Fact]
    public async Task Unavailable_revocation_keeps_the_previous_feed()
    {
        using var root = new TempRoot();
        using var key = NewKey();
        var source = Path.Combine(root.Path, "source");
        WriteFeed(source, key, [Pack("alpha", "1.0.0", "alpha.json", "alpha")]);
        var data = Path.Combine(root.Path, "data");
        var oldId = SeedOldFeed(data);

        var refusal = await Assert.ThrowsAsync<RecipePackFeedException>(() =>
            RecipePackFeedInstaller.InstallAsync(
                source,
                data,
                new TestAdmission(key, "no pack revocation list is configured"),
                new HttpClient(new FeedHandler()),
                CancellationToken.None));

        refusal.Code.Should().Be("pack-feed.revoked");
        AssertOldFeed(data, oldId);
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
        var id = GenerationId(feed.IndexBytes);
        AssertInstalledGeneration(paths.Data, id, feed, source: "source", previous: null);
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
        var id = GenerationId(feed.IndexBytes);
        var generation = Path.Combine(
            paths.Data, RecipePackFeedInstaller.FeedDirectoryName,
            RecipePackFeedInstaller.GenerationsDirectoryName, id);
        File.ReadAllBytes(Path.Combine(generation, "index.json"))
            .Should().Equal(feed.IndexBytes);
        ReadState(paths.Data).Active.Should().Be(id);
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

    private static string GenerationId(byte[] indexBytes) =>
        Convert.ToHexStringLower(SHA256.HashData(indexBytes));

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

    private static string SeedOldFeed(string data)
    {
        var id = new string('a', 64);
        var root = Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName);
        var generation = Path.Combine(root, "generations", id);
        Directory.CreateDirectory(generation);
        File.WriteAllText(Path.Combine(generation, "index.json"), "{\"old\":true}");
        File.WriteAllText(Path.Combine(generation, "index.sig"), "old-sig");
        File.WriteAllText(Path.Combine(generation, "old.json"), "old");
        File.WriteAllText(
            Path.Combine(root, "feed.json"),
            JsonSerializer.Serialize(new
            {
                schema = 1,
                active = id,
                previous = (string?)null,
                updatedUtc = "2026-01-01T00:00:00.0000000+00:00",
                source = "seed",
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return id;
    }

    private static void AssertInstalledGeneration(
        string data,
        string id,
        Feed feed,
        string source,
        string? previous,
        bool noFlatRoot = true)
    {
        var root = Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName);
        if (noFlatRoot)
        {
            File.Exists(Path.Combine(root, "index.json")).Should().BeFalse(
                "the feed store has no flat root index");
            File.Exists(Path.Combine(root, "index.sig")).Should().BeFalse(
                "the feed store has no flat root signature");
        }
        var state = ReadState(data);
        state.Keys.Should().BeEquivalentTo(
            ["schema", "active", "previous", "updatedUtc", "source"]);
        state.Schema.Should().Be(1);
        state.Active.Should().Be(id);
        state.Previous.Should().Be(previous);
        state.Source.Should().Be(source);
        DateTimeOffset.TryParse(state.UpdatedUtc, out _).Should().BeTrue();
        var generation = Path.Combine(root, "generations", id);
        File.ReadAllBytes(Path.Combine(generation, "index.json")).Should().Equal(feed.IndexBytes);
        File.ReadAllBytes(Path.Combine(generation, "index.sig")).Should().Equal(feed.SignatureBytes);
    }

    private static void AssertOldGenerationStillPresent(string data, string oldId)
    {
        var generation = Path.Combine(
            data, RecipePackFeedInstaller.FeedDirectoryName, "generations", oldId);
        File.ReadAllText(Path.Combine(generation, "index.json")).Should().Be("{\"old\":true}");
        File.ReadAllText(Path.Combine(generation, "old.json")).Should().Be("old");
    }

    private static void AssertOldFeed(string data, string oldId)
    {
        var state = ReadState(data);
        state.Active.Should().Be(oldId);
        state.Previous.Should().BeNull();
        state.Source.Should().Be("seed");
        state.UpdatedUtc.Should().Be("2026-01-01T00:00:00.0000000+00:00");
        AssertOldGenerationStillPresent(data, oldId);
        Directory.EnumerateDirectories(
                Path.Combine(data, RecipePackFeedInstaller.FeedDirectoryName, "generations"))
            .Select(Path.GetFileName)
            .Should().Equal(oldId);
        NoFeedWorkDirectories(data);
    }

    private static StateView ReadState(string data)
    {
        var path = Path.Combine(
            data, RecipePackFeedInstaller.FeedDirectoryName, "feed.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        return new StateView(
            root.GetProperty("schema").GetInt32(),
            root.GetProperty("active").GetString(),
            root.GetProperty("previous").ValueKind == JsonValueKind.Null
                ? null
                : root.GetProperty("previous").GetString(),
            root.GetProperty("updatedUtc").GetString(),
            root.GetProperty("source").GetString(),
            root.EnumerateObject().Select(property => property.Name).ToArray());
    }

    private static void NoFeedWorkDirectories(string data)
    {
        Directory.EnumerateDirectories(data, ".recipe-packs-*", SearchOption.TopDirectoryOnly)
            .Should().BeEmpty();
        var generations = Path.Combine(
            data, RecipePackFeedInstaller.FeedDirectoryName, "generations");
        if (Directory.Exists(generations))
        {
            Directory.EnumerateFileSystemEntries(generations, ".*")
                .Where(path => path.EndsWith(".tmp", StringComparison.Ordinal))
                .Should().BeEmpty();
        }
    }

    private sealed record PackSpec(string Id, string Version, string File, byte[] Bytes);

    private sealed record Feed(byte[] IndexBytes, byte[] SignatureBytes);

    private sealed record StateView(
        int Schema,
        string? Active,
        string? Previous,
        string? UpdatedUtc,
        string? Source,
        IReadOnlyList<string> Keys);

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
                TestDirectory.Delete(Path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temp tree is harmless; do not mask the test result.
            }
        }
    }
}
