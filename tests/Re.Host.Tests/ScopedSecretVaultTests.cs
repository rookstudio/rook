using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>The activation context's vault view is the only secret seam a module gets. A reference
/// minted by one plugin must be unusable by another even when both share one root vault.</summary>
public sealed class ScopedSecretVaultTests
{
    [Fact]
    public async Task ForeignPluginCannotConsumeAnotherPluginsReference()
    {
        var root = new InMemorySecretVault();
        var owner = new ScopedSecretVault(root, new PluginId("test.owner"));
        var foreign = new ScopedSecretVault(root, new PluginId("test.foreign"));
        var reference = await owner.StoreAsync("owner-only-value");

        var refused = () => foreign.UseAsync(reference, Task.FromResult);
        await refused.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not owned by test.foreign*another plugin*");
        (await owner.UseAsync(reference, Task.FromResult)).Should().Be("owner-only-value");
    }
}
