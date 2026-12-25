using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Re.Module.Sharing.Desktop;

/// <summary>Code-behind for the Sharing page. Visual structure lives in SharingView.axaml;
/// this class only supplies platform services (file pickers and clipboard) to the view model
/// and releases the model when the host disposes the view.</summary>
internal sealed partial class SharingView : UserControl, IDisposable
{
    private SharingViewModel? _model;
    private bool _disposed;

    public SharingView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(_model, DataContext))
            return;
        if (_model is not null)
            _model.DetachView();
        _model = DataContext as SharingViewModel;
        if (_model is not null)
            _model.AttachView(PickOpenFileAsync, PickSaveFileAsync, CopyTextAsync);
    }

    private async Task<string?> PickOpenFileAsync()
    {
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
            return null;
        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [ShareFileType(), FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    private async Task<string?> PickSaveFileAsync(string suggestedName)
    {
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
            return null;
        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedName,
            DefaultExtension = "rlshare",
            FileTypeChoices = [ShareFileType()],
        }).ConfigureAwait(true);
        return file?.TryGetLocalPath();
    }

    private async Task<bool> CopyTextAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null || string.IsNullOrEmpty(text))
            return false;
        await clipboard.SetTextAsync(text).ConfigureAwait(true);
        return true;
    }

    private static FilePickerFileType ShareFileType() => new("Rook shared profile")
    {
        Patterns = ["*.rlshare"],
        MimeTypes = ["application/x-rook-share"],
    };

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DataContextChanged -= OnDataContextChanged;
        var model = _model;
        _model = null;
        if (model is null)
            return;
        model.DetachView();
        model.Dispose();
    }
}
