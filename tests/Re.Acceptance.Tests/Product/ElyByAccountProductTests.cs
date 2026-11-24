
using FluentAssertions;
using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Cli;
using Re.Host;
using Re.Testing;
using ReLib.Auth.Abstractions;
using ReLib.Auth.ElyBy;
using Respect.CommandLine;
using Spectre.Console;
using CliApp = Re.Cli.App;

namespace Re.Acceptance.Tests.Product;

public sealed class ElyByAccountProductTests
{
    private const string AccessToken = "elyby-access-secret-sentinel";
    private const string RefreshToken = "elyby-refresh-secret-sentinel";

    [Fact]
    public async Task JsonLoginPresentsChallengeOnlyOnPromptAndStoresNoPlaintextMetadata()
    {
        var authentication = new TaskCompletionSource<AuthSession>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ElyByDeviceCodeCallback? callback = null;
        var elyby = new ElyByAccountLoginProvider(value =>
        {
            callback = value;
            return new StubAuthenticator(authentication.Task);
        });
        var promptOutput = new StringWriter();
        var output = new StringWriter();
        var error = new StringWriter();
        var store = new InMemoryStore();
        var accounts = new MinecraftAccountRepository(store);
        var host = new PluginHost(
            store, new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault(),
            prompt: new TerminalPrompt(new StringReader(string.Empty), promptOutput));
        host.AddPlugin(
            CliApp.AccountProductPlugin.Id,
            new CliApp.AccountProductPlugin(accounts, elyby: elyby),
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
            var run = app.RunAsync(["--json", "minecraft", "account", "login", "elyby"]);
            await WaitUntilAsync(() => callback is not null);
            callback!("ABCD-EFGH", "https://ely.by/link");
            await WaitUntilAsync(() => promptOutput.ToString().Contains("ABCD-EFGH"));
            authentication.SetResult(Session());

            (await run).Should().Be(0);
        }
        finally
        {
            AnsiConsole.Console = previous;
            await host.DeactivateAsync();
        }

        output.ToString().Should().Contain("\"status\":\"Success\"")
            .And.Contain("OnlinePlayer")
            .And.NotContain("ABCD-EFGH")
            .And.NotContain("ely.by/link")
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken)
            .And.NotContain("credentialHandle");
        promptOutput.ToString().Should().Contain("ABCD-EFGH").And.Contain("ely.by/link")
            .And.NotContain(AccessToken).And.NotContain(RefreshToken);

