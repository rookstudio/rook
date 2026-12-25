using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.GameWorkspace;

namespace Rook.Desktop.App.Views;

internal sealed partial class AddTargetView : UserControl
{
    private readonly List<(Button Button, ContentCatalog? Catalog)> _sources = [];
    private readonly List<(GameCreationField Field, StackPanel Row, Control Input)> _fields = [];
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _search;
    private GameWorkspaceScreenViewModel _model = null!;
    private ShellWindowViewModel _shell = null!;
    private DesktopTargetCatalog? _catalog;
    private Action _close = null!;
    private string _game = "";
    private int _index = -1;
    private bool _creating;
    private string? _searchedVersion;
    private string? _fileName;
    private string? _manualName;
    private bool Importing => _index == 1 && _model.CanImport;
    private bool Current => !_lifetime.IsCancellationRequested && _model.GameId == _game && _model.CanCreateBuild;

    public AddTargetView()
    {
        InitializeComponent();
        Drop.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (!e.DataTransfer.Formats.Contains(DataFormat.File)) return;
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        });
        Drop.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (!Importing || e.DataTransfer.TryGetFiles() is not [IStorageFile file]) return;
            Archive.Text = file.TryGetLocalPath();
            e.Handled = true;
        });
        SizeChanged += (_, _) => ArrangeSources();
        DetachedFromVisualTree += (_, _) =>
        {
            if (_model is not null) _model.PropertyChanged -= WorkspaceChanged;
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    internal async void Open(GameWorkspaceScreenViewModel model, ShellWindowViewModel shell, string game,
        bool import, string? path, DesktopTargetCatalog? catalog, Action close)
    {
        _model = model;
        _shell = shell;
        _game = game;
        _close = close;
        model.PropertyChanged += WorkspaceChanged;
        TargetName.PlaceholderText = $"Name your {model.TargetNoun}";
        AddSource("From scratch", GlyphKind.Plus);
        if (model.Layout?.Import is { } format && model.CanImport)
        {
            AddSource("Import archive", GlyphKind.Folder);
            Formats.Text = $"{format.Label}  ·  {string.Join(", ", format.Extensions)}";
        }
        _catalog = catalog;
        BuildFields();
        Select(import && model.CanImport ? 1 : 0);
        if (import) Archive.Text = path;
        if (_catalog is null) return;
        try
        {
            var sources = await _catalog.Sources(_lifetime.Token);
            if (!Current) return;
            if (sources.Count > 0) Sources.Children.Add(new TextBlock { Text = "Browse packs", Classes = { "detail" }, Margin = new Thickness(12, 18, 0, 5) });
            foreach (var source in sources) AddSource(source.Title, GlyphKind.Compass, source);
            ArrangeSources();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException) { Message(error.Message); }
    }

    private void WorkspaceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_model.GameId != _game || !_shell.IsGameActive) _close();
    }

    private void AddSource(string title, GlyphKind icon, ContentCatalog? catalog = null)
    {
        var index = _sources.Count;
        var button = new Button { Classes = { "quiet", "source" }, Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, Children =
            {
                new Glyph { Kind = icon, Width = 18, Height = 18 }, new TextBlock { Text = title },
            },
        } };
        button.Click += (_, _) => Select(index);
        _sources.Add((button, catalog));
        Sources.Children.Add(button);
        CompactSources.Items.Add(title);
    }

    private void ArrangeSources()
    {
        Rail.IsVisible = _sources.Count > 1 && Bounds.Width >= 760;
        CompactSources.IsVisible = _sources.Count > 1 && !Rail.IsVisible;
        Grid.SetColumnSpan(Heading, Rail.IsVisible ? 1 : 2);
        Heading.MaxWidth = Rail.IsVisible ? Rail.Width + Rail.Margin.Right : double.PositiveInfinity;
        Grid.SetRow(Body, Rail.IsVisible ? 0 : 1);
        Grid.SetRowSpan(Body, Rail.IsVisible ? 2 : 1);
        Grid.SetColumn(Body, Rail.IsVisible ? 1 : 0);
        Grid.SetColumnSpan(Body, Rail.IsVisible ? 1 : 2);
    }

    private void SelectCompact(object? sender, SelectionChangedEventArgs e)
    {
        if (CompactSources.SelectedIndex >= 0) Select(CompactSources.SelectedIndex);
    }

    private void Select(int index)
    {
        if (_index == index || _creating) return;
        _search?.Cancel();
        if (_index == 0) _manualName = TargetName.Text;
        _index = index;
        CompactSources.SelectedIndex = index;
        for (var i = 0; i < _sources.Count; i++) _sources[i].Button.Classes.Set("current", i == index);
        ArrangeSources();
        Message(null);
        var provider = _sources[index].Catalog;
        Catalog.IsVisible = provider is not null;
        FormScroll.IsVisible = provider is null;
        if (provider is not null)
        {
            Results.ItemsSource = null;
            Query.PlaceholderText = $"Search {provider.Title}";
            SearchBar.IsEnabled = provider.UnavailableReason is null;
            ResultLabel.Text = provider.UnavailableReason;
            if (SearchBar.IsEnabled)
            {
                Query.Focus();
                Search(null, new RoutedEventArgs());
            }
            return;
        }
        FormScroll.Offset = default;
        Fields.IsVisible = !Importing;
        Drop.IsVisible = Importing;
        Description.Text = Importing
            ? _model.Layout?.Import?.Downloads == true ? "Rook creates a separate copy and downloads missing files. Only use archives you trust." : "Import a separate copy from a trusted archive."
            : _model.GameTitle + "  ·  From scratch";
        TargetName.Text = Importing ? _fileName : _manualName;
        Submit.Content = (Importing ? "Import " : "Create ") + _model.TargetNoun;
        Validate();
        (Importing ? Archive : TargetName).Focus();
    }

    private void BuildFields()
    {
        foreach (var field in _model.Layout?.CreateFields ?? [])
        {
            var seed = GameWorkspaceComposer.Value(_model.SelectedTarget?.Target, field.SeedKey);
            var row = new StackPanel { Spacing = 7 };
            row.Children.Add(new TextBlock { Classes = { "label" }, Text = field.Label + (!field.Required && field.Choices is null ? " · optional" : "") });
            Control editor;
            if (field.Choices is { } choices)
            {
                var select = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                if (!field.Required) select.Items.Add(new ComboBoxItem { Content = field.EmptyLabel ?? "None" });
                foreach (var choice in choices) select.Items.Add(new ComboBoxItem { Content = choice.Value, Tag = choice.Key });
                select.SelectedItem = select.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == seed)
                    ?? (field.Required ? null : select.Items[0]);
                select.SelectionChanged += (_, _) => Validate(field.Key);
                row.Children.Add(select);
                editor = select;
            }
            else
            {
                var input = new TextBox { Text = seed, PlaceholderText = field.Label };
                input.TextChanged += Check;
                editor = input;
                var line = new DockPanel();
                if (_catalog?.Choices.ContainsKey(field.Key) == true)
                {
                    var browse = new Button { Content = "Choose…", Margin = new Thickness(8, 0, 0, 0) };
                    browse.Click += (_, _) => Suggest(field, input, browse);
                    DockPanel.SetDock(browse, Dock.Right);
                    line.Children.Add(browse);
                }
                line.Children.Add(input);
                row.Children.Add(line);
            }
            Fields.Children.Add(row);
            _fields.Add((field, row, editor));
        }
    }

    private async void Suggest(GameCreationField field, TextBox input, Button button)
    {
        button.IsEnabled = false;
        Message($"Loading {field.Label.ToLowerInvariant()} options…");
        var snapshot = new Dictionary<string, string>(_values);
        try
        {
            var choices = await _catalog!.Choices[field.Key](snapshot, _lifetime.Token);
            if (!Current || _index != 0) return;
            if (snapshot.Any(p => _values.GetValueOrDefault(p.Key) != p.Value) || _values.Count != snapshot.Count)
            {
                Message("Settings changed. Choose again for this configuration.");
                return;
            }
            Message(choices.Length == 0 ? "No compatible releases. Check the game version or type a release manually." : null);
            if (choices.Length == 0) return;
            var dialog = new WorkspaceDialog(field.Label);
            var find = new TextBox { Classes = { "search" }, PlaceholderText = "Filter versions" };
            var list = new ListBox { MaxHeight = 320, ItemsSource = choices };
            find.TextChanged += (_, _) => list.ItemsSource = choices.Where(s => s.Contains(find.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
            list.SelectionChanged += (_, _) => { if (list.SelectedItem is string version) dialog.Accept(() => input.Text = version); };
            dialog.Add(find);
            dialog.Add(list);
            await dialog.ShowAsync(this, _lifetime.Token);
        }
        catch (OperationCanceledException) { Message(null); }
        catch (Exception error) when (error is not OutOfMemoryException) { Message(error.Message); }
        finally { button.IsEnabled = true; }
    }

    private void Check(object? sender, TextChangedEventArgs e) => Validate();
    private void Validate(string? changedChoice = null)
    {
        if (_index < 0) return;
        _values.Clear();
        foreach (var (field, row, editor) in _fields)
        {
            row.IsVisible = field.WhenSet is null || _values.ContainsKey(field.WhenSet);
            if (changedChoice is not null && field.WhenSet == changedChoice && editor is TextBox dependent) dependent.Text = null;
            if (!row.IsVisible) continue;
            var value = editor is TextBox text ? text.Text : (((ComboBox)editor).SelectedItem as ComboBoxItem)?.Tag as string;
            if (!string.IsNullOrWhiteSpace(value)) _values[field.Key] = value.Trim();
        }
        var path = Archive.Text?.Trim();
        var name = TargetName.Text?.Trim();
        Title.Text = string.IsNullOrEmpty(name) ? $"New {_model.TargetNoun}" : name;
        Hint.Text = string.IsNullOrEmpty(name) ? $"Name your {_model.TargetNoun} to continue."
            : _model.Targets.Any(t => !t.IsLaunchMode && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ? $"This {_model.TargetNoun} already exists."
            : Importing
                ? !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)
                    && _model.Layout!.Import!.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                    ? null : "Choose a supported archive."
            : GameCreationOptions.TryResolve(_model.Layout?.CreateFields ?? [], _values, out _)
                ? null : "Complete the required fields.";
        Submit.IsEnabled = Hint.Text is null;
    }

    private void ArchiveChanged(object? sender, TextChangedEventArgs e)
    {
        if (_index < 0 || !Importing) return;
        var name = Path.GetFileNameWithoutExtension(Archive.Text?.Trim());
        if (string.IsNullOrWhiteSpace(TargetName.Text) || TargetName.Text == _fileName) TargetName.Text = name;
        _fileName = name;
        Validate();
    }

    private async void PickFile(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage || _model.Layout?.Import is not { } format)
        {
            Message("Drop an archive or enter its full path.");
            return;
        }
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Import {_model.TargetNoun}",
            FileTypeFilter = [new FilePickerFileType(format.Label) { Patterns = format.Extensions.Select(ext => "*" + ext).ToArray() }],
        });
        if (picked is [var file]) using (file) { if (Current && Importing) Archive.Text = file.TryGetLocalPath(); }
    }

    private void SubmitForm(object? sender, RoutedEventArgs e)
    {
        Validate();
        if (!Current || !Submit.IsEnabled || _model.Basket.InstallBusy || !FormScroll.IsVisible) return;
        if (Importing) _model.Actions.Import(_game, TargetName.Text!, Archive.Text!.Trim());
        else _model.Actions.CreateBuild(TargetName.Text!, _values);
        _close();
    }

    private void HandleKey(object? sender, KeyEventArgs e)
    {
        if (_creating) return;
        if (e.Key == Key.Escape) _close();
        else if (e.Key == Key.Enter && e.Source is TextBox)
        {
            if (Catalog.IsVisible) Search(sender, e);
            else SubmitForm(sender, e);
        }
        else return;
        e.Handled = true;
    }

    private void Back(object? sender, RoutedEventArgs e) => _close();
    private void Message(string? message)
    {
        Status.Text = message;
        Status.IsVisible = !string.IsNullOrWhiteSpace(message);
    }
}
