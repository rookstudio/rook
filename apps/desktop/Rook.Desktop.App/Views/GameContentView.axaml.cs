using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Input;
using Re.Product;
using Avalonia.Interactivity;
using Avalonia.Media;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

public partial class GameContentView : UserControl
{
    public GameContentView()
    {
        InitializeComponent();
        SingleEntry.DataContext = null;
        // Replacing a filtered source can reset selection without raising SelectionChanged.
        Entries.PropertyChanged += (_, change) =>
        {
            if (change.Property != ItemsControl.ItemsSourceProperty) return;
            if (_orderPointer is not null) CancelOrderDrag();
            if (Inspector.IsVisible) UpdateInspector();
        };
        Collection.SizeChanged += (_, _) => ArrangeInspector(Collection, Inspector);
        CatalogArea.SizeChanged += (_, _) => ArrangeInspector(CatalogArea, SelectionPanel);
        Position.TextChanged += (_, _) => ValidatePosition();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_orderPointer is not null) CancelOrderDrag();
            else if (Entries.IsKeyboardFocusWithin && Entries.SelectedIndex >= 0) Entries.UnselectAll();
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
    private GameWorkspaceScreenViewModel Model => (GameWorkspaceScreenViewModel)DataContext!;

    private void AddProfile(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window) return;
        window.LayoutEditor.SelectPage("");
        this.FindAncestorOfType<GameWorkspaceView>()?.OpenAdd(false, null);
    }

    private void Browse(object? sender, RoutedEventArgs args)
    {
        Model.Browse(true);
        Model.FindPackages();
        Query.Focus();
    }

    private void Back(object? sender, RoutedEventArgs args) => Model.Browse(false);
    private void Search(object? sender, RoutedEventArgs args) => Model.FindPackages();
    private void More(object? sender, RoutedEventArgs args) => Model.LoadMoreCatalog();

    private void Install(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: CatalogChoice choice }) Model.InstallPackage(choice.Package);
    }

    private void PickPackage(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: CatalogChoice choice }) return;
        if (choice.Chosen) Model.Basket.Remove(choice.Package);
        else Model.Basket.Pick(choice.Package);
    }

    private void RemovePackage(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ContentPackage item }) Model.Basket.Remove(item);
    }

    private void InstallSelected(object? sender, RoutedEventArgs args) => Model.Basket.Install();
    private void ClearPicks(object? sender, RoutedEventArgs args) => Model.Basket.Reset();

    private void CancelBrowsing()
    {
        if (Model.Basket.HasPicks && Model.Basket.Editing) Model.Basket.Reset();
        else Model.Browse(false);
    }

    private void CatalogKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) CancelBrowsing();
        else if (e.Key == Key.Enter && Query.IsFocused) Model.FindPackages();
        else return;
        e.Handled = true;
    }

    private void Sources(object? sender, RoutedEventArgs args)
    {
        var dialog = new WorkspaceDialog("Choose a catalog");
        foreach (var source in Model.Sources)
        {
            var button = new Button
            {
                Content = source.Title, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                IsEnabled = source.UnavailableReason is null,
            };
            button.Click += (_, _) => dialog.Accept(() => Model.ChooseSource(source));
            dialog.Add(button);
            dialog.Note(source.UnavailableReason);
        }
        _ = dialog.ShowAsync(this);
    }

    private void OpenManager(object? sender, RoutedEventArgs args)
    {
        if (Model.ExternalContentUrl is { } url) OpenLink(url);
    }

    private void ProjectLink(object? sender, RoutedEventArgs args)
    {
        if (Entry(sender).Presentation.ProjectUrl is { } url) OpenLink(url);
    }

    private void OpenLink(string url)
    {
        if (TopLevel.GetTopLevel(this)?.DataContext is ShellWindowViewModel shell) _ = shell.OpenProjectAsync(url);
    }

    private void Details(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: CatalogChoice choice }) return;
        var package = choice.Package;
        var dialog = new WorkspaceDialog(package.Name);
        dialog.Note(choice.Presentation.Caption);
        dialog.Note(package.Summary);
        if (package.Badge is { } badge)
        {
            dialog.Add(new TextBlock { Text = badge.Label, FontWeight = FontWeight.SemiBold });
            dialog.Note(badge.Description);
        }
        if (choice.Presentation.ProjectUrl is { } url) dialog.Offer("Project page ↗", () => OpenLink(url));
        if (choice.Installed) dialog.Note($"Already in {Model.ProfileLabel}");
        else if (Model.Basket.Editing)
        {
            if (choice.Chosen) dialog.Offer("Remove from selection", () => Model.Basket.Remove(package));
            else
            {
                dialog.Offer("Add to selection", () => Model.Basket.Pick(package));
                if (!Model.Basket.HasPicks) dialog.Offer("Install", () => Model.InstallPackage(package), true);
            }
        }
        _ = dialog.ShowAsync(this);
    }

    private void Classify(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ContentFacet facet }) Model.BadgeFilter = facet.Badge.Label;
    }

    private void Profiles(object? sender, RoutedEventArgs args)
    {
        var menu = new ContextMenu();
        menu.Items.Add(DesktopMenu.Label("Edit profile"));
        foreach (var profile in Model.ContentProfiles)
            menu.Items.Add(DesktopMenu.Item(profile.DisplayName, () => profile.SelectCommand.Execute(null), GlyphKind.Layers, profile.IsSelected));
        DesktopMenu.Show(menu, (Button)sender!, placement: PlacementMode.BottomEdgeAlignedLeft);
    }

    private void Filters(object? sender, RoutedEventArgs args)
    {
        var menu = new ContextMenu();
        menu.Items.Add(DesktopMenu.Item("Enabled only", () => Model.EnabledOnly = !Model.EnabledOnly, GlyphKind.Check, Model.EnabledOnly));
        menu.Items.Add(DesktopMenu.Item("Disabled only", () => Model.DisabledOnly = !Model.DisabledOnly, GlyphKind.Close, Model.DisabledOnly));
        if (Model.PinnedOnly || Model.SelectedProfile?.Entries.Any(e => e.Pinned) == true)
            menu.Items.Add(DesktopMenu.Item("Pinned versions", () => Model.PinnedOnly = !Model.PinnedOnly, GlyphKind.Pin, Model.PinnedOnly));
        if (Model.HasIssues)
            menu.Items.Add(DesktopMenu.Item("Issues only", () => Model.IssuesOnly = !Model.IssuesOnly, GlyphKind.Activity, Model.IssuesOnly));
        if (Model.HasFilters)
            menu.Items.Add(DesktopMenu.Item("Clear filters", Model.ClearFilters, GlyphKind.Close));
        DesktopMenu.Show(menu, (Button)sender!);
    }

    private void CatalogFilters(object? sender, RoutedEventArgs args)
    {
        var menu = new ContextMenu();
        menu.Items.Add(DesktopMenu.Label("Loaded results"));
        menu.Items.Add(DesktopMenu.Item("All types", () => Model.CatalogBadge = null, GlyphKind.Grid, Model.CatalogBadge is null));
        foreach (var group in Model.CatalogResults.Where(p => p.Badge is not null)
                     .GroupBy(p => p.Badge!.Label, StringComparer.Ordinal))
            menu.Items.Add(DesktopMenu.Item($"{group.Key}  ·  {group.Count()}",
                () => Model.CatalogBadge = group.Key, GlyphKind.Layers, Model.CatalogBadge == group.Key));
        DesktopMenu.Show(menu, (Button)sender!, placement: PlacementMode.BottomEdgeAlignedLeft);
    }

    private void Issues(object? sender, RoutedEventArgs args)
    {
        var dialog = new WorkspaceDialog($"Issues · {Model.ProfileLabel}");
        foreach (var issue in Model.ContentIssues.Distinct()) dialog.Note(issue);
        if (Model.SelectedProfile?.Entries.Any(e => e.HasIssue) == true)
            dialog.Offer("Show affected items", () => { Model.ClearFilters(); Model.IssuesOnly = true; }, true);
        _ = dialog.ShowAsync(this);
    }

    private void Deploy(object? sender, RoutedEventArgs args) => Model.Actions.ApplyDeployment();

    private void Updates(object? sender, RoutedEventArgs args)
    {
        if (Model.SelectedProfile is not { } profile) return;
        var dialog = new WorkspaceDialog($"Updates · {profile.DisplayName}");
        var items = new ItemsControl { DataContext = Model };
        items.Bind(ItemsControl.ItemsSourceProperty, new Avalonia.Data.Binding(nameof(Model.ContentUpdates)));
        items.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<WorkspaceContentUpdateViewModel>((item, _) =>
        {
            var version = string.Join("  →  ", new[] { item.CurrentVersion, item.AvailableVersion }
                .Where(s => s.Length > 0).Distinct());
            var summary = item.Available ? "Update available" : item.Due ? "Ready to check"
                : version.Length == 0 ? item.Summary : "No pending updates";
            var row = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6) };
            row.Children.Add(new TextBlock { Text = summary, FontWeight = FontWeight.SemiBold });
            if (version.Length > 0) row.Children.Add(new TextBlock { Text = version, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(item.Summary) && item.Summary != summary && item.Summary != item.Warning)
                row.Children.Add(new TextBlock { Text = item.Summary, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
            if (item.Warning.Length > 0 && item.Warning != summary)
                row.Children.Add(new TextBlock { Text = item.Warning, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
            return row;
        });
        dialog.Add(items);
        var more = new Button { Content = "Load more updates", Command = Model.LoadMoreContentUpdatesCommand, DataContext = Model };
        more.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(Model.ContentUpdatesHasMore)));
        dialog.Add(more);
        void Run(Action action)
        {
            if (Model.SelectedProfile?.Profile is { } current && current.GameId == profile.Profile.GameId
                && current.InstanceId == profile.Profile.InstanceId) action();
        }
        dialog.Offer("Check for updates", () => Run(Model.Actions.CheckUpdates));
        var apply = dialog.Offer("Install updates", () => Run(Model.Actions.ApplyUpdates), true);
        apply.DataContext = Model;
        apply.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(Model.CanInstallUpdates)));
        _ = dialog.ShowAsync(this);
    }

    private static void ArrangeInspector(Grid area, Border inspector)
    {
        var side = area.Bounds.Width >= 720;
        Grid.SetColumn(inspector, side ? 1 : 0);
        Grid.SetRow(inspector, side ? 0 : 1);
        inspector.Width = side ? Math.Clamp(area.Bounds.Width * 0.34, 278, 370) : double.NaN;
        inspector.MaxHeight = side ? double.PositiveInfinity : area.Bounds.Height * 0.48;
        inspector.Margin = side ? new Thickness(18, 0, 0, 0) : new Thickness(0, 10, 0, 0);
    }

    private void SelectShown(object? sender, RoutedEventArgs args) => Entries.SelectAll();
    private void ClearSelection(object? sender, RoutedEventArgs args) => Entries.UnselectAll();

    private void SelectionChanged(object? sender, SelectionChangedEventArgs args) => UpdateInspector();

    private void UpdateInspector()
    {
        var rows = Entries.Selection.SelectedItems;
        var count = rows.Count;
        Inspector.IsVisible = count > 0;
        SingleEntry.IsVisible = count == 1;
        Batch.IsVisible = count > 1;
        SingleEntry.DataContext = count == 1 ? rows[0] : null;
        if (count == 0) return;
        InspectorScroll.Offset = default;
        if (SingleEntry.DataContext is WorkspaceContentEntryViewModel entry)
        {
            SelectedCount.Text = entry.Pinned ? $"{entry.StateLabel}  ·  Version pinned" : entry.StateLabel;
            Position.Text = entry.OrderText;
            ValidatePosition();
            return;
        }
        var enable = 0;
        var disable = 0;
        foreach (var item in rows)
        {
            if (item is not WorkspaceContentEntryViewModel { CanToggle: true } row) continue;
            if (row.Enabled) disable++;
            else enable++;
        }
        SelectedCount.Text = $"{count} selected";
        BatchSummary.Text = $"{disable} enabled  ·  {enable} disabled";
        EnableBatch.IsVisible = enable != 0;
        DisableBatch.IsVisible = disable != 0;
        EnableBatch.Content = $"Enable {enable}";
        DisableBatch.Content = $"Disable {disable}";
        var locked = count - enable - disable;
        Excluded.IsVisible = locked > 0;
        Excluded.Text = $"{locked} read-only. These stay unchanged.";
    }

    private void RemoveConflict(object? sender, RoutedEventArgs args)
    {
        if (Model.Basket.Alternative is { } package) Model.Basket.Remove(package);
    }

    private void ChangeSelected(bool enabled)
    {
        var edits = Entries.SelectedItems!.Cast<WorkspaceContentEntryViewModel>()
            .Where(e => e.CanToggle && e.Enabled != enabled).ToArray();
        if (edits.Length > 0) Model.Actions.SetEnabled(edits, enabled);
    }

    private void EnableSelected(object? sender, RoutedEventArgs args) => ChangeSelected(true);
    private void DisableSelected(object? sender, RoutedEventArgs args) => ChangeSelected(false);

    private void ValidatePosition()
    {
        if (SingleEntry.DataContext is not WorkspaceContentEntryViewModel { CanMove: true } row) return;
        var total = Model.SelectedProfile?.Entries.Count(e => e.HasOrder) ?? 0;
        MoveButton.IsEnabled = int.TryParse(Position.Text, out var value) && value >= 1 && value <= total
            && value - 1 != row.OrderIndex;
        ToolTip.SetTip(Position, $"Position from 1 to {total}");
    }

    private void MoveTo(object? sender, RoutedEventArgs args)
    {
        if (int.TryParse(Position.Text, out var value) && value > 0)
            Model.Actions.MoveTo(Entry(sender), value - 1);
    }

    private WorkspaceContentEntryViewModel? _dragged;
    private IPointer? _orderPointer;

    private void BeginOrderDrag(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { DataContext: WorkspaceContentEntryViewModel { CanMove: true } row } handle
            || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        _dragged = row;
        _orderPointer = e.Pointer;
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private int DropPosition(PointerEventArgs e)
    {
        DropLine.IsVisible = false;
        var point = e.GetPosition(Entries);
        if (_dragged is not { } source || !new Rect(Entries.Bounds.Size).Contains(point)
            || (Entries.InputHitTest(point) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)
                is not { DataContext: WorkspaceContentEntryViewModel { HasOrder: true } target } row
            || row.TranslatePoint(default, Entries) is not { } origin) return -1;
        // Use the indicated side of the actual target even when filters hide its neighbours.
        var after = point.Y >= origin.Y + row.Bounds.Height / 2;
        var slot = target.OrderIndex + (after ? 1 : 0);
        if (slot > source.OrderIndex) slot--;
        if (slot == source.OrderIndex) return -1;
        DropLine.Margin = new Thickness(0, Math.Clamp(origin.Y + (after ? row.Bounds.Height : 0) - 1,
            0, Math.Max(0, Entries.Bounds.Height - 3)), 0, 0);
        DropLine.IsVisible = true;
        return slot;
    }

    private void MoveOrderDrag(object? sender, PointerEventArgs e)
    {
        if (_orderPointer == e.Pointer) DropPosition(e);
    }

    private void EndOrderDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (_orderPointer != e.Pointer || _dragged is not { } source) return;
        var slot = DropPosition(e);
        CancelOrderDrag();
        e.Handled = true;
        if (slot >= 0 && Model.VisibleEntries.Contains(source)) Model.Actions.MoveTo(source, slot);
    }

    private void LoseOrderDrag(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _orderPointer) CancelOrderDrag();
    }

    private void CancelOrderDrag()
    {
        var pointer = _orderPointer;
        _orderPointer = null;
        _dragged = null;
        DropLine.IsVisible = false;
        if (pointer?.Captured is Border { DataContext: WorkspaceContentEntryViewModel }) pointer.Capture(null);
    }

    private void TraceRequirements(object? sender, RoutedEventArgs args) => Model.Trace(Entry(sender), dependents: false);
    private void TraceDependents(object? sender, RoutedEventArgs args) => Model.Trace(Entry(sender), dependents: true);
    private void ClearTrace(object? sender, RoutedEventArgs args) => Model.ClearTrace();
    private void ResetFilters(object? sender, RoutedEventArgs args) => Model.ClearFilters();
    private void ClearPinned(object? sender, RoutedEventArgs args) => Model.PinnedOnly = false;
    private void ClearBadge(object? sender, RoutedEventArgs args) => Model.BadgeFilter = null;
    private void ClearDisabled(object? sender, RoutedEventArgs args) => Model.DisabledOnly = false;
    private void ClearEnabled(object? sender, RoutedEventArgs args) => Model.EnabledOnly = false;
    private void ClearIssues(object? sender, RoutedEventArgs args) => Model.IssuesOnly = false;
    private void Sort(object? sender, RoutedEventArgs args) => Model.Actions.Sort();
    private static WorkspaceContentEntryViewModel Entry(object? sender) => (WorkspaceContentEntryViewModel)((Button)sender!).DataContext!;
    private void Toggle(object? sender, RoutedEventArgs args) => Model.Actions.Toggle(Entry(sender));
    private void MoveUp(object? sender, RoutedEventArgs args) => Model.Actions.Move(Entry(sender), -1);
    private void MoveDown(object? sender, RoutedEventArgs args) => Model.Actions.Move(Entry(sender), 1);
}
