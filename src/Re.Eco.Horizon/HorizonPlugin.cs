using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Horizon;

/// <summary>Horizon as a second real ecosystem. It owns one kind of subject and contributes only
/// the verbs it can honestly serve: describe settings and start the game binary itself. Horizon's
/// launcher remains the owner of installation, preparation and the Microsoft credential store; the
/// kernel starts <c>horizon-client</c>, not an inner <c>horizon-launcher play</c>.</summary>
public sealed class HorizonPlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.horizon");

    /// <summary>This ecosystem's opaque subject kind.</summary>
    public const string Kind = "eco:horizon/instance";

    /// <summary>What the platform cannot promise about a Horizon Play: Horizon owns install,
    /// preparation and the Microsoft session, but the kernel starts the game binary itself.</summary>
    public const string LaunchCaveat =
        "rl starts Horizon's game binary directly. A selected Microsoft account in rl supplies a "
        + "read-once session; otherwise Horizon's launcher is used only to mint one. Neither path "
        + "starts the game. Install, prepare and updates remain Horizon's. Play needs an account "
        + "that owns Minecraft: Java Edition.";

    private readonly IHorizonLauncher _launcher;
    private readonly HorizonSettings _settings;
    private readonly HorizonStorage _storage;
    private readonly HorizonLaunch _launch;

    /// <summary>Creates the ecosystem over the launcher found on this machine.</summary>
    public HorizonPlugin()
        : this(new HorizonLauncherClient(), new HorizonGameLocator(), null)
    {
    }

    /// <summary>Creates the ecosystem over a supplied launcher reader, game layout and optional
    /// platform session source; tests use this without a Horizon install.</summary>
    public HorizonPlugin(
        IHorizonLauncher launcher,
        IHorizonGames? games = null,
        IHorizonSessionSource? sessions = null)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _settings = new HorizonSettings(_launcher);
        _storage = new HorizonStorage(_launcher);
        _launch = new HorizonLaunch(_launcher, games, sessions);
    }

    /// <summary>The launcher reader this ecosystem was built over.</summary>
    public IHorizonLauncher Launcher => _launcher;

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                [Aspects.Presentable, Aspects.Launchable],
                DisplayName: "Horizon instance"));

        builder.Export<IStorageBoundaryProvider>(_ => _storage);
        builder.Export<IPresentable>(_ => _settings);
        builder.Export<ILaunchable>(_ => _launch);
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
