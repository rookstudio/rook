using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Rook.Desktop.App.Views;

internal sealed partial class AddTargetView
{
    private async void Search(object? sender, RoutedEventArgs e)
    {
        if (!Current || _creating || _sources[_index].Catalog is not { UnavailableReason: null } source) return;
        _search?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _search = request;
        Results.ItemsSource = null;
        ResultLabel.Text = $"Searching {source.Title}…";
        Message(null);
        _searchedVersion = Optional(Version);
        try
        {
            var hits = await _catalog!.Search(source.Id, Query.Text?.Trim() ?? "", _searchedVersion, request.Token);
            if (!Current || request.IsCancellationRequested) return;
            Results.ItemsSource = hits;
            ResultLabel.Text = hits.Count == 0 ? "No packs found. Try another name or game version."
                : $"{hits.Count} results  ·  Choose a pack to customize its installation";
        }
        catch (OperationCanceledException) { if (_search == request && !request.IsCancellationRequested) ResultLabel.Text = "Search cancelled."; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!request.IsCancellationRequested) ResultLabel.Text = error.Message;
        }
        finally { if (_search == request) _search = null; }
    }

    private async void ChooseProject(object? sender, RoutedEventArgs e)
    {
        if (!Current || _creating || sender is not Button { DataContext: DesktopTargetHit hit }
            || _sources[_index].Catalog is not { } source) return;
        var dialog = new WorkspaceDialog(hit.Title);
        dialog.Note(hit.Summary);
        var name = new TextBox { Text = hit.Title };
        var release = new TextBox { PlaceholderText = "Latest compatible release" };
        dialog.Add(new TextBlock { Text = "Name" });
        dialog.Add(name);
        dialog.Add(new TextBlock { Text = "Pack version · optional" });
        dialog.Add(release);
        dialog.Note($"Downloads from {source.Title} into a separate {_model.TargetNoun}" +
            (_searchedVersion is null ? "." : $" for {_searchedVersion}."));
        DesktopTargetRequest? selected = null;
        var button = dialog.Offer($"Add {_model.TargetNoun}", () => selected = new(source.Id, hit.Id,
            name.Text!.Trim(), _searchedVersion, Optional(release)), true);
        name.TextChanged += (_, _) => button.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        await dialog.ShowAsync(this, _lifetime.Token);
        if (selected is null || !Current || _model.Basket.InstallBusy) return;
        var previous = _model.SelectedTargetId;
        _creating = true;
        Return.IsEnabled = Rail.IsEnabled = CompactSources.IsEnabled = false;
        _model.Basket.SetInstallBusy(true);
        Message(null);
        TransferTitle.Text = $"Installing {selected.Name}";
        Catalog.IsVisible = false;
        Transfer.IsVisible = true;
        try
        {
            var id = await _catalog!.Create(selected, _lifetime.Token);
            if (!_lifetime.IsCancellationRequested && _model.GameId == _game) _close();
            await _model.Actions.RefreshCapturedGameAsync(_game, id, previous);
        }
        catch (OperationCanceledException) { Message("Installation cancelled."); }
        catch (Exception error) when (error is not OutOfMemoryException) { Message(error.Message); }
        finally
        {
            _model.Basket.SetInstallBusy(false);
            _creating = false;
            Transfer.IsVisible = false;
            Catalog.IsVisible = true;
            Return.IsEnabled = Rail.IsEnabled = CompactSources.IsEnabled = true;
        }
    }

    private static string? Optional(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
}
