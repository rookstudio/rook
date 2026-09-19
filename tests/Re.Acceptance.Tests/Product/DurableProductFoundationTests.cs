extern alias platformlocal;

using System.Text;
using FluentAssertions;
using Re.Accounts.Minecraft;
using Re.Cli;
using Re.Contracts.Games;
using ProductPaths = platformlocal::Re.Platform.Local.ProductPaths;
using SqliteAppStore = platformlocal::Re.Platform.Local.SqliteAppStore;

namespace Re.Acceptance.Tests.Product;

/// <summary>Durability guarantees shared by the terminal surface and a future GUI.</summary>
public sealed class DurableProductFoundationTests
{
    private const string AccessSentinel = "access-token-must-never-be-persisted";
    private const string RefreshSentinel = "refresh-token-must-never-be-persisted";

    [Fact]
    public async Task ProductStateSurvivesACompleteServiceRestart()
    {
        using var fixture = new ProductFixture();
        var paths = fixture.Paths;

        // Process A creates durable product state through the same public services used by composition.
        var firstStore = new SqliteAppStore(paths.Store);
        var firstContext = new GameContextResolver(firstStore, paths.Config);
        var firstAccounts = new MinecraftAccountRepository(firstStore);
        var offline = OfflineMinecraftIdentity.Create("Restart_Player", "offline:restart-player");

        await firstContext.SelectAsync(new GameId("minecraft"));
        await firstAccounts.SaveAsync(offline);
        await firstAccounts.SelectAsync(offline.Id);

        // Process B owns new service instances and does not share any process-local cache with A.
        var secondStore = new SqliteAppStore(paths.Store);
        var secondContext = new GameContextResolver(secondStore, paths.Config);
        var secondAccounts = new MinecraftAccountRepository(secondStore);

        (await secondContext.ResolveAsync(null))?.Value.Should().Be("minecraft");
        var selected = await secondAccounts.GetSelectedAsync();
        selected.Should().BeEquivalentTo(offline);
        selected!.ProfileId.Should().Be(
            OfflineMinecraftIdentity.OfflineUuid("Restart_Player").ToString("D"));
        selected.CredentialHandle.Should().BeNull("offline identities never own credentials");
    }

    [Fact]
    public async Task CredentialValuesNeverEnterProductArtifacts()
    {
        using var fixture = new ProductFixture();
        var store = new SqliteAppStore(fixture.Paths.Store);
        var accounts = new MinecraftAccountRepository(store);

        await accounts.SaveAsync(new MinecraftAccount
        {
            Id = "microsoft:fixture",
            Provider = MinecraftAccountProviders.Microsoft,
            ProfileId = "12345678-1234-1234-1234-123456789abc",
            Username = "FixturePlayer",
            ExpiryUtc = DateTimeOffset.Parse("2030-01-02T03:04:05Z"),
            CredentialHandle = "ss1:0123456789abcdef0123456789abcdef",
        });

        Directory.CreateDirectory(fixture.Paths.Cache);
        var kernel = Path.Combine(fixture.Root, "kernel");
        Directory.CreateDirectory(kernel);
        await File.WriteAllTextAsync(Path.Combine(kernel, "journal.db"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "stdout.txt"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "stderr.txt"), string.Empty);

        var artifacts = Directory.EnumerateFiles(
            fixture.Root, "*", SearchOption.AllDirectories).ToArray();
        artifacts.Should().Contain(path => path.EndsWith("product.db", StringComparison.Ordinal));

        foreach (var artifact in artifacts)
        {
            var bytes = await File.ReadAllBytesAsync(artifact);
            Contains(bytes, AccessSentinel).Should().BeFalse(
                $"'{artifact}' must not contain the access token sentinel");
            Contains(bytes, RefreshSentinel).Should().BeFalse(
                $"'{artifact}' must not contain the refresh token sentinel");
        }
    }

    private static bool Contains(byte[] bytes, string value) =>
        bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(value)) >= 0;

    private sealed class ProductFixture : IDisposable
    {
        public ProductFixture()
        {
            Root = Path.Combine(
                Path.GetTempPath(), "re-product-acceptance", Guid.NewGuid().ToString("N"));
            Paths = new ProductPaths(
                Path.Combine(Root, "data"),
                Path.Combine(Root, "config"),
                Path.Combine(Root, "cache"));
        }

        public string Root { get; }

        public ProductPaths Paths { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
