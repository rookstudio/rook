using Avalonia.Controls;
using Avalonia.Threading;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views.Dialogs;

/// <summary>Consent dialog view; plan review and grant validation remain in Core.</summary>
public partial class ConsentDialog : UserControl
{
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private ConsentDialogViewModel? _dialog;

    /// <summary>Creates the view from compiled XAML.</summary>
    public ConsentDialog()
    {
        InitializeComponent();
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            Busy.IsVisible = _dialog is { IsModal: false };
        };
        DataContextChanged += (_, _) =>
        {
            _delay.Stop();
            if (_dialog is not null) _dialog.PropertyChanged -= StateChanged;
            _dialog = DataContext as ConsentDialogViewModel;
            Busy.IsVisible = false;
            if (_dialog is null) return;
            _dialog.PropertyChanged += StateChanged;
            if (!_dialog.IsModal) _delay.Start();
        };
    }

    private void StateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ConsentDialogViewModel.IsModal)) return;
        if (_dialog is { IsModal: true })
        {
            _delay.Stop();
            Busy.IsVisible = false;
        }
        else if (!Busy.IsVisible && !_delay.IsEnabled) _delay.Start();
    }
}
