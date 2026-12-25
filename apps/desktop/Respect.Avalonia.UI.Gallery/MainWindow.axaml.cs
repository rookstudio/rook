using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;

namespace Respect.Avalonia.UI.Gallery;

/// <summary>Interactive preview with local resource overrides and simulated display scales.</summary>
public partial class MainWindow : Window
{
    private const string DefaultSampleTitle = "Project archive";
    private const string LongSampleTitle = "Project archive with all local saves, settings and screenshots";
    private const string AccentKey = "RespectAccentBrush";
    private const string OnAccentKey = "RespectOnAccentBrush";

    private int _clicks;

    /// <summary>Initializes the gallery window and applies its initial state.</summary>
    public MainWindow()
    {
        InitializeComponent();

        ThemePicker.SelectedIndex = 0;
        AccentPicker.SelectedIndex = 0;
        ScalePicker.SelectedIndex = 0;
        LongContent.IsChecked = false;

        ThemePicker.SelectionChanged += (_, _) => ApplyTheme();
        AccentPicker.SelectionChanged += (_, _) => ApplyAccent();
        ScalePicker.SelectionChanged += (_, _) => ApplyScale();
        LongContent.IsCheckedChanged += (_, _) => ApplyLongContent();
        LabelInput.TextChanged += (_, _) => ApplyLongContent();
        Samples.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 440;
            Samples.Classes.Set("narrow", narrow);
            Inputs.Columns = Destinations.Columns = narrow ? 1 : 2;
        };
        Opened += (_, _) =>
            FontSample.Text = $"{new Typeface(FontFamily).GlyphTypeface.FamilyName}  /  Aa Bb Cc  ·  0123456789";

        ApplyTheme();
        ApplyAccent();
        ApplyScale();
        ApplyLongContent();
        UpdateFeedback();
    }

    private void TryAction(object? sender, RoutedEventArgs e)
    {
        _clicks++;
        UpdateFeedback();
    }

    private void ResetSample(object? sender, RoutedEventArgs e)
    {
        _clicks = 0;
        UpdateFeedback();
        Query.Clear();
        LabelInput.Clear();
        LongContent.IsChecked = false;
        ActionToggle.IsChecked = false;
        SetDestination(Collection);
    }

    private void FocusSearch(object? sender, RoutedEventArgs e) => Query.Focus();

    private void SelectSample(object? sender, RoutedEventArgs e) => SetDestination((NavigationItem)sender!);

    private void SelectPageTab(object? sender, RoutedEventArgs e)
    {
        var selected = (PageTab)sender!;
        PageAll.IsActive = selected == PageAll;
        PageLocal.IsActive = selected == PageLocal;
        PageMissing.IsActive = selected == PageMissing;
    }

    private void SetDestination(NavigationItem destination)
    {
        Collection.IsCurrent = destination == Collection;
        Explore.IsCurrent = destination == Explore;
        Preferences.IsCurrent = destination == Preferences;
    }

    private void ApplyTheme()
    {
        if (Application.Current is not { } application)
            return;

        application.RequestedThemeVariant = ThemePicker.SelectedIndex switch
        {
            1 => ThemeVariant.Light,
            2 => ThemeVariant.Default,
            _ => ThemeVariant.Dark,
        };
    }

    private void ApplyAccent()
    {
        switch (AccentPicker.SelectedIndex)
        {
            case 1:
                SetAccent("#7C3AED", "#FFFFFF");
                break;
            case 2:
                SetAccent("#34D399", "#052E1F");
                break;
            default:
                Resources.Remove(AccentKey);
                Resources.Remove(OnAccentKey);
                break;
        }
    }

    private void SetAccent(string accent, string onAccent)
    {
        Resources[AccentKey] = new SolidColorBrush(Color.Parse(accent));
        Resources[OnAccentKey] = new SolidColorBrush(Color.Parse(onAccent));
    }

    private void ApplyScale()
    {
        var scale = ScalePicker.SelectedIndex switch
        {
            1 => 1.25,
            2 => 1.5,
            3 => 2.0,
            _ => 1.0,
        };
        Preview.LayoutTransform = new ScaleTransform(scale, scale);
    }

    private void ApplyLongContent()
    {
        SampleTitle.Text = LongContent.IsChecked == true
            ? LongSampleTitle
            : string.IsNullOrWhiteSpace(LabelInput.Text) ? DefaultSampleTitle : LabelInput.Text;
        Collection.Content = LongContent.IsChecked == true ? "Collection of shared projects and templates" : "Collection";
    }

    private void UpdateFeedback() =>
        Feedback.Text = $"Activations: {_clicks}";
}
