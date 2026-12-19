using Re.Accounts;
using Re.Application;
using Re.Application.Api;
using Re.Application.Product;
using Re.Product;
using Re.Testing;

namespace Rook.Desktop.Core.Tests.Support;

/// <summary>Builds a real in-process <see cref="ApplicationRuntime"/> with one target-switch game
/// and one prompt-producing account provider. No daemon socket and no Core test double is used.</summary>
internal sealed class InProcessRuntimeFixture
{
    public const string GameId = "eco:test";
    public const string ProviderId = "prompt-provider";

    private InProcessRuntimeFixture(
        ApplicationRuntime runtime,
        PromptAccountProvider provider)
    {
        Runtime = runtime;
        Provider = provider;
    }

    public ApplicationRuntime Runtime { get; }

    public PromptAccountProvider Provider { get; }

    public static InProcessRuntimeFixture Create(IModuleCatalogSource? modules = null)
    {
        var games = new GameStatusRegistry();
        games.Add(new SwitchableGame());
        var providers = new AccountProviderRegistry();
        var provider = new PromptAccountProvider(ProviderId, "Prompt Provider");
        providers.Register(provider);
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var vault = new InMemorySecretVault();
        var service = new AccountService(accounts, providers, () => vault);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = games,
            Targets = new GameTargetRegistry(games),
            Accounts = accounts,
            AccountService = service,
            AccountProviders = providers,
            AccountBroker = service,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Modules = modules,
        });
        return new InProcessRuntimeFixture(runtime, provider);
    }
}

internal sealed class SwitchableGame : IGameStatus, IGameTargetSwitch
{
    private readonly List<GameTarget> _targets =
    [
        new GameTarget(
            InProcessRuntimeFixture.GameId,
            "Test Game",
            "main",
            "Main",
            GameTargetKind.Instance,
            GameTargetIsolation.Isolated,
            "1.0",
            1,
            Active: true)
        {
            Capabilities = [GameTargetCapabilities.Launch],
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        },
        new GameTarget(
            InProcessRuntimeFixture.GameId,
            "Test Game",
            "alt",
            "Alt",
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            "1.0",
            0,
            Active: false)
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        },
    ];

    public string Id => InProcessRuntimeFixture.GameId;

    public string DisplayName => "Test Game";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = new GameStatus(
            Id,
            DisplayName,
            true,
            "ready",
            [new ReadinessStep("Setup", true, null)],
            Next: null)
        {
            Capabilities = new GameCapabilities
            {
                CanLaunch = true,
                ContributesInstances = true,
                ManagesInstall = true,
            },
            InstallState = LauncherGameInstallState.Installed,
            SelectedInstanceId = "main",
            Instances =
            [
                new LauncherInstanceView(
                    "main", "Main", Id, "1.0", Selected: true, Installed: true,
                    PendingInstall: false, AccountId: null),
            ],
            Targets = _targets.ToArray(),
        };
        return Task.FromResult(status);
    }

    public Task<GameTarget> SelectTargetAsync(string targetId, CancellationToken ct = default)
    {
        var index = _targets.FindIndex(target =>
            string.Equals(target.Id, targetId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            throw new GameTargetException(GameTargetErrorCodes.NoTarget, "missing target");
        for (var i = 0; i < _targets.Count; i++)
        {
            var active = i == index;
            if (_targets[i].Active != active)
                _targets[i] = _targets[i] with { Active = active };
        }
        return Task.FromResult(_targets[index]);
    }
}

internal sealed class PromptAccountProvider(
    string id,
    string displayName,
    bool confirmSecret = false) : IAccountProvider
{
    public string Id { get; } = id;

    public string DisplayName { get; } = displayName;

    public IReadOnlyCollection<string> Capabilities { get; } = ["game-session"];

    public async Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default)
    {
        var credentials = await request.AskCredentials!(
            new AccountCredentialRequest(Id, null, true, false, false, "sign in"),
            ct).ConfigureAwait(false);
        if (credentials is null)
            throw new AccountProviderException("cancelled", "no credentials");
        var secret = await request.AskSecret!("API key", "paste key", ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(secret))
            throw new AccountProviderException("cancelled", "no secret");
        if (confirmSecret)
        {
            var confirmation = await request.AskSecret!("Confirm API key", "paste key again", ct)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(confirmation))
                throw new AccountProviderException("cancelled", "no confirmation");
        }
        return new AccountLoginResult(
            new AccountDraft(
                $"{Id}-{credentials.Username.ToLowerInvariant()}",
                credentials.Username,
                ProfileId: $"{Id}-profile"),
            new AccountCredential { AccessToken = secret });
    }

    public Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default) =>
        Task.FromResult(new AccountLoginResult(
            new AccountDraft(account.Id, account.Username, account.ProfileId),
            new AccountCredential { AccessToken = "rotated-secret-token" }));
}
