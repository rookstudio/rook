extern alias platformlocal;

using FluentAssertions;
using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Host;
using Re.Testing;
using ReLib.Auth.Abstractions;
using ReLib.Auth.Microsoft.DeviceCodeFlow;
using Respect.CommandLine;
using Spectre.Console;
using CliApp = Re.Cli.App;
using PlatformSecrets = platformlocal::Re.Platform.Local.Secrets;

namespace Re.Acceptance.Tests.Product;

public sealed class MicrosoftAccountProductTests
{
    private const string AccessToken = "access-secret-sentinel";
    private const string RefreshToken = "refresh-secret-sentinel";

    [Fact]
    public async Task JsonLoginPresentsChallengeOnlyOnPromptAndStoresNoPlaintextMetadata()
    {
        var authentication = new TaskCompletionSource<AuthSession>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        DeviceCodeCallback? callback = null;
        var microsoft = new MicrosoftAccountLoginProvider(value =>
        {
            callback = value;
            return new StubAuthenticator(authentication.Task);
        });
        var input = new StringReader(string.Empty);
        var promptOutput = new StringWriter();
        var output = new StringWriter();
        var error = new StringWriter();
        var store = new InMemoryStore();
        var vault = new InMemorySecretVault();
        var accounts = new MinecraftAccountRepository(store);
        var host = new PluginHost(
            store, new InMemoryEvents(), new InMemoryJobs(), vault,
            prompt: new TerminalPrompt(input, promptOutput));
        host.AddPlugin(
            CliApp.AccountProductPlugin.Id,
            new CliApp.AccountProductPlugin(accounts, microsoft: microsoft),
            TrustLevel.Signed);
        await host.BuildAsync();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl-test",
            StandardOutput = output,
            StandardError = error,
            Terminal = TerminalCapabilities.Plain,
        });
        var previous = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
        });
        try
        {
            var run = app.RunAsync(["--json", "minecraft", "account", "login", "microsoft"]);
            await WaitUntilAsync(() => callback is not null);
            callback!("ABCD-EFGH", "https://microsoft.com/link");
            await WaitUntilAsync(() => promptOutput.ToString().Contains("ABCD-EFGH"));
            authentication.SetResult(Session());

            (await run).Should().Be(0);
        }
        finally
        {
            AnsiConsole.Console = previous;
            await host.DeactivateAsync();
        }

        var stdout = output.ToString();
        stdout.Should().Contain("\"status\":\"Success\"")
            .And.Contain("OnlinePlayer")
            .And.NotContain("ABCD-EFGH")
            .And.NotContain("microsoft.com/link")
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken)
            .And.NotContain("credentialHandle");
        promptOutput.ToString().Should().Contain("ABCD-EFGH").And.Contain("microsoft.com/link")
            .And.NotContain(AccessToken).And.NotContain(RefreshToken);
        error.ToString().Should().NotContain(AccessToken).And.NotContain(RefreshToken);

        var account = (await accounts.ListAsync()).Should().ContainSingle().Subject;
        account.Provider.Should().Be(MinecraftAccountProviders.Microsoft);
        account.Username.Should().Be("OnlinePlayer");
        account.CredentialHandle.Should().NotBeNull();
        var serialized = System.Text.Json.JsonSerializer.Serialize(account);
        serialized.Should().NotContain(AccessToken).And.NotContain(RefreshToken);
    }

    [Fact]
    public async Task ProviderFailureIsSanitizedInJsonOutput()
    {
        const string leaked = "token-response-secret-sentinel";
        var microsoft = new MicrosoftAccountLoginProvider(_ => new StubAuthenticator(
            Task.FromException<AuthSession>(new ReLib.Auth.Microsoft.MicrosoftAuthException(leaked))));

        var result = await RunAsync(microsoft);

        result.Exit.Should().Be(1);
        (result.Output + result.Error + result.Prompt).Should().NotContain(leaked);
        result.Output.Should().Contain("account.microsoft.authentication-failed")
            .And.Contain("Microsoft sign-in did not complete");
    }

    [Fact]
    public async Task MissingConfigurationReturnsStableFailureWithoutPrompting()
    {
        var result = await RunAsync(null);

        result.Exit.Should().Be(1);
        result.Output.Should().Contain("account.microsoft.not-configured")
            .And.Contain("Microsoft sign-in is not configured");
        result.Prompt.Should().BeEmpty();
    }

    [Fact]
    public async Task RefreshRotatesCredentialsAndReturnsOnlySafeMetadata()
    {
        const string oldAccessToken = "old-access-secret-sentinel";
        const string oldRefreshToken = "old-refresh-secret-sentinel";
        const string newAccessToken = "new-access-secret-sentinel";
        const string newRefreshToken = "new-refresh-secret-sentinel";
        var vault = new TestVault();
        var provider = new StubRefreshProvider(current =>
        {
            current.AccessToken.Should().Be(oldAccessToken);
            current.RefreshToken.Should().Be(oldRefreshToken);
            return Task.FromResult(Refreshed(newAccessToken, newRefreshToken));
        });
        await using var harness = await RefreshHarness.StartAsync(vault, provider);
        var original = await harness.SeedMicrosoftAsync(oldAccessToken, oldRefreshToken);

        var result = await harness.RefreshAsync(original.Id);

        result.Exit.Should().Be(0, result.Output + result.Error);
        result.Output.Should().Contain("\"status\":\"Success\"")
            .And.Contain(original.Id)
            .And.Contain("microsoft")
            .And.Contain("RefreshedPlayer")
            .And.Contain("complete")
            .And.NotContain("credentialHandle")
            .And.NotContain(oldAccessToken)
            .And.NotContain(oldRefreshToken)
            .And.NotContain(newAccessToken)
            .And.NotContain(newRefreshToken);
        result.Error.Should().NotContain(oldAccessToken).And.NotContain(oldRefreshToken)
            .And.NotContain(newAccessToken).And.NotContain(newRefreshToken);
        provider.Calls.Should().Be(1);

        var updated = await harness.Accounts.GetAsync(original.Id);
        updated.Should().NotBeNull();
        updated!.CredentialHandle.Should().NotBe(original.CredentialHandle);
        updated.ProfileId.Should().Be("refreshed-profile");
        updated.Username.Should().Be("RefreshedPlayer");
        vault.Contains(original.CredentialHandle!).Should().BeFalse();
        var stored = await vault.ReadAsync(updated.CredentialHandle!);
        stored.Should().Contain(newAccessToken).And.Contain(newRefreshToken)
            .And.NotContain(oldAccessToken).And.NotContain(oldRefreshToken);
    }

    [Fact]
    public async Task RefreshOfflineAccountReturnsUnavailableWithoutCallingProvider()
    {
        var provider = new StubRefreshProvider(_ =>
            Task.FromException<ProviderRefreshResult>(new InvalidOperationException("not expected")));
        await using var harness = await RefreshHarness.StartAsync(new TestVault(), provider);
        const string accountId = "offline:local-player";
        await harness.Accounts.SaveAsync(new MinecraftAccount
        {
            Id = accountId,
            Provider = MinecraftAccountProviders.Offline,
            ProfileId = "local-player",
            Username = "LocalPlayer",
        });

        var result = await harness.RefreshAsync(accountId);

        result.Exit.Should().Be(1);
        result.Output.Should().Contain("account.refresh-unavailable")
            .And.Contain("This account cannot be refreshed");
        provider.Calls.Should().Be(0);
    }

    [Fact]
    public async Task RefreshWithoutProviderReturnsStableNotConfiguredCode()
    {
        await using var harness = await RefreshHarness.StartAsync(new TestVault(), null);
        var account = await harness.SeedMicrosoftAsync(AccessToken, RefreshToken);

        var result = await harness.RefreshAsync(account.Id);

        result.Exit.Should().Be(1);
        result.Output.Should().Contain("account.microsoft.not-configured")
            .And.Contain("Microsoft account refresh is not configured")
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken);
    }

    [Fact]
    public async Task RefreshProviderFailureSanitizesTokenSentinel()
    {
        const string leaked = "provider-refresh-token-secret-sentinel";
        var provider = new StubRefreshProvider(_ =>
            Task.FromException<ProviderRefreshResult>(new Exception(leaked)));
        await using var harness = await RefreshHarness.StartAsync(new TestVault(), provider);
        var account = await harness.SeedMicrosoftAsync(AccessToken, RefreshToken);

        var result = await harness.RefreshAsync(account.Id);

        result.Exit.Should().Be(1);
        (result.Output + result.Error).Should().NotContain(leaked)
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken);
        result.Output.Should().Contain("account.microsoft.internal-failure")
            .And.Contain("could not be refreshed safely");
    }

    [Theory]
    [InlineData(VaultFailure.Unavailable, "account.credential-store-unavailable")]
    [InlineData(VaultFailure.Locked, "account.credential-store-locked")]
    [InlineData(VaultFailure.Missing, "account.credential-missing")]
    public async Task RefreshMapsVaultReadFailuresToStableCodes(
        VaultFailure failure,
        string expectedCode)
    {
        var vault = new TestVault();
        var provider = new StubRefreshProvider(_ => Task.FromResult(Refreshed("unused", "unused")));
        await using var harness = await RefreshHarness.StartAsync(vault, provider);
        var account = await harness.SeedMicrosoftAsync(AccessToken, RefreshToken);
        vault.UseFailure = failure;

        var result = await harness.RefreshAsync(account.Id);

        result.Exit.Should().Be(1);
        result.Output.Should().Contain(expectedCode)
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken);
        result.Error.Should().NotContain(AccessToken).And.NotContain(RefreshToken);
        provider.Calls.Should().Be(0);
    }

    private static ProviderRefreshResult Refreshed(string accessToken, string refreshToken) => new(
        "refreshed-profile",
        "RefreshedPlayer",
        DateTimeOffset.Parse("2026-09-14T00:00:00Z"),
        new MinecraftCredentialBundle
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
        });

    private static async Task<Run> RunAsync(MicrosoftAccountLoginProvider? microsoft)
    {
        var promptOutput = new StringWriter();
        var output = new StringWriter();
        var error = new StringWriter();
        var store = new InMemoryStore();
        var host = new PluginHost(
            store, new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault(),
            prompt: new TerminalPrompt(new StringReader(string.Empty), promptOutput));
        host.AddPlugin(
            CliApp.AccountProductPlugin.Id,
            new CliApp.AccountProductPlugin(
                new MinecraftAccountRepository(store), microsoft: microsoft),
            TrustLevel.Signed);
        await host.BuildAsync();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl-test",
            StandardOutput = output,
            StandardError = error,
            Terminal = TerminalCapabilities.Plain,
        });
        var previous = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
        });
        try
        {
            var exit = await app.RunAsync(["--json", "minecraft", "account", "login", "microsoft"]);
            return new Run(exit, output.ToString(), error.ToString(), promptOutput.ToString());
        }
        finally
        {
            AnsiConsole.Console = previous;
            await host.DeactivateAsync();
        }
    }

    private static AuthSession Session() => new()
    {
        Uuid = "550e8400-e29b-41d4-a716-446655440000",
        Username = "OnlinePlayer",
        AccessToken = AccessToken,
        RefreshToken = RefreshToken,
        ExpiryUtc = DateTimeOffset.Parse("2026-09-13T00:00:00Z"),
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
            await Task.Delay(1);
        condition().Should().BeTrue();
    }

    private sealed record Run(int Exit, string Output, string Error, string Prompt);

    private sealed class StubAuthenticator(Task<AuthSession> authentication) : IAuthenticator
    {
        public Task<AuthSession> AuthenticateAsync(
            AuthenticateMode mode = AuthenticateMode.Interactive,
            CancellationToken ct = default) => authentication;

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> HasValidSessionAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class StubRefreshProvider(
        Func<MinecraftCredentialBundle, Task<ProviderRefreshResult>> refresh)
        : IMinecraftAccountProviderAdapter
    {
        public int Calls { get; private set; }

        public string Provider => MinecraftAccountProviders.Microsoft;

        public Task<ProviderRefreshResult> RefreshAsync(
            MinecraftCredentialBundle current,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return refresh(current);
        }
    }

    public enum VaultFailure
    {
        None,
        Unavailable,
        Locked,
        Missing,
    }

    private sealed class TestVault : ISecretVault
    {
        private readonly Dictionary<SecretRef, string> _values = new();
        private int _next;

        public VaultFailure UseFailure { get; set; }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var reference = new SecretRef($"credential-{++_next}");
            _values[reference] = value;
            return Task.FromResult(reference);
        }

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return UseFailure switch
            {
                VaultFailure.Unavailable => Task.FromException<T>(
                    new PlatformSecrets.SecretVaultUnavailableException("Injected unavailable vault.")),
                VaultFailure.Locked => Task.FromException<T>(
                    new PlatformSecrets.SecretVaultLockedException("Injected locked vault.")),
                VaultFailure.Missing => Task.FromException<T>(
                    new PlatformSecrets.SecretNotFoundException()),
                _ => use(_values[reference]),
            };
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _values.Remove(reference);
            return Task.CompletedTask;
        }

        public bool Contains(string reference) => _values.ContainsKey(InnerReference(reference));

        public Task<string> ReadAsync(string reference) => UseAsync(
            InnerReference(reference),
            Task.FromResult);

        private static SecretRef InnerReference(string reference)
        {
            var prefix = $"{CliApp.AccountProductPlugin.Id.Value}/";
            return new SecretRef(reference.StartsWith(prefix, StringComparison.Ordinal)
                ? reference[prefix.Length..]
                : reference);
        }
    }

    private sealed class RefreshHarness : IAsyncDisposable
    {
        private readonly StringWriter _output;
        private readonly StringWriter _error;

        private RefreshHarness(
            PluginHost host,
            MinecraftAccountRepository accounts,
            TestVault vault,
            Respect.CommandLine.CommandLineApplication app,
            StringWriter output,
            StringWriter error)
        {
            Host = host;
            Accounts = accounts;
            Vault = vault;
            App = app;
            _output = output;
            _error = error;
        }

        private PluginHost Host { get; }
        private TestVault Vault { get; }
        private Respect.CommandLine.CommandLineApplication App { get; }
        public MinecraftAccountRepository Accounts { get; }

        public static async Task<RefreshHarness> StartAsync(
            TestVault vault,
            IMinecraftAccountProviderAdapter? provider)
        {
            var store = new InMemoryStore();
            var accounts = new MinecraftAccountRepository(store);
            var host = new PluginHost(
                store, new InMemoryEvents(), new InMemoryJobs(), vault);
            host.AddPlugin(
                CliApp.AccountProductPlugin.Id,
                new CliApp.AccountProductPlugin(accounts, microsoftRefresh: provider),
                TrustLevel.Signed);
            await host.BuildAsync();
            var output = new StringWriter();
            var error = new StringWriter();
            var app = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl-test",
                StandardOutput = output,
                StandardError = error,
                Terminal = TerminalCapabilities.Plain,
            });
            return new RefreshHarness(host, accounts, vault, app, output, error);
        }

        public async Task<MinecraftAccount> SeedMicrosoftAsync(
            string accessToken,
            string refreshToken)
        {
            var reference = await Vault.StoreAsync(MinecraftCredentialBundleCodec.Serialize(
                new MinecraftCredentialBundle
                {
                    AccessToken = accessToken,
                    RefreshToken = refreshToken,
                }));
            var account = new MinecraftAccount
            {
                Id = "microsoft:original-profile",
                Provider = MinecraftAccountProviders.Microsoft,
                ProfileId = "original-profile",
                Username = "OriginalPlayer",
                ExpiryUtc = DateTimeOffset.Parse("2026-09-13T00:00:00Z"),
                CredentialHandle = $"{CliApp.AccountProductPlugin.Id.Value}/{reference.Value}",
            };
            await Accounts.SaveAsync(account);
            return account;
        }

        public async Task<Run> RefreshAsync(string accountId)
        {
            _output.GetStringBuilder().Clear();
            _error.GetStringBuilder().Clear();
            var previous = AnsiConsole.Console;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(_output),
            });
            try
            {
                var exit = await App.RunAsync(["--json", "minecraft", "account", "refresh", accountId]);
                return new Run(exit, _output.ToString(), _error.ToString(), string.Empty);
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DeactivateAsync();
            _output.Dispose();
            _error.Dispose();
        }
    }
}
