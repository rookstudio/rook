using FluentAssertions;
using Re.Abi;
using Re.Platform.Local.Secrets;

namespace Re.Platform.Local.Tests.Secrets;

public sealed class SecretServiceVaultTests
{
    [Fact]
    public async Task SecretSurvivesVaultRecreationAndOnlyReachesCallback()
    {
        var backend = new FakeSecretServiceBackend();
        var first = new SecretServiceVault(backend);
        var reference = await first.StoreAsync("private-value");

        var second = new SecretServiceVault(backend);
        var observed = await second.UseAsync(reference, Task.FromResult);

        observed.Should().Be("private-value");
        reference.Value.Should().MatchRegex("^ss1:[0-9a-f]{32}$");
        reference.Value.Should().NotContain("private-value");
    }

    [Fact]
    public async Task DeleteRemovesSecretAndMissingReferenceIsTyped()
    {
        var vault = new SecretServiceVault(new FakeSecretServiceBackend());
        var reference = await vault.StoreAsync("private-value");

        await vault.DeleteAsync(reference);
        var use = () => vault.UseAsync(reference, Task.FromResult);
        var delete = () => vault.DeleteAsync(reference);

        await use.Should().ThrowAsync<SecretNotFoundException>();
        await delete.Should().ThrowAsync<SecretNotFoundException>();
    }

    [Fact]
    public async Task CancellationPreventsBackendLookupAndCallback()
    {
        var backend = new FakeSecretServiceBackend();
        var vault = new SecretServiceVault(backend);
        var reference = await vault.StoreAsync("private-value");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var callbackCalled = false;

        var act = () => vault.UseAsync(reference, value =>
        {
            callbackCalled = true;
            return Task.FromResult(value);
        }, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        backend.LookupCount.Should().Be(0);
        callbackCalled.Should().BeFalse();
    }

    [Fact]
    public async Task BackendFailuresRemainTypedAndDoNotExposePlaintext()
    {
        var backend = new FakeSecretServiceBackend
        {
            Failure = new SecretVaultUnavailableException("Secret Service is unavailable."),
        };
        var vault = new SecretServiceVault(backend);

        var act = () => vault.StoreAsync("never-print-this");

        var failure = await act.Should().ThrowAsync<SecretVaultUnavailableException>();
        failure.Which.ToString().Should().NotContain("never-print-this");
    }

    [Fact]
    public async Task LockedBackendFailureRemainsTyped()
    {
        var backend = new FakeSecretServiceBackend
        {
            Failure = new SecretVaultLockedException("Secret Service collection is locked."),
        };
        var vault = new SecretServiceVault(backend);

        var act = () => vault.StoreAsync("private-value");

        await act.Should().ThrowAsync<SecretVaultLockedException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("../secret")]
    [InlineData("ss1:0123456789abcdef0123456789abcde/")]
    [InlineData("ss1:0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("ss1:0123456789abcdef0123456789abcdeg")]
    public async Task InvalidReferencesAreRejectedBeforeBackendUse(string value)
    {
        var backend = new FakeSecretServiceBackend();
        var vault = new SecretServiceVault(backend);

        var act = () => vault.UseAsync(new SecretRef(value), Task.FromResult);

        await act.Should().ThrowAsync<ArgumentException>();
        backend.LookupCount.Should().Be(0);
    }
}
