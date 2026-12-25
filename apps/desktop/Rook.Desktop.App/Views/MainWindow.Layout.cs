using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

public partial class MainWindow
{
    private ShellLayout? _layout;
    private PresentationModule? _presentationModule;
    private PresentationView? _presentationPage;
    private ShellRouteViews _routeViews = null!;
    private bool _reviewActive;
    private IInputElement? _reviewReturnFocus;
    internal PresentationView PresentationPage => _presentationPage!;
    internal ShellLayout LayoutEditor => _layout!;

    private void InitializeLayout()
    {
        Presentations.DataContext = null;
        _routeViews = new ShellRouteViews(Routes);
        DataContextChanged += (_, _) => AttachLayout();
        ActualThemeVariantChanged += (_, _) => ApplyPalette();
        Closed += (_, _) => DetachLayout();
    }

    private void AttachLayout()
    {
        DetachLayout();
        if (DataContext is not ShellWindowViewModel model) return;
        ApplyPalette();
        ApplyIcons(model);
        _routeViews.Attach(model);
        _layout = new ShellLayout(model, Destinations, AppTools, GameTools, Presentations,
            GameTabBar, GameTabs, GameTabHost, GameWorkspacePage);
        _presentationModule = new PresentationModule(model);
        AttachPresentation(_presentationModule.Page);
        LibraryPage.Navigation = model;
        LayoutEditor.Install(_presentationModule,
            new PlacementModule("library", LibraryView.Mounts, LibraryPage, "LibraryLink"), new ToolsModule());
        model.PropertyChanged += UpdateLayoutParts;
        model.LayoutChanged += RefreshLayout;
        SyncReviewFocus(model);
        _presentationModule.Activate(model.IsPlayActive);
        if (_beforeCouch.HasValue && !_presentationModule.Page.IsVisible
            && !(Routes.IsVisible && GamePage.IsVisible))
            Dispatcher.UIThread.Post(() =>
            {
                if (_beforeCouch.HasValue && !(_presentationPage?.IsVisible ?? false)
                    && !(Routes.IsVisible && GamePage.IsVisible))
                    LeaveCouch();
            }, DispatcherPriority.Loaded);
    }

    private void DetachLayout()
    {
        _routeViews.Attach(null);
        LibraryPage.Navigation = null;
        if (_layout is null) return;
        _layout.Shell.PropertyChanged -= UpdateLayoutParts;
        _layout.Shell.LayoutChanged -= RefreshLayout;
        _layout = null;
        _reviewActive = false;
        _reviewReturnFocus = null;
        _menu?.Close();
        DetachPresentation();
        _presentationModule = null;
        Destinations.Children.Clear();
        AppTools.Children.Clear();
        GameTools.Children.Clear();
        Presentations.Children.Clear();
    }

    private void AttachPresentation(PresentationView page)
    {
        _presentationPage = page;
        page.CouchRequested += SwitchCouch;
        page.RailRequested += FocusPresentationRail;
        page.PropertyChanged += PageVisibilityChanged;
        page.SetController(_padName);
        if (_beforeCouch.HasValue)
            page.SetCouch(true);
    }

    private void DetachPresentation()
    {
        if (_presentationPage is not { } page) return;
        _presentationPage = null;
        page.CouchRequested -= SwitchCouch;
        page.RailRequested -= FocusPresentationRail;
        page.PropertyChanged -= PageVisibilityChanged;
        Presentations.Children.Remove(page);
        page.Dispose();
    }

    private void FocusPresentationRail() =>
        _presentationModule?.Link.Focus(NavigationMethod.Directional);

    private void RefreshLayout()
    {
        _routeViews.Refresh(LayoutEditor.Shell);
        LayoutEditor.Refresh();
    }

