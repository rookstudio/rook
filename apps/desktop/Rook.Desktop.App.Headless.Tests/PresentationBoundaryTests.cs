using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Rook.Desktop.Discover;
using Rook.Desktop.Library;
using Rook.Desktop.Play;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class PresentationBoundaryTests
{
    [Fact]
    public void Desktop_features_do_not_reference_or_friend_the_app_assembly()
    {
        var app = typeof(Rook.Desktop.App.App).Assembly;
        var appName = app.GetName().Name!;
        var sdk = typeof(IDesktopPresentation).Assembly;
        var play = typeof(PlayModule).Assembly;
        var library = typeof(LibraryScreenViewModel).Assembly;
        var discover = typeof(DiscoverScreenViewModel).Assembly;

        foreach (var assembly in new[] { sdk, play, library, discover })
        {
            var name = assembly.GetName().Name;
            assembly.GetReferencedAssemblies().Select(reference => reference.Name)
                .Should().NotContain(appName, $"{name} must stay host-independent");
            FriendNames(assembly).Should().NotContain(appName, $"{name} must not expose internals to the app");
        }

        FriendNames(app).Should().NotContain(sdk.GetName().Name!);
        FriendNames(app).Should().NotContain(play.GetName().Name!);
        FriendNames(app).Should().NotContain(library.GetName().Name!);
        FriendNames(app).Should().NotContain(discover.GetName().Name!);
    }

    private static string[] FriendNames(Assembly assembly) =>
        assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName.Split(',')[0].Trim())
            .ToArray();
}