        var account = (await accounts.ListAsync()).Should().ContainSingle().Subject;
        account.Provider.Should().Be(MinecraftAccountProviders.ElyBy);
        account.Username.Should().Be("OnlinePlayer");
        account.CredentialHandle.Should().NotBeNull();
        System.Text.Json.JsonSerializer.Serialize(account)
            .Should().NotContain(AccessToken).And.NotContain(RefreshToken);
    }

    [Fact]
    public async Task MissingConfigurationReturnsStableFailureWithoutPrompting()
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
            new CliApp.AccountProductPlugin(new MinecraftAccountRepository(store)),
            TrustLevel.Signed);
        await host.BuildAsync();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl-test",
            StandardOutput = output,
            StandardError = error,
            Terminal = TerminalCapabilities.Plain,
        });
        try
        {
            var exit = await app.RunAsync(["--json", "minecraft", "account", "login", "elyby"]);
            exit.Should().Be(1);
        }
        finally
        {
            await host.DeactivateAsync();
        }

        output.ToString().Should().Contain("account.elyby.not-configured")
            .And.Contain("Ely.by sign-in is not configured");
        promptOutput.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task RefreshRotatesCredentialsAndReturnsOnlySafeMetadata()
    {
        const string oldAccessToken = "old-elyby-access-sentinel";
        const string oldRefreshToken = "old-elyby-refresh-sentinel";
        const string newAccessToken = "new-elyby-access-sentinel";
        const string newRefreshToken = "new-elyby-refresh-sentinel";
        var vault = new TestVault();
        var provider = new StubRefreshProvider(current =>
        {
            current.AccessToken.Should().Be(oldAccessToken);
            current.RefreshToken.Should().Be(oldRefreshToken);
            return Task.FromResult(Refreshed(newAccessToken, newRefreshToken));
        });
        await using var harness = await RefreshHarness.StartAsync(vault, provider);
        var original = await harness.SeedElyByAsync(oldAccessToken, oldRefreshToken);

        var result = await harness.RefreshAsync(original.Id);

        result.Exit.Should().Be(0, result.Output + result.Error);
        result.Output.Should().Contain("\"status\":\"Success\"")
            .And.Contain(original.Id)
            .And.Contain("elyby")
            .And.Contain("RefreshedPlayer")
            .And.NotContain("credentialHandle")
            .And.NotContain(oldAccessToken)
            .And.NotContain(oldRefreshToken)
            .And.NotContain(newAccessToken)
            .And.NotContain(newRefreshToken);
        provider.Calls.Should().Be(1);

        var updated = await harness.Accounts.GetAsync(original.Id);
        updated!.CredentialHandle.Should().NotBe(original.CredentialHandle);
        updated.Username.Should().Be("RefreshedPlayer");
        vault.Contains(original.CredentialHandle!).Should().BeFalse();
        (await vault.ReadAsync(updated.CredentialHandle!))
            .Should().Contain(newAccessToken).And.Contain(newRefreshToken);
    }

    [Fact]
    public async Task RefreshWithoutProviderReturnsStableNotConfiguredCode()
    {
        await using var harness = await RefreshHarness.StartAsync(new TestVault(), null);
        var account = await harness.SeedElyByAsync(AccessToken, RefreshToken);

        var result = await harness.RefreshAsync(account.Id);

        result.Exit.Should().Be(1);
        result.Output.Should().Contain("account.elyby.not-configured")
            .And.Contain("Ely.by account refresh is not configured")
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken);
    }

    [Fact]
    public async Task RefreshProviderFailureSanitizesTokenSentinel()
    {
        const string leaked = "elyby-provider-refresh-token-sentinel";
        var provider = new StubRefreshProvider(_ =>
            Task.FromException<ProviderRefreshResult>(new Exception(leaked)));
        await using var harness = await RefreshHarness.StartAsync(new TestVault(), provider);
        var account = await harness.SeedElyByAsync(AccessToken, RefreshToken);

        var result = await harness.RefreshAsync(account.Id);

        result.Exit.Should().Be(1);
        (result.Output + result.Error).Should().NotContain(leaked)
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken);
        result.Output.Should().Contain("account.elyby.internal-failure")
            .And.Contain("could not be refreshed safely");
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

    private sealed record Run(int Exit, string Output, string Error);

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

        public string Provider => MinecraftAccountProviders.ElyBy;

        public Task<ProviderRefreshResult> RefreshAsync(
            MinecraftCredentialBundle current,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return refresh(current);
        }
    }

    private sealed class TestVault : ISecretVault
    {
        private readonly Dictionary<SecretRef, string> _values = new();
        private int _next;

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
            return use(_values[reference]);
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _values.Remove(reference);
            return Task.CompletedTask;
        }

        public bool Contains(string reference) => _values.ContainsKey(InnerReference(reference));

        public Task<string> ReadAsync(string reference) => UseAsync(
            InnerReference(reference), Task.FromResult);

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
                new CliApp.AccountProductPlugin(accounts, elyByRefresh: provider),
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

        public async Task<MinecraftAccount> SeedElyByAsync(string accessToken, string refreshToken)
        {
            var reference = await Vault.StoreAsync(MinecraftCredentialBundleCodec.Serialize(
                new MinecraftCredentialBundle
                {
                    AccessToken = accessToken,
                    RefreshToken = refreshToken,
                }));
            var account = new MinecraftAccount
            {
                Id = "elyby:original-profile",
                Provider = MinecraftAccountProviders.ElyBy,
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
                return new Run(exit, _output.ToString(), _error.ToString());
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
