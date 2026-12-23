using System.Windows.Input;

namespace Rook.Desktop.Discover;

/// <summary>Shell navigation exposed to the Discover view so it can return to the library
/// without depending on the host window view model.</summary>
public interface IDiscoverNavigation
{
    /// <summary>Open the Library management surface through the shell route stack.</summary>
    ICommand NavigateLibraryCommand { get; }
}
