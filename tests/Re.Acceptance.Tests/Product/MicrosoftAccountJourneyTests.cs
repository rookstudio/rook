extern alias platformlocal;

using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Application.Launching;
using Re.Cli;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;
using ReLib.Auth.Abstractions;
using ReLib.Auth.Microsoft.DeviceCodeFlow;
using Respect.CommandLine;
using Spectre.Console;
using CliApp = Re.Cli.App;
using SqliteAppStore = platformlocal::Re.Platform.Local.SqliteAppStore;

namespace Re.Acceptance.Tests.Product;

public sealed class MicrosoftAccountJourneyTests
{
    private const string InitialAccess = "acceptance-initial-access-7193";
    private const string InitialRefresh = "acceptance-initial-refresh-2907";
    private const string RotatedAccess = "acceptance-rotated-access-5581";
    private const string RotatedRefresh = "acceptance-rotated-refresh-4319";
    private static readonly string[] Secrets =
        [InitialAccess, InitialRefresh, RotatedAccess, RotatedRefresh];

    [Fact]
    public async Task LoginRestartRefreshAndLaunchKeepRefreshCredentialConfined()
    {
        using var fixture = new JourneyFixture();
        var loginProvider = new ControllableLoginProvider(Session(InitialAccess, InitialRefresh));
        var refreshProvider = new RecordingRefreshProvider();
        string accountId;
        string oldReference;

        await using (var first = await fixture.StartAsync(loginProvider, refreshProvider))
        {
            var challenge = first.RunAsync("--json", "minecraft", "account", "login", "microsoft");
            await loginProvider.ChallengeReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            loginProvider.Present("ABCD-EFGH", "https://microsoft.com/link");
            await loginProvider.ChallengePresented.Task.WaitAsync(TimeSpan.FromSeconds(5));
            challenge.IsCompleted.Should().BeFalse("the typed challenge precedes provider completion");
            loginProvider.Complete();

            var loggedIn = await challenge;
            loggedIn.Exit.Should().Be(0, loggedIn.Visible);
            loggedIn.Prompt.Should().Contain("ABCD-EFGH").And.Contain("microsoft.com/link");
            AssertSecretFree(loggedIn.Visible);
            loginProvider.AuthenticationCalls.Should().Be(1);

            var account = (await first.Accounts.ListAsync()).Should().ContainSingle().Subject;
            accountId = account.Id;
            account.CredentialHandle.Should().NotBeNull();
            oldReference = account.CredentialHandle!;
            oldReference.Should().NotContain(InitialAccess).And.NotContain(InitialRefresh);
            first.Vault.Contains(oldReference).Should().BeTrue();
            await first.Accounts.SelectAsync(accountId);
        }

        loginProvider.AuthenticationCalls.Should().Be(1);
        await using var second = await fixture.StartAsync(null, refreshProvider);
        var selected = await second.Accounts.GetSelectedAsync();
        selected.Should().NotBeNull();
        selected!.Id.Should().Be(accountId);
        selected.CredentialHandle.Should().Be(oldReference);
        second.Vault.Contains(oldReference).Should().BeTrue("restart reuses the cached opaque bundle");
        refreshProvider.Calls.Should().Be(0, "restart must not refresh silently");
        second.Vault.Operations.Clear();

        var refreshed = await second.RunAsync("--json", "minecraft", "account", "refresh", accountId);
        refreshed.Exit.Should().Be(0, refreshed.Visible);
        AssertSecretFree(refreshed.Visible);
        refreshProvider.Calls.Should().Be(1);
        refreshProvider.Observed.Should().ContainSingle().Which.Should().Be((InitialAccess, InitialRefresh));
        var rotated = await second.Accounts.GetAsync(accountId);
        rotated.Should().NotBeNull();
        rotated!.CredentialHandle.Should().NotBe(oldReference);
        second.Vault.Operations.Should().ContainInOrder("store", "metadata", "delete");
        second.Vault.Contains(oldReference).Should().BeFalse();
        second.Vault.Contains(rotated.CredentialHandle!).Should().BeTrue();

        var installed = await second.RunAsync(
            "minecraft", "instance", "create", "Acceptance Journey", "--game-version", "1.20.1");
        installed.Exit.Should().Be(0, installed.Visible);
        var launched = await second.RunAsync(
            "minecraft", "instance", "launch", "acceptance-journey", "--allow-launch");

        launched.Exit.Should().Be(0, launched.Visible);
        second.Process.Starts.Should().Be(1);
        second.Process.Arguments.Should().Contain(RotatedAccess).And.NotContain(RotatedRefresh);
        second.Process.SecretReferences.Should().ContainSingle();
        second.Process.SecretReferences.Single().Value.Should().StartWith("secret-alias/")
            .And.NotBe(rotated.CredentialHandle);
        await new AliasProbe().VerifyAsync(second.Vault);
        AssertSecretFree(launched.Visible);
        second.Process.DeleteRecord();
        AssertRefreshSecretFree(await fixture.PersistedTextAsync(second));
    }

