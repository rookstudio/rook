extern alias platformlocal;

using FluentAssertions;
using Re.Accounts.Minecraft;
using Re.Testing;
using Platform = platformlocal::Re.Platform.Local;

namespace Re.Acceptance.Tests.Product;

public sealed class OfflineAccountProductTests
{
    [Fact]
    public async Task OfflineAccountOperationsPersistSelectionAcrossRestartAndLogoutCleanly()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-account-product", Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(root, "product.db");
            var firstStore = new Platform.SqliteAppStore(path);
            var first = new OfflineAccountOperations(new MinecraftAccountRepository(firstStore));

            var login = await first.LoginAsync("offline", "Restart_Player");
            login.Succeeded.Should().BeTrue();
            var accountId = Value(login, "Account");
            accountId.Should().StartWith("offline:");
            login.Fields.Select(field => field.Label).Should().NotContain(
                label => label.Contains("credential", StringComparison.OrdinalIgnoreCase)
                    || label.Contains("secret", StringComparison.OrdinalIgnoreCase)
                    || label.Contains("token", StringComparison.OrdinalIgnoreCase));

            var selected = await first.UseAsync(accountId);
            selected.Succeeded.Should().BeTrue();

            var secondStore = new Platform.SqliteAppStore(path);
            var repository = new MinecraftAccountRepository(secondStore);
            var second = new OfflineAccountOperations(repository);
            var shown = await second.ShowAsync(accountId);

            shown.Succeeded.Should().BeTrue();
            Value(shown, "Username").Should().Be("Restart_Player");
            Value(shown, "Selected").Should().Be("yes");
            (await repository.GetSelectedAsync())!.Id.Should().Be(accountId);

            var logout = await second.LogoutAsync(accountId);
            logout.Succeeded.Should().BeTrue();
            (await repository.GetAsync(accountId)).Should().BeNull();
            (await repository.GetSelectedAsync()).Should().BeNull();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("offline", "x")]
    [InlineData("offline", "bad-name")]
    [InlineData("microsoft", null)]
    public async Task InvalidOrUnavailableLoginFailsWithoutPersistingAnAccount(
        string provider,
        string? name)
    {
        var repository = new MinecraftAccountRepository(new InMemoryStore());
        var operations = new OfflineAccountOperations(repository);

        var result = await operations.LoginAsync(provider, name);

        result.Succeeded.Should().BeFalse();
        (await repository.ListAsync()).Should().BeEmpty();
    }

    private static string Value(AccountOperationResult result, string label) =>
        result.Fields.Single(field => field.Label == label).Value!;
}
