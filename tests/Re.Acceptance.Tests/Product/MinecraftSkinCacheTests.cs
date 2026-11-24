extern alias cliapp;

using System.Net;
using System.Text.Json;
using FluentAssertions;
using Re.Accounts.Minecraft;
using CliApp = cliapp::Re.Cli.App;

namespace Re.Acceptance.Tests.Product;

public sealed class MinecraftSkinCacheTests : IDisposable
{
    private const int ProfileLimit = 64 * 1024;
    private const int SkinLimit = 4 * 1024 * 1024;
    private const string Uuid = "123456781234123412341234567890ab";
    private const string TextureUrl = "https://textures.minecraft.net/texture/example";
    private static readonly byte[] SkinBytes = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3];
    private readonly string root = Path.Combine(Path.GetTempPath(), $"re-skin-cache-{Guid.NewGuid():N}");
    private readonly List<HttpClient> clients = [];

    public MinecraftSkinCacheTests() => Directory.CreateDirectory(root);

    private string CacheDirectory => Path.Combine(root, "skins");

    [Fact]
    public async Task FetchedTextureIsCachedByNormalizedUuidAndReusedWithoutNetwork()
    {
        var handler = Server();
        var cache = Cache(handler);

        var first = await cache.HeadTextureAsync(Account(), CancellationToken.None);
        var second = await cache.HeadTextureAsync(Account(), CancellationToken.None);

        first.Should().Be(Path.Combine(CacheDirectory, Uuid + ".png"));
        second.Should().Be(first);
        File.ReadAllBytes(first!).Should().Equal(SkinBytes);
        handler.Requests.Select(uri => uri.AbsoluteUri).Should().Equal(
            "https://sessionserver.mojang.com/session/minecraft/profile/" + Uuid,
            TextureUrl);
        Directory.GetFiles(CacheDirectory, "*.tmp-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ElyByUsesItsOwnProfileEndpointAndCacheNamespace()
    {
        var handler = Server();
        var cache = Cache(handler);
        var account = Account() with { Provider = MinecraftAccountProviders.ElyBy };

        var path = await cache.HeadTextureAsync(account, CancellationToken.None);

        path.Should().Be(Path.Combine(CacheDirectory, "elyby-" + Uuid + ".png"));
        handler.Requests[0].AbsoluteUri.Should().Be("https://skinsystem.ely.by/profile/Player");
    }

    [Fact]
    public async Task OfflineAccountsNeverFetchTextures()
    {
        var handler = Server();
        var cache = Cache(handler);

        var path = await cache.HeadTextureAsync(
            Account() with { Provider = MinecraftAccountProviders.Offline }, CancellationToken.None);

        path.Should().BeNull();
        handler.Requests.Should().BeEmpty();
        Directory.Exists(CacheDirectory).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedProfilesAreRefusedBeforeFetchingTheTexture(bool declaredLength)
    {
        var content = new CountingContent(PaddedProfile(ProfileLimit + 1024), declaredLength);
        var handler = Server(profile: content);
        var cache = Cache(handler);

        var path = await cache.HeadTextureAsync(Account(), CancellationToken.None);

        path.Should().BeNull();
        handler.Requests.Should().ContainSingle();
        content.Source.BytesRead.Should().BeLessOrEqualTo(declaredLength ? 0 : ProfileLimit + 1);
        Directory.Exists(CacheDirectory).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedTexturesAreRefusedWithoutCachingOrReadingAnUnboundedBody(bool declaredLength)
    {
        var content = new CountingContent(new byte[SkinLimit + 1024], declaredLength);
        var handler = Server(texture: content);
        var cache = Cache(handler);

        var path = await cache.HeadTextureAsync(Account(), CancellationToken.None);

        path.Should().BeNull();
        handler.Requests.Should().HaveCount(2);
        content.Source.BytesRead.Should().BeLessOrEqualTo(declaredLength ? 0 : SkinLimit + 1);
        Directory.Exists(CacheDirectory).Should().BeFalse();
    }

    [Fact]
    public async Task UnderstatedContentLengthDoesNotBypassTheTextureLimit()
    {
        var content = new CountingContent(new byte[SkinLimit + 1024], declaredLength: true);
        content.Headers.ContentLength = 1;
        var cache = Cache(Server(texture: content));

        var path = await cache.HeadTextureAsync(Account(), CancellationToken.None);

        path.Should().BeNull();
        content.Source.BytesRead.Should().BeLessOrEqualTo(SkinLimit + 1);
        Directory.Exists(CacheDirectory).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BodiesExactlyAtBothLimitsAreAccepted(bool declaredLength)
    {
        var profile = new CountingContent(PaddedProfile(ProfileLimit), declaredLength);
        var bytes = new byte[SkinLimit];
        SkinBytes.CopyTo(bytes, 0);
        var texture = new CountingContent(bytes, declaredLength);
        var cache = Cache(Server(profile, texture));

        var path = await cache.HeadTextureAsync(Account(), CancellationToken.None);

        path.Should().NotBeNull();
        File.ReadAllBytes(path!).Should().Equal(bytes);
        profile.Source.BytesRead.Should().Be(ProfileLimit);
        texture.Source.BytesRead.Should().Be(SkinLimit);
    }

    [Fact]
    public async Task UnsuccessfulProfilesAreRefusedWithoutReadingTheirBodies()
    {
        var content = new CountingContent(new byte[ProfileLimit], declaredLength: false);
        var handler = new CannedHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = content,
        });
        var cache = Cache(handler);

        var path = await cache.HeadTextureAsync(Account(), CancellationToken.None);

        path.Should().BeNull();
        content.Source.BytesRead.Should().Be(0);
    }

    [Fact]
    public async Task FailedPublicationRemovesTheTemporaryFile()
    {
        var cache = Cache(Server());
        Directory.CreateDirectory(Path.Combine(CacheDirectory, Uuid + ".png"));

        var path = await cache.HeadTextureAsync(Account(), CancellationToken.None);

        path.Should().BeNull();
        Directory.GetFiles(CacheDirectory, "*.tmp-*").Should().BeEmpty();
    }

    [Fact]
    public async Task CallerCancellationIsNotSwallowedAsAnUnavailableTexture()
    {
        var cache = Cache(Server());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        Func<Task> fetch = () => cache.HeadTextureAsync(Account(), cancellation.Token);

        await fetch.Should().ThrowAsync<OperationCanceledException>();
        Directory.Exists(CacheDirectory).Should().BeFalse();
    }

    private CliApp.MinecraftSkinCache Cache(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler);
        clients.Add(client);
        return new CliApp.MinecraftSkinCache(client, CacheDirectory);
    }

    private static CannedHandler Server(HttpContent? profile = null, HttpContent? texture = null) =>
        new(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsoluteUri == TextureUrl
                ? texture ?? new ByteArrayContent(SkinBytes)
                : profile ?? new ByteArrayContent(ProfileBytes()),
        });

    private static MinecraftAccount Account() => new()
    {
        Id = "test-account",
        Provider = MinecraftAccountProviders.Microsoft,
        ProfileId = "12345678-1234-1234-1234-1234567890AB",
        Username = "Player",
    };

    private static byte[] ProfileBytes() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        properties = new[]
        {
            new
            {
                name = "textures",
                value = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    textures = new { SKIN = new { url = TextureUrl } },
                })),
            },
        },
    });

    private static byte[] PaddedProfile(int length)
    {
        var padded = Enumerable.Repeat((byte)' ', length).ToArray();
        ProfileBytes().CopyTo(padded, 0);
        return padded;
    }

    public void Dispose()
    {
        foreach (var client in clients)
            client.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private sealed class CannedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class CountingContent(byte[] bytes, bool declaredLength) : HttpContent
    {
        public CountingStream Source { get; } = new(bytes);

        protected override bool TryComputeLength(out long length)
        {
            length = bytes.Length;
            return declaredLength;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Source.CopyToAsync(stream);

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(Source);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Source.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class CountingStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream inner = new(bytes, writable: false);
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            BytesRead += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
