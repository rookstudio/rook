using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

internal sealed partial class WorkspaceDialog : UserControl
{
    private readonly TaskCompletionSource<bool> _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action? _action;

    public WorkspaceDialog() => InitializeComponent();

    internal WorkspaceDialog(string title) : this() => Heading.Text = title;

    internal void Add(Control control) => Body.Children.Add(control);

    internal Control? InitialFocus { get; private set; }

    internal void AskName(string placeholder, string submit, Action<string> save,
        Func<string, string?>? validate = null, string? initial = null)
    {
        var input = new TextBox { PlaceholderText = placeholder, MinHeight = 40 };
        Avalonia.Automation.AutomationProperties.SetName(input, placeholder);
        InitialFocus = input;
        Add(input);
        var hint = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Add(hint);
        var cancel = new Button { Content = "Cancel", Classes = { "quiet" } };
        cancel.Click += Dismiss;
        Actions.Children.Add(cancel);
        void Save() => save(input.Text!.Trim());
        var commit = Offer(submit, Save, true);
        commit.IsEnabled = false;
        input.TextChanged += (_, _) =>
        {
            var value = input.Text?.Trim() ?? "";
            hint.Text = value.Length == 0 ? null : validate?.Invoke(value);
            hint.IsVisible = hint.Text is not null;
            commit.IsEnabled = value.Length > 0 && !hint.IsVisible;
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter || !commit.IsEnabled) return;
            e.Handled = true;
            Accept(Save);
        };
        if (initial is not null)
        {
            input.Text = initial;
            input.SelectAll();
        }
    }

    internal void Note(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text)) Add(new TextBlock { Classes = { "muted" }, Text = text,
            TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
    }

    internal Button Offer(string label, Action action, bool primary = false)
    {
        var button = new Button { Content = label };
        if (primary) button.Classes.Add("primary");
        button.Click += (_, _) => Accept(action);
        Actions.Children.Add(button);
        return button;
    }

    internal void Accept(Action action)
    {
        if (_decision.TrySetResult(true)) _action = action;
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => _decision.TrySetResult(false);

    internal async Task ShowAsync(Control owner, CancellationToken token = default)
    {
        if (TopLevel.GetTopLevel(owner)?.DataContext is not ShellWindowViewModel shell || shell.HasReview) return;
        if (await shell.WorkspaceDialogs.ShowReviewAsync(this, _decision.Task, token)) _action?.Invoke();
    }
}
