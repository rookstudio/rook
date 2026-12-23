using System.ComponentModel;
using System.Windows.Input;

namespace Rook.Desktop.Library;

/// <summary>Shell state exposed to Library placements so they can bind navigation and selection
/// without depending on the host window view model.</summary>
public interface ILibraryNavigation : INotifyPropertyChanged
{
    /// <summary>Library screen adapter shared by the host and its placements.</summary>
    LibraryScreenViewModel Library { get; }

    /// <summary>Whether the Library management surface owns the content area.</summary>
    bool IsLibraryActive { get; }

    /// <summary>Whether the Library route family, including Discover and game workspace, is active.</summary>
    bool InLibrary { get; }

    /// <summary>Whether a user collection is the current Library location.</summary>
    bool CollectionPath { get; }

    /// <summary>Whether the Library root is selected rather than a collection.</summary>
    bool LibraryRootSelected { get; }

    /// <summary>Open the modules management screen through the shell route stack.</summary>
    ICommand ManageModulesCommand { get; }
}
