using FluentAssertions;
using ReLib.Auth.Abstractions;
using ReLib.Auth.Microsoft.DeviceCodeFlow;

namespace Re.Accounts.Minecraft.Tests;

public sealed class MicrosoftAccountLoginProviderTests
{
    [Fact]
    public async Task ChallengeIsPresentedBeforeAuthenticationCompletes()
    {
        var authentication = new TaskCompletionSource<AuthSession>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        DeviceCodeCallback? callback = null;
        var provider = new MicrosoftAccountLoginProvider(value =>
        {
            callback = value;
            return new StubAuthenticator(authentication.Task);
        });
        var presented = false;

        var login = provider.AuthenticateAsync((code, uri, _) =>
        {
            code.Should().Be("ABCD-EFGH");
            uri.Should().Be("https://microsoft.com/link");
            presented = true;
            return Task.CompletedTask;
        });
        callback.Should().NotBeNull();
        callback!("ABCD-EFGH", "https://microsoft.com/link");
        await WaitUntilAsync(() => presented);
        login.IsCompleted.Should().BeFalse();

        authentication.SetResult(Session());
        var result = await login;

        result.ProfileId.Should().Be("profile-id");
        result.Username.Should().Be("OnlinePlayer");
        result.Credentials.AccessToken.Should().Be("access-sentinel");
        result.Credentials.RefreshToken.Should().Be("refresh-sentinel");
    }

    [Fact]
    public async Task AuthenticationFailureBeforeChallengePropagates()
    {
        var failure = new InvalidOperationException("provider failed");
        var provider = new MicrosoftAccountLoginProvider(_ =>
            new StubAuthenticator(Task.FromException<AuthSession>(failure)));
        var presented = false;

        var action = () => provider.AuthenticateAsync((_, _, _) =>
        {
            presented = true;
            return Task.CompletedTask;
        });

        (await action.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        presented.Should().BeFalse();
    }

    [Fact]
    public async Task ChallengeIsPresentedWhenAuthenticationCompletesAlongsideChallenge()
    {
        var provider = new MicrosoftAccountLoginProvider(callback =>
            new CallbackAuthenticator(callback, Task.FromResult(Session())));
        var presented = false;

        var result = await provider.AuthenticateAsync((code, uri, _) =>
        {
            code.Should().Be("ABCD-EFGH");
            uri.Should().Be("https://microsoft.com/link");
            presented = true;
            return Task.CompletedTask;
        });

        presented.Should().BeTrue();
        result.ProfileId.Should().Be("profile-id");
    }

    [Fact]
    public async Task PresentationFailureCancelsAndObservesAuthentication()
    {
        var presentationFailure = new InvalidOperationException("presentation failed");
        var authenticationFailure = new InvalidOperationException("polling stopped");
        CancellationToken pollingToken = default;
        var provider = new MicrosoftAccountLoginProvider(callback =>
            new CallbackAuthenticator(callback, ct =>
            {
                pollingToken = ct;
                var authentication = new TaskCompletionSource<AuthSession>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => authentication.TrySetException(authenticationFailure));
                return authentication.Task;
            }));

        var action = () => provider.AuthenticateAsync((_, _, _) =>
            Task.FromException(presentationFailure));

        (await action.Should().ThrowAsync<InvalidOperationException>()).Which
            .Should().BeSameAs(presentationFailure);
        pollingToken.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task PresentationCancellationCancelsAuthentication()
    {
        CancellationToken pollingToken = default;
        var provider = new MicrosoftAccountLoginProvider(callback =>
            new CallbackAuthenticator(callback, async ct =>
            {
                pollingToken = ct;
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("unreachable");
            }));
        using var presentationCancellation = new CancellationTokenSource();
        presentationCancellation.Cancel();

        var action = () => provider.AuthenticateAsync((_, _, _) =>
            Task.FromCanceled(presentationCancellation.Token));

        await action.Should().ThrowAsync<OperationCanceledException>();
        pollingToken.IsCancellationRequested.Should().BeTrue();
    }

    private static AuthSession Session() => new()
    {
        Uuid = "profile-id",
        Username = "OnlinePlayer",
        AccessToken = "access-sentinel",
        RefreshToken = "refresh-sentinel",
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
            await Task.Delay(1);
        condition().Should().BeTrue();
    }

    private sealed class CallbackAuthenticator : IAuthenticator
    {
        private readonly DeviceCodeCallback _callback;
        private readonly Func<CancellationToken, Task<AuthSession>> _authentication;

        public CallbackAuthenticator(DeviceCodeCallback callback, Task<AuthSession> authentication)
            : this(callback, _ => authentication)
        {
        }

        public CallbackAuthenticator(
            DeviceCodeCallback callback,
            Func<CancellationToken, Task<AuthSession>> authentication)
        {
            _callback = callback;
            _authentication = authentication;
        }

        public Task<AuthSession> AuthenticateAsync(
            AuthenticateMode mode = AuthenticateMode.Interactive,
            CancellationToken ct = default)
        {
            _callback("ABCD-EFGH", "https://microsoft.com/link");
            return _authentication(ct);
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> HasValidSessionAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class StubAuthenticator(Task<AuthSession> authentication) : IAuthenticator
    {
        public Task<AuthSession> AuthenticateAsync(
            AuthenticateMode mode = AuthenticateMode.Interactive,
            CancellationToken ct = default) => authentication;

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> HasValidSessionAsync(CancellationToken ct = default) => Task.FromResult(false);
    }
}
