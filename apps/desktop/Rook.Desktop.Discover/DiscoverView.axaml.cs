using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Rook.Desktop.Discover;

/// <summary>Discover view over signed registry game offers; all aggregation, filtering, trigger
/// suggestions and consent handling stay in Core and the shell adapter.</summary>
public partial class DiscoverView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public DiscoverView()
    {
        InitializeComponent();
    }

    private async void ChooseExecutable(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not DiscoverScreenViewModel model) return;
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage?.CanOpen != true)
        {
            model.EditLocal(string.Empty);
            return;
        }
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the game executable",
                AllowMultiple = false,
            });
            if (files.Count == 0) return;
            using var file = files[0];
            model.EditLocal(file.TryGetLocalPath() ?? string.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            model.EditLocal(string.Empty, exception.Message);
        }
    }
}
