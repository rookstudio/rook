using System.Text;
using FluentAssertions;
using Re.Platform.Local.Metadata;

namespace Re.Platform.Local.Tests.Metadata;

public sealed class LocalMetadataCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "relauncher-metadata-cache-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 9, 11, 12, 0, 0, TimeSpan.Zero));
    private static readonly Uri Address = new("https://metadata.example.test/v1/index.json");

    [Fact]
    public async Task EntrySurvivesCacheRecreation()
    {
        var body = Encoding.UTF8.GetBytes("{\"version\":1}");
        await Cache().WriteAsync(Address, new MemoryStream(body), body.Length,
            TimeSpan.FromHours(1), verified: true);

        var read = await Cache().ReadAsync(Address);

        read.Should().NotBeNull();
        read!.Body.Should().Equal(body);
        read.Verified.Should().BeTrue();
        read.IsStale.Should().BeFalse();
        read.BodySha256.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public async Task VerifiedStaleEntryRequiresExplicitOfflinePolicy()
    {
        var body = Encoding.UTF8.GetBytes("verified");
        await Cache().WriteAsync(Address, new MemoryStream(body), body.Length,
            TimeSpan.FromMinutes(5), verified: true);
        _clock.Advance(TimeSpan.FromMinutes(6));

        (await Cache().ReadAsync(Address)).Should().BeNull();
        var fallback = await Cache().ReadAsync(Address, MetadataCacheReadPolicy.AllowVerifiedStale);
        fallback.Should().NotBeNull();
        fallback!.IsStale.Should().BeTrue();
    }

    [Fact]
    public async Task UnverifiedStaleEntryIsNeverAnOfflineFallback()
    {
        var body = Encoding.UTF8.GetBytes("unverified");
        await Cache().WriteAsync(Address, new MemoryStream(body), body.Length,
            TimeSpan.Zero, verified: false);
        _clock.Advance(TimeSpan.FromSeconds(1));

        var read = await Cache().ReadAsync(Address, MetadataCacheReadPolicy.AllowVerifiedStale);

        read.Should().BeNull();
    }

    [Fact]
    public async Task InterruptedWriteLeavesNoReadableEntry()
    {
        var body = Encoding.UTF8.GetBytes("short");
        var cache = Cache();

        var act = () => cache.WriteAsync(Address, new MemoryStream(body), body.Length + 1,
            TimeSpan.FromHours(1), verified: true);

        await act.Should().ThrowAsync<MetadataCacheException>();
        (await cache.ReadAsync(Address)).Should().BeNull();
        Directory.GetFiles(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task CorruptBodyIsRefusedInsteadOfReturned()
    {
        var body = Encoding.UTF8.GetBytes("original");
        var cache = Cache();
        await cache.WriteAsync(Address, new MemoryStream(body), body.Length,
            TimeSpan.FromHours(1), verified: true);
        var bodyPath = Directory.GetFiles(_root, "*.body").Single();
        await File.WriteAllTextAsync(bodyPath, "tampered");

        var act = () => cache.ReadAsync(Address);

        await act.Should().ThrowAsync<MetadataCacheException>()
            .WithMessage("*corrupt or incomplete*");
    }

    [Fact]
    public async Task AddressCharactersCannotChooseCachePaths()
    {
        var hostile = new Uri("https://metadata.example.test/%2e%2e/%2fetc/passwd?token=secret");
        var body = Encoding.UTF8.GetBytes("safe");
        var cache = Cache();

        await cache.WriteAsync(hostile, new MemoryStream(body), body.Length,
            TimeSpan.FromHours(1), verified: true);

        var files = Directory.GetFiles(_root).Select(Path.GetFileName).ToArray();
        files.Should().NotContain(name => name == null
            || name.Contains("..", StringComparison.Ordinal)
            || name.Contains("secret", StringComparison.Ordinal));
        files.Should().OnlyContain(name => name != null && name.Length > 64);
        Directory.GetDirectories(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task ExactSizeAndConfiguredLimitAreEnforced()
    {
        var cache = new LocalMetadataCache(_root, maxBodyBytes: 4, _clock);
        var body = Encoding.UTF8.GetBytes("12345");

        var act = () => cache.WriteAsync(Address, new MemoryStream(body), body.Length,
            TimeSpan.FromHours(1), verified: true);

        await act.Should().ThrowAsync<MetadataCacheException>()
            .WithMessage("*configured cache limit*");
    }

    [Fact]
    public void InspectHealth_AbsentRoot_IsAbsentAndCreatesNothing()
    {
        LocalMetadataCache.InspectHealth(_root).Should().Be(MetadataCacheRootHealth.Absent);
        Directory.Exists(_root).Should().BeFalse();
    }

    [Fact]
    public async Task InspectHealth_PresentRoot_IsOk()
    {
        var body = Encoding.UTF8.GetBytes("{\"version\":1}");
        await Cache().WriteAsync(Address, new MemoryStream(body), body.Length,
            TimeSpan.FromHours(1), verified: true);

        LocalMetadataCache.InspectHealth(_root).Should().Be(MetadataCacheRootHealth.Ok);
    }

    [Fact]
    public void InspectHealth_EmptyPresentRoot_IsOk()
    {
        Directory.CreateDirectory(_root);

        LocalMetadataCache.InspectHealth(_root).Should().Be(MetadataCacheRootHealth.Ok);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private LocalMetadataCache Cache() => new(_root, clock: _clock);

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan amount) => _now = _now.Add(amount);
    }
}