    [Fact]
    public async Task CancelledLoginLeavesNoAccountOrCredential()
    {
        using var fixture = new JourneyFixture();
        var provider = new ControllableLoginProvider(Session(InitialAccess, InitialRefresh));
        await using var launcher = await fixture.StartAsync(provider, new RecordingRefreshProvider());
        using var cancellation = new CancellationTokenSource();

        var login = launcher.RunAsync(cancellation.Token, "--json", "minecraft", "account", "login", "microsoft");
        await provider.ChallengeReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        provider.Present("IJKL-MNOP", "https://microsoft.com/link");
        await provider.ChallengePresented.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        var result = await login;
        result.Exit.Should().NotBe(0);
        (await launcher.Accounts.ListAsync()).Should().BeEmpty();
        launcher.Vault.Count.Should().Be(0);
        AssertSecretFree(result.Visible);
        AssertSecretFree(await fixture.PersistedTextAsync(launcher));
    }

    [Fact]
    public async Task ExpiredAccountRefreshesTransparentlyOnLaunchWithoutAnExplicitRefresh()
    {
        using var fixture = new JourneyFixture();
        var loginProvider = new ControllableLoginProvider(
            Session(InitialAccess, InitialRefresh, DateTimeOffset.UtcNow.AddMinutes(-5)));
        var refreshProvider = new RecordingRefreshProvider();

        await using var launcher = await fixture.StartAsync(loginProvider, refreshProvider);
        var challenge = launcher.RunAsync("--json", "minecraft", "account", "login", "microsoft");
        await loginProvider.ChallengeReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        loginProvider.Present("WXYZ-1234", "https://microsoft.com/link");
        await loginProvider.ChallengePresented.Task.WaitAsync(TimeSpan.FromSeconds(5));
        loginProvider.Complete();
        (await challenge).Exit.Should().Be(0);

        var account = (await launcher.Accounts.ListAsync()).Should().ContainSingle().Subject;
        account.ExpiryUtc.Should().BeBefore(DateTimeOffset.UtcNow, "the login credential is already spent");
        await launcher.Accounts.SelectAsync(account.Id);

        var installed = await launcher.RunAsync(
            "minecraft", "instance", "create", "Acceptance Journey", "--game-version", "1.20.1");
        installed.Exit.Should().Be(0, installed.Visible);

        // No explicit `account refresh` — the launch itself must rotate the spent credential.
        var launched = await launcher.RunAsync(
            "minecraft", "instance", "launch", "acceptance-journey", "--allow-launch");

        launched.Exit.Should().Be(0, launched.Visible);
        refreshProvider.Calls.Should().Be(1, "an expired credential is refreshed transparently at launch");
        refreshProvider.Observed.Should().ContainSingle().Which.Should().Be((InitialAccess, InitialRefresh));
        launcher.Process.Starts.Should().Be(1);
        launcher.Process.Arguments.Should().Contain(RotatedAccess).And.NotContain(InitialAccess);
        AssertSecretFree(launched.Visible);
        launcher.Process.DeleteRecord();
        AssertRefreshSecretFree(await fixture.PersistedTextAsync(launcher));
    }

    private static AuthSession Session(string access, string refresh) =>
        Session(access, refresh, DateTimeOffset.UtcNow.AddHours(1));

