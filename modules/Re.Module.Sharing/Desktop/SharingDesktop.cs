using Avalonia.Controls;
using Re.Product;
using Rook.Desktop.Sdk;

namespace Re.Module.Sharing.Desktop;

/// <summary>Bundled entry for the Sharing management route and the trusted profile exchange
/// used by the Netplay companion. The shell supplies the route frame, consent dialogs and the
/// modal review presenter; this presentation supplies only the controls and their state.</summary>
public sealed class SharingDesktop : IDesktopSurface, IDesktopProfileExchangeFactory
{
    /// <summary>Qualified surface id owned by the Sharing module.</summary>
    public const string SharingSurfaceId = "sharing.status";

    /// <inheritdoc />
    public string SurfaceId => SharingSurfaceId;

    /// <inheritdoc />
    public bool CanRender(ModuleSurface surface) =>
        surface is not null && surface.Id == SharingSurfaceId && surface.Version == 1;

    /// <inheritdoc />
    public Control CreateView(DesktopSurfaceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var model = new SharingViewModel(context, new SharingExchangeGateway(context));
        return new SharingView { DataContext = model };
    }

    /// <inheritdoc />
    public IDesktopProfileExchange CreateProfileExchange(DesktopSurfaceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new SharingProfileExchange(context);
    }
}
