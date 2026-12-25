using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Respect.Avalonia.UI;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class PageControlsHeadlessTests
{
    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Arrange(Control control, double width)
    {
        control.Measure(new Size(width, double.PositiveInfinity));
        control.Arrange(new Rect(0, 0, width, control.DesiredSize.Height));
    }

    [AvaloniaFact]
    public void PageHeaderAutoMeasurementReflowsOversizedChildrenAndCentersTrailing()
    {
        var leading = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Children = { new Border { Width = 400, Height = 20 } },
        };
        var trailing = new Border { Width = 100, Height = 30, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var header = new PageHeader { Children = { leading, trailing } };

        Arrange(header, 500);
        header.DesiredSize.Height.Should().Be(60);
        leading.Bounds.Y.Should().Be(0);
        trailing.Bounds.X.Should().Be(0);
        trailing.Bounds.Y.Should().Be(30);

        Arrange(header, 600);
        header.DesiredSize.Height.Should().Be(30);
        leading.Bounds.Y.Should().Be(5);
        trailing.Bounds.X.Should().Be(500);
        trailing.Bounds.Y.Should().Be(0);
    }

    [AvaloniaFact]
    public void PageHeaderExplicitBreakpointWrapsBelowThresholdAndRestoresInline()
    {
        var leading = new TextBlock
        {
            Text = "A heading that may wrap while the trailing action stays centered",
            TextWrapping = TextWrapping.Wrap,
        };
        var trailing = new Border { Width = 100, Height = 30, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var header = new PageHeader { Breakpoint = 620, Children = { leading, trailing } };

        Arrange(header, 600);
        var wrappedHeight = header.DesiredSize.Height;
        trailing.Bounds.X.Should().Be(0);
        var wrappedTrailingY = trailing.Bounds.Y;
        wrappedTrailingY.Should().BeGreaterThanOrEqualTo(leading.Bounds.Y + leading.Bounds.Height);

        Arrange(header, 640);
        header.DesiredSize.Height.Should().BeLessThan(wrappedHeight);
        trailing.Bounds.X.Should().Be(540);
        trailing.Bounds.Y.Should().BeLessThan(wrappedTrailingY);
        trailing.Bounds.Y.Should().BeLessThan(leading.Bounds.Y + leading.Bounds.Height,
            "the trailing action stays on the same row and vertically centered");
    }

    [AvaloniaFact]
    public void PageHeaderPreservesChildIdentityAndInheritedDataContext()
    {
        var context = new object();
        var leading = new TextBlock { Text = "Heading" };
        var trailing = new Button { Content = "Refresh" };
        var header = new PageHeader { Children = { leading, trailing } };
        var window = new Window { Width = 420, Height = 120, DataContext = context, Content = header };
        window.Show();
        try
        {
            Pump(window);
            header.Children.Should().Equal(leading, trailing);
            leading.DataContext.Should().BeSameAs(context);
            trailing.DataContext.Should().BeSameAs(context);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PageToolbarOwnsDividerPaddingAndReflowsTrailingWithRowGap()
    {
        var leading = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Children = { new Border { Width = 120, Height = 50 } },
        };
        var trailing = new Border { Width = 100, Height = 34, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var toolbar = new PageToolbar { Children = { leading, trailing } };

        Arrange(toolbar, 600);
        toolbar.DesiredSize.Height.Should().Be(63);
        trailing.Bounds.X.Should().Be(500);
        trailing.Bounds.Y.Should().Be(8);

        Arrange(toolbar, 220);
        toolbar.DesiredSize.Height.Should().Be(107);
        trailing.Bounds.X.Should().Be(0);
        trailing.Bounds.Y.Should().Be(60);
    }

    [AvaloniaFact]
    public void PageToolbarGivesExtraWidthToStretchingTrailingTools()
    {
        var leading = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Children = { new Border { Width = 120, Height = 50 } },
        };
        var trailing = new StretchProbe(60, 34);
        var toolbar = new PageToolbar { Children = { leading, trailing } };

        Arrange(toolbar, 600);
        trailing.Bounds.X.Should().Be(136);
        trailing.Bounds.Width.Should().Be(464);
    }

    [AvaloniaFact]
    public void ActionRowKeepsWrappingLeadingInlineAndReflowsAtExplicitBreakpoint()
    {
        var leading = new TextBlock
        {
            Text = "Verify the installation and compare every declared content package against local files before launch",
            TextWrapping = TextWrapping.Wrap,
        };
        var trailing = new Border { Width = 90, Height = 32, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var row = new ActionRow { Breakpoint = 400, Children = { leading, trailing } };

        Arrange(row, 420);
        var inlineHeight = row.DesiredSize.Height;
        trailing.Bounds.X.Should().Be(330);
        leading.Bounds.Width.Should().BeLessThanOrEqualTo(314.5);
        trailing.Bounds.Y.Should().BeGreaterThanOrEqualTo(13);
        trailing.Bounds.Y.Should().BeLessThan(leading.Bounds.Y + leading.Bounds.Height,
            "a wrapping leading label does not force the trailing action onto another line");

        row.Breakpoint = 0;
        Arrange(row, 420);
        trailing.Bounds.X.Should().Be(0);
        trailing.Bounds.Y.Should().BeGreaterThanOrEqualTo(leading.Bounds.Y + leading.Bounds.Height + 9.9,
            "automatic measurement stacks when the intrinsic leading label does not fit");

        row.Breakpoint = 500;
        Arrange(row, 420);
        row.DesiredSize.Height.Should().BeGreaterThan(inlineHeight);
        trailing.Bounds.X.Should().Be(0);
        trailing.Bounds.Y.Should().BeApproximately(13 + leading.Bounds.Height + 10, 0.01);
    }

    [AvaloniaFact]
    public void PageTabExposesCountActiveStateAndTriggersOnKeyboardActivation()
    {
        var all = new PageTab { Content = "All", Count = "12", IsActive = true };
        var local = new PageTab { Content = "Installed" };
        var window = new Window
        {
            Width = 420,
            Height = 160,
            Content = new StackPanel { Children = { all, local } },
        };
        window.Show();
        try
        {
            Pump(window);
            var allCount = all.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "CountLabel");
            allCount.Text.Should().Be("12");
            allCount.IsVisible.Should().BeTrue();
            var localCount = local.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "CountLabel");
            localCount.IsVisible.Should().BeFalse();
            all.GetVisualDescendants().OfType<SelectionMarker>().Single().Active.Should().BeTrue();
            local.GetVisualDescendants().OfType<SelectionMarker>().Single().Active.Should().BeFalse();

            var clicks = 0;
            local.Click += (_, _) => clicks++;
            local.Focus();
            local.IsFocused.Should().BeTrue();
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Pump(window);
            clicks.Should().Be(1);

            local.IsActive = true;
            all.IsActive = false;
            Pump(window);
            local.GetVisualDescendants().OfType<SelectionMarker>().Single().Active.Should().BeTrue();
            all.GetVisualDescendants().OfType<SelectionMarker>().Single().Active.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DetailCardToggleDrivesTwoWayExpansionAndKeepsHeaderPosition()
    {
        var viewModel = new ToggleViewModel();
        var header = new TextBlock { Text = "Archive details" };
        var body = new TextBlock { Text = "Expanded body" };
        var card = new DetailCard { HeaderLabel = "Archive details", Header = header, Content = body };
        card.Bind(DetailCard.IsExpandedProperty, new Binding(nameof(ToggleViewModel.IsExpanded)));
        var window = new Window { Width = 520, Height = 300, DataContext = viewModel, Content = card };
        window.Show();
        try
        {
            Pump(window);
            card.IsExpanded.Should().BeFalse();
            viewModel.IsExpanded.Should().BeFalse();
            var toggle = card.GetVisualDescendants().OfType<ToggleButton>().Single(button => button.Name == "PART_Toggle");
            var presenter = card.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
            presenter.IsEffectivelyVisible.Should().BeFalse();
            AutomationProperties.GetName(toggle).Should().Be("Archive details");
            toggle.IsChecked.Should().BeFalse();
            var headerY = toggle.TranslatePoint(default, card)!.Value.Y;

            toggle.Focus();
            toggle.IsFocused.Should().BeTrue();
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Pump(window);
            card.IsExpanded.Should().BeTrue();
            viewModel.IsExpanded.Should().BeTrue();
            toggle.IsChecked.Should().BeTrue();
            body.IsEffectivelyVisible.Should().BeTrue();
            toggle.TranslatePoint(default, card)!.Value.Y.Should().BeApproximately(headerY, 0.25);

            viewModel.IsExpanded = false;
            Pump(window);
            card.IsExpanded.Should().BeFalse();
            toggle.IsChecked.Should().BeFalse();
            presenter.IsEffectivelyVisible.Should().BeFalse();

            var center = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            Pump(window);
            card.IsExpanded.Should().BeTrue();
            viewModel.IsExpanded.Should().BeTrue();
            body.IsEffectivelyVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PageChromeResolvesSharedDividersInLightAndDark()
    {
        var toolbar = new PageToolbar
        {
            Children = { new Button { Content = "All" }, new TextBox() },
        };
        var row = new ActionRow
        {
            Children = { new TextBlock { Text = "Row" }, new Button { Content = "Run" } },
        };
        var window = new Window
        {
            Width = 520,
            Height = 220,
            Content = new StackPanel { Children = { toolbar, row } },
        };
        window.Show();
        try
        {
            window.RequestedThemeVariant = ThemeVariant.Light;
            Pump(window);
            var light = ((ISolidColorBrush)toolbar.BorderBrush!).Color;
            light.Should().Be(Color.Parse("#1C15161A"));
            ((ISolidColorBrush)row.BorderBrush!).Color.Should().Be(light);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(window);
            var dark = ((ISolidColorBrush)toolbar.BorderBrush!).Color;
            dark.Should().Be(Color.Parse("#18FFFFFF"));
            ((ISolidColorBrush)row.BorderBrush!).Color.Should().Be(dark);
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class ToggleViewModel : INotifyPropertyChanged
    {
        private bool _isExpanded;

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value)
                    return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class StretchProbe : Control
    {
        private readonly double _naturalWidth;
        private readonly double _height;

        public StretchProbe(double naturalWidth, double height)
        {
            _naturalWidth = naturalWidth;
            _height = height;
        }

        protected override Size MeasureOverride(Size availableSize) =>
            new(double.IsInfinity(availableSize.Width) ? _naturalWidth : availableSize.Width, _height);

        protected override Size ArrangeOverride(Size finalSize) => finalSize;
    }
}
