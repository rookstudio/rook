using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.GameWorkspace;
using Re.Product;

namespace Rook.Desktop.App.Views;

public sealed class InstanceSection(string title, WorkspaceTargetViewModel[] items, bool expanded) : ObservableObject
{
    private bool _expanded = expanded;
    public string Title => title;
    public IReadOnlyList<WorkspaceTargetViewModel> Items => items;
    public bool Compact => Items.Count > 0 && Items[0].Compact;
    public bool Expanded { get => _expanded; set => SetProperty(ref _expanded, value); }
}

public partial class InstanceShelf : UserControl
{
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private GameWorkspaceScreenViewModel? _model;
    private string? _gameId;
    private GameWorkspaceLayout? _layout;
    private string? _grouping;
    private bool _groupChosen;
    private IReadOnlyList<WorkspaceTargetViewModel>? _targets;
    private WorkspaceTargetViewModel? _first;
    internal Action? Picked { get; set; }
    internal MainWindow? OwnerWindow { get; set; }
    private MainWindow? Window => OwnerWindow ?? TopLevel.GetTopLevel(this) as MainWindow;

    public InstanceShelf()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOverArchive);
        AddHandler(DragDrop.DropEvent, DropArchive);
        AttachedToVisualTree += (_, _) => Bind(DataContext as GameWorkspaceScreenViewModel);
        DetachedFromVisualTree += (_, _) => Bind(null);
        DataContextChanged += (_, _) => { if (this.IsAttachedToVisualTree()) Bind(DataContext as GameWorkspaceScreenViewModel); };
    }

    internal void FocusSearch() => Find.Focus();

    private void Bind(GameWorkspaceScreenViewModel? model)
    {
        if (_model is not null) _model.PropertyChanged -= Changed;
        _model = model;
        if (model is null) return;
        model.PropertyChanged += Changed;
        Add.IsVisible = Picked is null && model.CanCreateBuild;
        UpdateImport(model);
        Rebuild();
    }

    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (_model is not { } vm || !string.IsNullOrEmpty(args.PropertyName)) return;
        Add.IsVisible = Picked is null && vm.CanCreateBuild;
        UpdateImport(vm);
        if (!ReferenceEquals(_targets, vm.Targets) || _gameId != vm.GameId || !ReferenceEquals(_layout, vm.Layout)) Rebuild();
    }

    private void UpdateImport(GameWorkspaceScreenViewModel vm)
    {
        DragDrop.SetAllowDrop(this, Picked is null && vm.CanImport);
    }

    private void DragOverArchive(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Formats.Contains(DataFormat.File)) return;
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void DropArchive(object? sender, DragEventArgs e)
    {
        if (_model is not { CanImport: true, Basket.InstallBusy: false } vm || !e.DataTransfer.Formats.Contains(DataFormat.File)) return;
        e.Handled = true;
        AddRequested?.Invoke(true, e.DataTransfer.TryGetFiles() is [IStorageFile file] ? file.TryGetLocalPath() : null);
    }

    internal Action<bool, string?>? AddRequested { get; set; }

    private void Filter(object? sender, TextChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        if (_model is not { } model) return;
        if (_gameId != model.GameId)
        {
            _gameId = model.GameId;
            _collapsed.Clear();
            _groupChosen = false;
            Find.Text = string.Empty;
            Scroller.Offset = default;
        }
        _layout = model.Layout;
        var groupings = _layout?.Groupings ?? [];
        GroupOptions.IsVisible = groupings.Count > 0;
        if (!_groupChosen || _grouping is not null && !groupings.Any(g => g.Key == _grouping))
            _grouping = groupings.FirstOrDefault()?.Key;
        _targets = model.Targets;
        var query = Find.Text?.Trim() ?? string.Empty;
        var picker = Picked is not null;
        var welcome = !picker && model.FirstShelf;
        Toolbar.IsVisible = !welcome;
        Welcome.IsVisible = welcome;
        Find.PlaceholderText = picker ? model.PickerLabel : $"Find {model.TargetNoun}s";
        var sections = _targets.Where(t => !welcome && !t.IsLaunchMode
                && (query.Length == 0 || t.Matches(query)))
            .GroupBy(t => GameWorkspaceComposer.Value(t.Target, _grouping), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new InstanceSection(g.Key, g.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
                query.Length > 0 || !_collapsed.Contains(g.Key))).ToArray();
        if (sections.LastOrDefault() is { Title.Length: 0 } last)
        {
            var title = sections.Length == 1 ? "All " + model.TargetNoun + "s" : "Ungrouped";
            sections[^1] = new InstanceSection(title, last.Items.ToArray(), query.Length > 0 || !_collapsed.Contains(title));
        }
        if (picker && _targets.Any(t => t.IsLaunchMode))
        {
            var modes = _targets.Where(t => t.IsLaunchMode && (query.Length == 0 || t.Matches(query))).ToArray();
            if (modes.Length != 0)
                sections = [new InstanceSection("Launch modes", modes, query.Length > 0 || !_collapsed.Contains("Launch modes")), .. sections];
        }
        Groups.ItemsSource = sections;
        _first = sections.FirstOrDefault(g => g.Expanded)?.Items.FirstOrDefault();
        Empty.IsVisible = sections.Length == 0 && !welcome && !model.IsLoadingWorkspace;
        Empty.Text = $"No matching {model.TargetNoun}s";
    }

    private void Collapse(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: InstanceSection group }) return;
        group.Expanded = !group.Expanded;
        if (group.Expanded) _collapsed.Remove(group.Title); else _collapsed.Add(group.Title);
    }

    private void GroupBy(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(DesktopMenu.Label("Group by"));
        void Option(string? value, string label, GlyphKind glyph) => menu.Items.Add(DesktopMenu.Item(label, () =>
        {
            _grouping = value;
            _groupChosen = true;
            _collapsed.Clear();
            Rebuild();
        }, glyph, value == _grouping));
        foreach (var group in _layout?.Groupings ?? [])
            Option(group.Key, group.Title, GlyphKind.Layers);
        Option(null, "No grouping", GlyphKind.Grid);
        DesktopMenu.Show(menu, (Button)sender!);
    }

    private void FindKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _first is null) return;
        Select(_first);
        e.Handled = true;
    }

    private void Create(object? sender, RoutedEventArgs args)
    {
        if (_model is { CanCreateBuild: true, Basket.InstallBusy: false }) AddRequested?.Invoke(false, null);
    }

    private void Pick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: WorkspaceTargetViewModel item }) Select(item);
    }

    private void Select(WorkspaceTargetViewModel item)
    {
        if (_model?.GameId != item.Target.GameId) return;
        item.SelectCommand.Execute(null);
        Picked?.Invoke();
    }

    private void Play(object? sender, TappedEventArgs e)
    {
        if (Picked is null && sender is Button { DataContext: WorkspaceTargetViewModel item }) Launch(item);
    }

    private void Launch(WorkspaceTargetViewModel item)
    {
        if (!item.Playable || _model is not { IsStarting: false } vm || !vm.Targets.Contains(item)
            || vm.Card?.Stats?.Running == true || vm.Card?.Capabilities?.CanLaunch == false) return;
        Select(item);
        vm.LaunchCommand.Execute(null);
    }

    private void Context(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Button { DataContext: WorkspaceTargetViewModel item } button || _model is not { } vm || Window is not { } window) return;
        e.Handled = true;
        var menu = new ContextMenu();
        menu.Items.Add(DesktopMenu.Label(item.Name));
        if (item.Playable && !vm.IsStarting && vm.Card?.Stats?.Running != true && vm.Card?.Capabilities?.CanLaunch != false)
            menu.Items.Add(DesktopMenu.Item("Play", () => Launch(item), GlyphKind.Play));
        if (item.CanActivate) menu.Items.Add(DesktopMenu.Item(item.ActivationLabel, () => vm.Actions.Activate(item), GlyphKind.Star));
        foreach (var action in window.LayoutEditor.InstanceActions(item.Id))
            menu.Items.Add(DesktopMenu.Item(action.Title, () => { Select(item); action.OpenCommand.Execute(null); }, action.Icon));
        AddManagement(menu, window, vm, item, Picked);
        DesktopMenu.Show(menu, button);
    }

    internal static void AddManagement(ContextMenu menu, MainWindow window, GameWorkspaceScreenViewModel vm,
        WorkspaceTargetViewModel item, Action? closePicker = null)
    {
        var target = item.Target;
        if (item.IsLaunchMode || target.Kind == GameTargetKind.Global) return;
        var rename = target.HasCapability(GameTargetCapabilities.Rename);
        var duplicate = target.HasCapability(GameTargetCapabilities.Duplicate);
        if (!rename && !duplicate && !target.Rules.CanDelete) return;
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        if (target.Rules.RequiresClosedGame && (vm.IsStarting || vm.Card?.Stats?.Running == true))
        {
            menu.Items.Add(DesktopMenu.Label($"Close the game to edit this {vm.TargetNoun}"));
            return;
        }
        void Prompt(string verb, string action, string initial)
        {
            closePicker?.Invoke();
            var dialog = new WorkspaceDialog($"{verb} {vm.TargetNoun}") { MaxWidth = 448 };
            dialog.Note($"{vm.GameTitle}  ·  {item.Name}");
            dialog.AskName("New name", verb, name => vm.Actions.Manage(target, action, name),
                name => vm.Targets.Any(t => !t.IsLaunchMode && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ? $"A {vm.TargetNoun} with this name already exists." : null, initial);
            _ = dialog.ShowAsync(window);
        }
        if (rename) menu.Items.Add(DesktopMenu.Item("Rename…",
            () => Prompt("Rename", GameTargetCapabilities.Rename, item.Name), GlyphKind.Notebook));
        if (duplicate) menu.Items.Add(DesktopMenu.Item("Duplicate…",
            () => Prompt("Duplicate", GameTargetCapabilities.Duplicate, $"{item.Name} copy"), GlyphKind.Layers));
        if (target.Rules.CanDelete)
            menu.Items.Add(DesktopMenu.Item("Delete…", () => { closePicker?.Invoke(); vm.Actions.Manage(target, null); }, GlyphKind.Trash));
        else if (target.Active) menu.Items.Add(DesktopMenu.Label($"Switch {vm.TargetNoun}s before deleting"));
    }
}
