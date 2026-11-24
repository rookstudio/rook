using System.Net.Http;
using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Application.Launching;
using Re.Cli.App;
using Re.Eco.Horizon;
using Re.Modules;
using Re.Platform.Local;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Sunrise;

/// <summary>Sunrise's product module: direct download, resource preparation, local instances and
/// consented Play. The launcher core never references the game; this module is discovered from the
/// modules directory and can be installed without Minecraft.</summary>
public sealed class SunriseModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "sunrise";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("sunrise", "Install, prepare and play the Sunrise game", 25),
    ];

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var store = services.Require<IStore>();
        var paths = services.Require<ProductPaths>();
        var http = services.Require<HttpClient>();
        var launch = services.Require<LaunchWorkflow>();
        var options = services.Require<ModuleOptions>();
        var secretsFor = services.Require<Func<PluginId, ISecretVault>>();

        var layout = new HorizonLayout(Path.Combine(paths.Data, "sunrise"));
        var state = new HorizonState(layout);
        var installer = new HorizonInstaller(layout, http);
        var preparation = new HorizonPreparation(layout, http);
        var launcher = new HorizonLocalLauncher(layout, state, installer);
        var accounts = new MinecraftAccountRepository(store);
        var refresh = new MicrosoftAccountRefreshProvider(
            http,
            string.IsNullOrWhiteSpace(options.MicrosoftClientId)
                ? "6da3e803-e7d0-4b38-bc0b-e452d542fe46"
                : options.MicrosoftClientId);
        ISecretVault AccountVault()
        {
            try
            {
                return secretsFor(ModulePluginIds.Accounts);
            }
            catch (InvalidOperationException)
            {
                throw new InvalidOperationException(
                    "Online Sunrise requires the Minecraft account module, which is not "
                    + "installed. Install modules/minecraft or use sunrise play --offline.");
            }
        }

        var sessions = new HorizonPlatformSessions(accounts, AccountVault, refresh);

        builder.AddPlugin(
            HorizonPlugin.Id,
            new HorizonPlugin(
                launcher,
                new HorizonGameLocator(layout.Root, layout.GameHome),
                sessions));
        builder.AddPlugin(
            HorizonProductPlugin.Id,
            new HorizonProductPlugin(
                launcher,
                launch,
                sessions,
                installer,
                preparation,
                state,
                options.Progress));
    }
}
