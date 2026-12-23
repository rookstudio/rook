using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Play;

namespace Rook.Desktop.App.Headless.Tests;

internal static class PlayTestExtensions
{
    public static PlayScreenViewModel PlayModel(this UiTestHost host) =>
        ((PlayModule)host.ViewModel.Presentation).Model;
}