    private static AuthSession Session(string access, string refresh, DateTimeOffset expiry) => new()
    {
        Uuid = "550e8400-e29b-41d4-a716-446655440000",
        Username = "JourneyPlayer",
        AccessToken = access,
        RefreshToken = refresh,
        ExpiryUtc = expiry,
    };

    private static void AssertSecretFree(string text)
    {
        foreach (var secret in Secrets)
            text.Should().NotContain(secret);
    }

    private static void AssertRefreshSecretFree(string text)
    {
        text.Should().NotContain(InitialRefresh).And.NotContain(RotatedRefresh);
    }

    private sealed class ControllableLoginProvider(AuthSession session)
    {
        private DeviceCodeCallback? _callback;
        private readonly TaskCompletionSource<AuthSession> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ChallengeReady { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ChallengePresented { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int AuthenticationCalls { get; private set; }

        public MicrosoftAccountLoginProvider Create() => new(callback =>
        {
            _callback = callback;
            ChallengeReady.TrySetResult();
            return new Authenticator(this);
        });

        public void Present(string code, string uri)
        {
            _callback.Should().NotBeNull();
            _callback!(code, uri);
            ChallengePresented.TrySetResult();
        }

        public void Complete() => _completion.TrySetResult(session);

        private sealed class Authenticator(ControllableLoginProvider owner) : IAuthenticator
        {
            public Task<AuthSession> AuthenticateAsync(
                AuthenticateMode mode = AuthenticateMode.Interactive,
                CancellationToken ct = default)
            {
                owner.AuthenticationCalls++;
                return owner._completion.Task.WaitAsync(ct);
            }

            public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;
            public Task<bool> HasValidSessionAsync(CancellationToken ct = default) => Task.FromResult(false);
        }
    }

    private sealed class RecordingRefreshProvider : IMinecraftAccountProviderAdapter
    {
        public string Provider => MinecraftAccountProviders.Microsoft;
        public int Calls { get; private set; }
        public List<(string Access, string? Refresh)> Observed { get; } = [];

        public Task<ProviderRefreshResult> RefreshAsync(
            MinecraftCredentialBundle current,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            Observed.Add((current.AccessToken, current.RefreshToken));
            return Task.FromResult(new ProviderRefreshResult(
                "550e8400-e29b-41d4-a716-446655440000",
                "JourneyPlayer",
                DateTimeOffset.UtcNow.AddHours(2),
                new MinecraftCredentialBundle
                {
                    AccessToken = RotatedAccess,
                    RefreshToken = RotatedRefresh,
                }));
        }
    }

    private sealed class AliasProbe
    {
        private readonly LaunchSecretBroker _broker = new();

        public async Task VerifyAsync(RecordingVault source)
        {
            var projection = MinecraftAccessTokenProjection.Create(source, source.ReferenceAt(0));
            var material = new LaunchSecretMaterial(
                new PluginId("provider"),
                projection,
                source.ReferenceAt(0),
                MinecraftLaunch.AccessToken);
            using var lease = _broker.Mint(
                material, LaunchPlugin.Id, "journey-alias", TimeSpan.FromMinutes(1));
            var replayView = lease.Vault;
            var alias = lease.Alias;
            (await replayView.UseAsync(alias, Task.FromResult)).Should().Be(RotatedAccess);
            await RefusedAsync(replayView, alias);

            using var foreignConsumer = _broker.Mint(
                material, new PluginId("foreign.consumer"), "journey-foreign", TimeSpan.FromMinutes(1));
            using var foreignOperation = _broker.Mint(
                material, LaunchPlugin.Id, "foreign-operation", TimeSpan.FromMinutes(1));
            using var valid = _broker.Mint(
                material, LaunchPlugin.Id, "journey-foreign", TimeSpan.FromMinutes(1));
            await RefusedAsync(foreignConsumer.Vault, valid.Alias);
            await RefusedAsync(foreignOperation.Vault, valid.Alias);
            (await valid.Vault.UseAsync(valid.Alias, Task.FromResult)).Should().Be(RotatedAccess);
        }

        private static async Task RefusedAsync(ISecretVault vault, SecretRef reference)
        {
            var use = () => vault.UseAsync(reference, Task.FromResult);
            await use.Should().ThrowAsync<InvalidOperationException>();
        }
    }

    private sealed class JourneyFixture : IDisposable
    {
        public JourneyFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "re-account-journey", Guid.NewGuid().ToString("N"));
            Database = Path.Combine(Root, "product.db");
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }
        public string Database { get; }
        public RecordingVault Vault { get; } = new();