    private void UpdateLayoutParts(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellWindowViewModel.SelectedAccent) or null or "")
            ApplyPalette();
        if (e.PropertyName is nameof(ShellWindowViewModel.SelectedGlyphStyle) or nameof(ShellWindowViewModel.AnimateGlyphs) or null or ""
            && sender is ShellWindowViewModel appearance)
            ApplyIcons(appearance);
        if (e.PropertyName is nameof(ShellWindowViewModel.IsPlayActive) or null or "")
            _presentationModule?.Activate(sender is ShellWindowViewModel model && model.IsPlayActive);
        if (e.PropertyName is nameof(ShellWindowViewModel.HasReview) or null or "")
            SyncReviewFocus(sender as ShellWindowViewModel);
    }

    private void SyncReviewFocus(ShellWindowViewModel? model)
    {
        var active = model?.HasReview == true;
        if (active == _reviewActive)
            return;
        if (active)
        {
            _reviewActive = true;
            _reviewReturnFocus = this.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(FocusReviewHost, DispatcherPriority.Loaded);
            return;
        }
        _reviewActive = false;
        var returnFocus = _reviewReturnFocus;
        _reviewReturnFocus = null;
        if (returnFocus is Control control)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (control.IsEffectivelyVisible && control.IsEffectivelyEnabled)
                    control.Focus(AutomaticFocusMethod);
            }, DispatcherPriority.Loaded);
        }
    }

    private void FocusReviewHost()
    {
        if (!_reviewActive || DataContext is not ShellWindowViewModel model || !model.HasReview)
            return;
        var target = (model.ReviewContent as WorkspaceDialog)?.InitialFocus
            ?? ReviewHost.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.Focusable
                && control.IsEffectivelyVisible
                && control.IsEffectivelyEnabled);
        (target ?? ReviewHost).Focus(AutomaticFocusMethod);
    }

    private void AddOverflow(ContextMenu menu, Button anchor)
    {
        if (LayoutEditor.Overflow.Count == 0) return;
        menu.Items.Add(new Separator());
        foreach (var part in LayoutEditor.Overflow)
        {
            var button = (Button)part.Control;
            var icon = (Glyph)button.Content!;
            if (button.Tag is SurfaceItem statusItem)
            {
                var status = DesktopMenu.Item(part.Title, () =>
                    Dispatcher.UIThread.Post(() => StatusFlyout.Show(anchor, AppTools, statusItem, part.Title)),
                    icon.Kind);
                ((Glyph)status.Icon!).Artwork = icon.Artwork;
                menu.Items.Add(status);
                continue;
            }
            var item = DesktopMenu.Item(part.Title, button.Command!, icon.Kind);
            ((Glyph)item.Icon!).Artwork = icon.Artwork;
            menu.Items.Add(item);
        }
    }

    IReadOnlyList<GameMenuEntry> IGameMenuHost.GameMenuEntries(string gameId) =>
        _layout?.GameMenuEntries(gameId) ?? [];

    private void CustomizeFromAppearance(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (AppTools.Children.OfType<Button>().FirstOrDefault(b => b.Classes.Contains("palette")) is not { } button)
            return;
        button.Flyout?.Hide();
        ShowLayoutEditor(button);
    }

    private void ShowLayoutEditor(Button anchor)
    {
        // Open after the menu has returned focus to its trigger.
        Dispatcher.UIThread.Post(() =>
        {
            var body = new StackPanel { Spacing = 2 };
            var reset = new Button { Classes = { "quiet" }, Content = "Reset layout" };
            var flyout = new Flyout
            {
                Placement = PlacementMode.BottomEdgeAlignedRight,
                Content = new StackPanel
                {
                    Width = 334, Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Customize layout", FontSize = 17, FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 4) },
                        new ScrollViewer { MaxHeight = Math.Min(520, Bounds.Height - 205), Content = body },
                        new Separator(), reset,
                    },
                },
            };
            void Populate()
            {
                body.Children.Clear();
                AddArea(SurfaceSlots.Sidebar, "SIDEBAR");
                AddArea(SurfaceSlots.AppBar, "APP BAR");
                AddArea(SurfaceSlots.Game, "GAME WORKSPACE");
                AddArea(SurfaceSlots.GameTab, "GAME TABS");
                AddArea(SurfaceSlots.GameMenu, "GAME MENUS");
            }
            void AddArea(string area, string title)
            {
                var items = LayoutEditor.For(area).ToArray();
                if (items.Length == 0) return;
                body.Children.Add(new TextBlock { Text = title, Classes = { "kicker" }, Margin = new Thickness(8, 8, 8, 4) });
                for (var i = 0; i < items.Length; i++)
                {
                    var part = items[i];
                    var toggle = new CheckBox
                    {
                        Classes = { "appearance" }, Opacity = part.Required ? 0.58 : 1,
                        Content = new TextBlock { Text = part.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 194 },
                        IsChecked = LayoutEditor.Enabled(part), IsEnabled = !part.Required,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                    };
                    AutomationProperties.SetName(toggle, part.Title);
                    ToolTip.SetTip(toggle, part.Required ? "Required by Rook" : part.Title);
                    toggle.Click += (_, _) => LayoutEditor.Toggle(part);
                    var up = Move(-1, i > 0);
                    var down = Move(1, i < items.Length - 1);
                    DockPanel.SetDock(up, Dock.Right);
                    DockPanel.SetDock(down, Dock.Right);
                    body.Children.Add(new DockPanel { Children = { down, up, toggle } });
                    Button Move(int delta, bool enabled)
                    {
                        var button = new Button
                        {
                            Classes = { "icon" }, IsEnabled = enabled, Width = 30, Height = 30,
                            Content = new Glyph { Kind = GlyphKind.ChevronRight, RenderTransform = new RotateTransform(delta * 90) },
                        };
                        var label = $"Move {part.Title} {(delta < 0 ? "up" : "down")}";
                        ToolTip.SetTip(button, label);
                        AutomationProperties.SetName(button, label);
                        button.Click += (_, _) => { LayoutEditor.Move(part, delta); Populate(); };
                        return button;
                    }
                }
            }
            reset.Click += (_, _) => { LayoutEditor.Reset(); Populate(); };
            Populate();
            flyout.ShowAt(anchor);
        });
    }
}
