using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Horizon;

/// <summary>Horizon as a second real ecosystem. It owns one kind of subject and contributes only
/// the verbs it can honestly serve: describe settings and start the launcher's own play path.
/// Horizon's launcher remains the owner of installation, preparation, authentication and content;
/// this plugin does not duplicate those effects.</summary>
public sealed class HorizonPlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.horizon");

    /// <summary>This ecosystem's opaque subject kind.</summary>
    public const string Kind = "eco:horizon/instance";

    /// <summary>What the platform cannot promise about a Horizon Play: Horizon owns the launcher,
    /// authentication, installation and the game it starts.</summary>
    public const string LaunchCaveat =
        "Horizon's own launcher starts the game: it is the owner of install, prepare, Microsoft "
        + "authentication and updates, and it may start its own child processes. The platform "
        + "supervises the launcher invocation, not every child it creates. Play needs an account "
        + "signed in to Horizon that owns Minecraft: Java Edition.";

    private readonly IHorizonLauncher _launcher;
    private readonly HorizonSettings _settings;
    private readonly HorizonStorage _storage;
    private readonly HorizonLaunch _launch;

    /// <summary>Creates the ecosystem over the launcher found on this machine.</summary>
    public HorizonPlugin() : this(new HorizonLauncherClient())
    {
    }

    /// <summary>Creates the ecosystem over a supplied launcher reader, which is also the seam tests
    /// use without a Horizon install.</summary>
    public HorizonPlugin(IHorizonLauncher launcher)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _settings = new HorizonSettings(_launcher);
        _storage = new HorizonStorage(_launcher);
        _launch = new HorizonLaunch(_launcher);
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
