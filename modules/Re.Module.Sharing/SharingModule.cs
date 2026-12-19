using System.Net.Http;
using Re.Abi;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;
using Re.Sharing;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Sharing;

/// <summary>The global shared-profile capability. Game modules contribute an <see cref="IShareGame"/>
/// adapter; this extension owns portable codes, durable records, feeds and the <c>rl share</c>
/// surface. It contains no game name and is removable without affecting game commands.</summary>
public sealed class SharingModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "sharing";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("share", "Create, join and keep shared game profiles current", 40),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var options = services.Require<ModuleOptions>();
        var manager = new ShareManager(
            services.Require<ShareGameRegistry>(),
            services.Require<IStore>(),
            services.Require<ProductPaths>().Data,
            services.Find<ShareHttpClient>()?.Client ?? services.Require<HttpClient>(),
            targets: services.Find<IGameTargetRegistry>(),
            checkpoints: services.Find<IGameTargetCheckpoints>());
        var console = services.Find<IShareConsole>() ?? new SystemShareConsole();

        builder.AddPlugin(ShareProductPlugin.Id, new ShareProductPlugin(
            manager, options.IsDaemon, options.MachineReadable, console));
    }
}