        public async Task<JourneyLauncher> StartAsync(
            ControllableLoginProvider? login,
            RecordingRefreshProvider refresh)
        {
            var store = new MetadataRecordingStore(new SqliteAppStore(Database), Vault.Operations);
            var accounts = new MinecraftAccountRepository(store);
            var events = new RecordingEvents();
            var prompt = new RecordingPrompt();
            var host = new PluginHost(
                store, events, new InMemoryJobs(), Vault, prompt: prompt);
            host.AddPlugin(new PluginId("test.vocabulary"), new VocabularyPlugin(), TrustLevel.Trusted);
            var process = new LaunchProbe();
            host.AddPlugin(LaunchPlugin.Id, new LaunchPlugin(process), TrustLevel.Signed);
            var launch = new LaunchWorkflow(
                host,
                new KernelWorkspace(Path.Combine(Root, "kernel")),
                operationNonce: () => "acceptance-operation");
            host.AddPlugin(
                CliApp.AccountProductPlugin.Id,
                new CliApp.AccountProductPlugin(
                    accounts,
                    launch: launch,
                    microsoft: login?.Create(),
                    microsoftRefresh: refresh),
                TrustLevel.Signed);
            await host.BuildAsync();
            Directory.CreateDirectory(Path.Combine(Root, "kernel", "world", "acceptance-journey"));
            return new JourneyLauncher(host, accounts, Vault, process, events, prompt);
        }

