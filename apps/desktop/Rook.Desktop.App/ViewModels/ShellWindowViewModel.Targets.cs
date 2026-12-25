namespace Rook.Desktop.App.ViewModels;

public sealed partial class ShellWindowViewModel
{
    internal IDesktopReviewHost WorkspaceDialogs => _reviewHost;

    internal DesktopTargetCatalog? OpenTargetCatalog(string game)
    {
        foreach (var surface in _shell.Library.Surfaces)
        {
            if (Companion(surface.Id) is not IDesktopTargetCatalog provider || provider.GameId != game
                || !provider.CanRender(surface)) continue;
            return provider.OpenCatalog((request, token) =>
            {
                if (!IsGameActive || Workspace.GameId != game || !Workspace.CanCreateBuild || request.ItemId is not null
                    || !_shell.Library.Surfaces.Any(s => s.Id == surface.Id))
                    throw new OperationCanceledException("The game changed.", token);
                return RunSurfaceExchangeAsync(surface.Id, request, token, IsBundledSurface(provider) && !_detailedReview);
            });
        }
        return null;
    }

    internal Task<bool> OpenProjectAsync(string url) => _links.OpenAsync(url);
}
