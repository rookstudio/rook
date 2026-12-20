using Rook.Desktop.App.Platform;

namespace Rook.Desktop.App.Headless.Tests.Support;

internal sealed class RecordingExternalLinkService : ExternalLinkService
{
    public List<Uri> Opened { get; } = [];

    protected override Task<bool> OpenAllowedAsync(Uri uri)
    {
        Opened.Add(uri);
        return Task.FromResult(true);
    }
}