        public async Task<string> PersistedTextAsync(JourneyLauncher launcher)
        {
            var text = new StringBuilder();
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                text.Append(Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)));
            text.Append(JsonSerializer.Serialize(launcher.Events.Values));
            text.Append(JsonSerializer.Serialize(launcher.Process.Result));
            return text.ToString();
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class JourneyLauncher : IAsyncDisposable
    {
        private readonly StringWriter _output = new();
        private readonly StringWriter _error = new();
        private readonly PluginHost _host;
        private readonly CommandLineApplication _app;

        public JourneyLauncher(
            PluginHost host,
            MinecraftAccountRepository accounts,
            RecordingVault vault,
            LaunchProbe process,
            RecordingEvents events,
            RecordingPrompt prompt)
        {
            _host = host;
            Accounts = accounts;
            Vault = vault;
            Process = process;
            Events = events;
            Prompt = prompt;
            _app = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl-test",
                StandardOutput = _output,
                StandardError = _error,
                Terminal = TerminalCapabilities.Plain,
            });
        }

        public MinecraftAccountRepository Accounts { get; }
        public RecordingVault Vault { get; }
        public LaunchProbe Process { get; }
        public RecordingEvents Events { get; }
        private RecordingPrompt Prompt { get; }

        public Task<Run> RunAsync(params string[] args) => RunAsync(CancellationToken.None, args);

        public async Task<Run> RunAsync(CancellationToken ct, params string[] args)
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
                var exit = await _app.RunAsync(args, ct);
                return new Run(exit, _output.ToString(), _error.ToString(), Prompt.Text);
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _host.DeactivateAsync();
            _output.Dispose();
            _error.Dispose();
        }
    }

    private sealed record Run(int Exit, string Output, string Error, string Prompt)
    {
        public string Visible => Output + Error + Prompt;
    }

    private sealed class RecordingPrompt : IPrompt
    {
        private readonly StringBuilder _text = new();
        public string Text => _text.ToString();

        public Task<bool> ConfirmAsync(
            string question,
            bool defaultValue = false,
            CancellationToken ct = default) => Task.FromResult(defaultValue);

        public Task<string?> AskAsync(
            string label,
            string? defaultValue = null,
            CancellationToken ct = default) => Task.FromResult(defaultValue);

        public Task<int?> SelectAsync(
            string label,
            IReadOnlyList<string> options,
            CancellationToken ct = default) => Task.FromResult<int?>(null);

        public Task ShowAsync(
            string title,
            IReadOnlyList<string> lines,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _text.AppendLine(title);
            foreach (var line in lines)
                _text.AppendLine(line);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingVault : ISecretVault
    {
        private readonly Dictionary<SecretRef, string> _values = [];
        private int _next;
        public List<string> Operations { get; } = [];
        public int Count => _values.Count;

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Operations.Add("store");
            var reference = new SecretRef($"opaque-{++_next}");
            _values.Add(reference, value);
            return Task.FromResult(reference);
        }

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return use(_values[Inner(reference)]);
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Operations.Add("delete");
            _values.Remove(Inner(reference));
            return Task.CompletedTask;
        }

        public SecretRef ReferenceAt(int index) => _values.Keys
            .OrderBy(reference => reference.Value, StringComparer.Ordinal)
            .ElementAt(index);

        public bool Contains(string reference) => _values.ContainsKey(Inner(new SecretRef(reference)));

        private static SecretRef Inner(SecretRef reference)
        {
            var prefix = CliApp.AccountProductPlugin.Id.Value + "/";
            return new SecretRef(reference.Value.StartsWith(prefix, StringComparison.Ordinal)
                ? reference.Value[prefix.Length..]
                : reference.Value);
        }
    }

    private sealed class MetadataRecordingStore(IStore inner, List<string> operations) : IStore
    {
        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class =>
            inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
        {
            if (entity.Kind == "account:minecraft")
                operations.Add("metadata");
            return inner.SetAsync(entity, value, ct);
        }

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class =>
            inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class => inner.QueryAsync<T>(ct);
    }

    private sealed class RecordingEvents : IEvents
    {
        private readonly InMemoryEvents _inner = new();
        public List<string> Values { get; } = [];

        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler)
            where TEvent : class => _inner.Subscribe(handler);

        public Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default)
            where TEvent : class
        {
            Values.Add(JsonSerializer.Serialize(evt));
            return _inner.PublishAsync(evt, ct);
        }
    }

    private sealed class VocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var policy = new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                TrustLevel.Signed,
                WireMode.Serializable);
            builder.DefineExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds, policy);
            builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, policy);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LaunchPlugin(LaunchProbe process) : IPlugin
    {
        public static readonly PluginId Id = new("eco.minecraft");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(MinecraftPlugin.Kind, [Aspects.Launchable], "Journey launch"));
            builder.Export<ILaunchable>(_ => process);
            builder.Export<IStorageBoundaryProvider>(_ => new StorageBoundary());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class StorageBoundary : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)], []));
    }

    private sealed class LaunchProbe : ILaunchable
    {
        public int Starts { get; private set; }
        public List<string> Arguments { get; } = [];
        public List<SecretRef> SecretReferences { get; } = [];
        public string Record { get; } = Path.Combine(
            Path.GetTempPath(), "re-account-process-" + Guid.NewGuid().ToString("N"));
        public ProcessOutcome? Result { get; private set; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) => Task.FromResult(new LaunchDescription(
            "/bin/sh",
            [MinecraftLaunch.AccessToken],
            subject.Id,
            new Dictionary<string, string>(),
            new Dictionary<string, SecretRef>(),
            ProcessOwnership.Platform,
            null));

        public async Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            var pair = approved.Secrets.Should().ContainSingle().Subject;
            SecretReferences.Add(pair.Value);
            Result = await starter.StartAsync(new ProcessSpec(
                "/bin/sh",
                ["-c", $"printf '%s\\n' \"$1\" > '{Record}'", "probe", MinecraftLaunch.AccessToken],
                subject.Id,
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                new Dictionary<string, SecretRef>(approved.Secrets),
                WaitForExit: true,
                new Dictionary<string, string>(),
                ProcessOwnership.Platform), ct);
            if (File.Exists(Record))
                Arguments.AddRange(await File.ReadAllLinesAsync(Record, ct));
            return Result;
        }

        public void DeleteRecord()
        {
            if (File.Exists(Record))
                File.Delete(Record);
        }
    }
}
