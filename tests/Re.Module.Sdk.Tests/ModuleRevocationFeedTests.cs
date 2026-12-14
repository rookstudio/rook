using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Modules;

namespace Re.Module.Sdk.Tests;

/// <summary>The revocation feed is optional metadata over the official registry: commands fetch it,
/// verify it against the module trust anchor, and fall back to a bounded cache. Startup never
/// touches it, so these tests drive the feed directly with a fake transport.</summary>
public sealed class ModuleRevocationFeedTests
{
    private const string FeedUrl = "https://registry.test/revocations.json";

    [Fact]
    public async Task FetchesAndVerifiesASignedList()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var json = SignedJson(key, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30));
            var handler = new FakeHandler(_ => Json(json));

            var result = await LoadAsync(Pinned(), key, root, handler);

            result.Error.Should().BeNull();
            result.Warning.Should().BeNull();
            result.List.Should().NotBeNull();
            result.State.Should().Be("fresh");
            result.FromCache.Should().BeFalse();
            handler.Requests.Should().Be(1);
            File.Exists(Path.Combine(root, ModuleRevocationFeed.CacheFileName)).Should().BeTrue();

            var fileModuleAnchor = new ModuleTrustPolicy(ModuleTrustMode.Pinned)
            {
                PublicKeyPath = "/module-anchor.pem",
                RevocationPublicKeyPem = "embedded-revocation-anchor",
            };
            var withFileModuleAnchor = await LoadAsync(fileModuleAnchor, key, root, handler);
            withFileModuleAnchor.List.Should().NotBeNull(
                "a module key file must not disable the embedded revocation anchor");
            withFileModuleAnchor.State.Should().Be("fresh");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task TamperedListIsRefused()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var signed = SignedDocument(key, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30));
            var tampered = JsonSerializer.Serialize(signed with
            {
                Revoked = [new ModuleRevocationEntry("external-sample", Reason: "changed after signing")],
            });
            var handler = new FakeHandler(_ => Json(tampered));

            var result = await LoadAsync(Pinned(), key, root, handler);

            result.List.Should().BeNull();
            result.Error.Should().NotBeNull().And.Contain("signature");
            File.Exists(Path.Combine(root, ModuleRevocationFeed.CacheFileName))
                .Should().BeFalse("an unverified document is never cached");

            var permissive = await LoadAsync(
                new ModuleTrustPolicy(ModuleTrustMode.Permissive)
                {
                    RevocationsUrl = FeedUrl,
                },
                key,
                root,
                handler);
            permissive.List.Should().BeNull();
            permissive.Error.Should().BeNull(
                "permissive trust must not block local installs on an invalid optional feed");
            permissive.Warning.Should().NotBeNull().And.Contain("signature");
            permissive.State.Should().Be("unusable");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task CacheHitAvoidsASecondFetch()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var json = SignedJson(key, now.AddHours(-1), now.AddDays(30));
            var first = new FakeHandler(_ => Json(json));
            (await LoadAsync(Pinned(), key, root, first)).List.Should().NotBeNull();

            var second = new FakeHandler(_ => throw new HttpRequestException("must not fetch"));
            var cached = await LoadAsync(Pinned(), key, root, second, now.AddMinutes(1));

            cached.List.Should().NotBeNull();
            cached.FromCache.Should().BeTrue();
            cached.State.Should().Be("fresh");
            second.Requests.Should().Be(0);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task NotFoundFallsBackToTheCachedListWithAWarning()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var json = SignedJson(key, now.AddHours(-1), now.AddDays(30));
            (await LoadAsync(Pinned(), key, root, new FakeHandler(_ => Json(json))))
                .List.Should().NotBeNull();
            var cacheFile = Path.Combine(root, ModuleRevocationFeed.CacheFileName);
            File.SetLastWriteTimeUtc(cacheFile, now.AddHours(-2).UtcDateTime);

            var result = await LoadAsync(
                Pinned(),
                key,
                root,
                new FakeHandler(_ => Json("{\"error\":\"missing\"}", HttpStatusCode.NotFound)),
                now);

            result.List.Should().NotBeNull();
            result.FromCache.Should().BeTrue();
            result.Error.Should().BeNull();
            result.Warning.Should().NotBeNull().And.Contain("404").And.Contain("cached");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task OlderSignedFeedDoesNotRollBackTheNewerCache()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var newer = SignedJson(key, now.AddHours(-1), now.AddDays(30));
            var older = SignedJson(key, now.AddHours(-2), now.AddDays(30));
            (await LoadAsync(Pinned(), key, root, new FakeHandler(_ => Json(newer)), now))
                .List.Should().NotBeNull();
            var cacheFile = Path.Combine(root, ModuleRevocationFeed.CacheFileName);
            File.SetLastWriteTimeUtc(cacheFile, now.AddHours(-2).UtcDateTime);

            var result = await LoadAsync(
                Pinned(), key, root, new FakeHandler(_ => Json(older)), now);

            result.List.Should().NotBeNull();
            result.FromCache.Should().BeTrue();
            result.List!.Document.IssuedAt.Should().BeCloseTo(
                now.AddHours(-1), TimeSpan.FromSeconds(1));
            result.Warning.Should().NotBeNull().And.Contain("older");
            File.ReadAllText(cacheFile).Should().Be(newer);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task ReplayedOlderFeedCannotReplaceAMissingCacheAfterTheWatermark()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var newer = SignedJson(key, now.AddHours(-1), now.AddDays(30));
            var older = SignedJson(key, now.AddHours(-2), now.AddDays(30));
            (await LoadAsync(Pinned(), key, root, new FakeHandler(_ => Json(newer)), now))
                .List.Should().NotBeNull();
            var cacheFile = Path.Combine(root, ModuleRevocationFeed.CacheFileName);
            File.Delete(cacheFile);

            var result = await LoadAsync(
                Pinned(), key, root, new FakeHandler(_ => Json(older)), now);

            result.List.Should().BeNull();
            result.Error.Should().NotBeNull()
                .And.Contain("older")
                .And.Contain("watermark");
            File.Exists(cacheFile).Should().BeFalse();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RolledBackCacheFileIsRefusedWhenTheWatermarkIsNewer()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var newer = SignedJson(key, now.AddHours(-1), now.AddDays(30));
            var older = SignedJson(key, now.AddHours(-2), now.AddDays(30));
            (await LoadAsync(Pinned(), key, root, new FakeHandler(_ => Json(newer)), now))
                .List.Should().NotBeNull();
            var cacheFile = Path.Combine(root, ModuleRevocationFeed.CacheFileName);
            File.WriteAllText(cacheFile, older);
            File.SetLastWriteTimeUtc(cacheFile, now.UtcDateTime);

            var result = await LoadAsync(
                Pinned(),
                key,
                root,
                new FakeHandler(_ => throw new HttpRequestException("offline")),
                now.AddMinutes(1));

            result.List.Should().BeNull();
            result.Error.Should().NotBeNull().And.Contain("watermark");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task NotFoundWithoutACacheIsAWarningUnderPermissiveTrust()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var handler = new FakeHandler(_ => Json("{}", HttpStatusCode.NotFound));

            var result = await LoadAsync(
                new ModuleTrustPolicy(ModuleTrustMode.Permissive)
                {
                    RevocationsUrl = FeedUrl,
                },
                key,
                root,
                handler);

            result.List.Should().BeNull();
            result.Error.Should().BeNull();
            result.State.Should().Be("unavailable");
            result.Warning.Should().NotBeNull().And.Contain("404");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RequireRevocationFailsClosedForAPermissiveHostWithoutAFeed()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var result = await LoadAsync(
                new ModuleTrustPolicy(ModuleTrustMode.Permissive)
                {
                    RequireRevocation = true,
                    PublicKeyPath = "/deployment/module.pem",
                },
                key,
                root,
                new FakeHandler(_ => throw new InvalidOperationException("must not fetch")));

            result.List.Should().BeNull();
            result.State.Should().Be("not-configured");
            result.Error.Should().NotBeNull().And.Contain("revocation");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RequireRevocationRefusesAnOfflinePermissiveFeed()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var result = await LoadAsync(
                new ModuleTrustPolicy(ModuleTrustMode.Permissive)
                {
                    RevocationsUrl = FeedUrl,
                    RequireRevocation = true,
                },
                key,
                root,
                new FakeHandler(_ => throw new HttpRequestException("offline")));

            result.List.Should().BeNull();
            result.State.Should().Be("unavailable");
            result.Error.Should().NotBeNull().And.Contain("offline");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task PinnedAndStaleRefuses()
    {
        using var key = NewKey();
        var root = TempDirectory();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var json = SignedJson(key, now.AddDays(-60), now.AddDays(-10));
            var handler = new FakeHandler(_ => Json(json));

            var result = await LoadAsync(
                new ModuleTrustPolicy(ModuleTrustMode.Pinned)
                {
                    RevocationsUrl = FeedUrl,
                    OfflineGraceDays = 1,
                },
                key,
                root,
                handler,
                now);

            result.List.Should().NotBeNull();
            result.State.Should().Be("stale");
            result.Error.Should().NotBeNull().And.Contain("expired");
        }
        finally
        {
            Delete(root);
        }
    }

    private static ModuleTrustPolicy Pinned() => new(ModuleTrustMode.Pinned)
    {
        RevocationsUrl = FeedUrl,
    };

    private static Task<ModuleRevocationFeedResult> LoadAsync(
        ModuleTrustPolicy policy,
        ECDsa key,
        string root,
        HttpMessageHandler handler,
        DateTimeOffset? now = null) =>
        ModuleRevocationFeed.LoadAsync(
            policy,
            key,
            null,
            root,
            now ?? DateTimeOffset.UtcNow,
            new HttpClient(handler));

    private static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static string SignedJson(ECDsa key, DateTimeOffset issuedAt, DateTimeOffset expiresAt) =>
        JsonSerializer.Serialize(SignedDocument(key, issuedAt, expiresAt));

    private static ModuleRevocationDocument SignedDocument(
        ECDsa key,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt)
    {
        var document = new ModuleRevocationDocument(
            IssuedAt: issuedAt,
            ExpiresAt: expiresAt,
            Revoked: []);
        return document with
        {
            Signature = Convert.ToBase64String(key.SignData(
                document.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
    }

    private static HttpResponseMessage Json(
        string json,
        HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static string TempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "re-revocation-feed-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                TestDirectory.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(respond(request));
        }
    }
}
