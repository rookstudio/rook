using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.Views;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class PresentationLifecycleHeadlessTests
{
    [AvaloniaFact]
    public async Task Replacing_window_context_disposes_old_view_and_routes_pad_to_the_new_session()
    {
        var firstApi = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(firstApi, "eco:one");
        var secondApi = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(secondApi, "eco:two");

        await using var firstHost = await UiTestHost.CreateAsync(firstApi);
        await using var secondHost = await UiTestHost.CreateAsync(secondApi, showWindow: false);
        var window = (MainWindow)firstHost.Window!;

        firstHost.ViewModel.NavigatePlayCommand.Execute(null);
        var firstPlay = firstHost.PlayModel();
        await firstHost.PumpUntilAsync(() => firstHost.ViewModel.IsPlayActive && firstPlay.HasGame);
        firstPlay.Search("Test");
        firstPlay.Choose(1);
        await firstHost.PumpAsync();
        var firstView = window.PresentationPage!;
        var firstStrip = firstView.FindControl<ListBox>("Strip")!;
        firstStrip.SelectedIndex.Should().Be(1);

        window.DataContext = secondHost.ViewModel;
        await firstHost.PumpUntilAsync(() => window.PresentationPage is { } page && !ReferenceEquals(page, firstView));
        window.PresentationPage.Should().NotBeNull();
        window.PresentationPage.Should().NotBeSameAs(firstView);

        firstPlay.Choose(0);
        Dispatcher.UIThread.RunJobs();
        firstStrip.SelectedIndex.Should().NotBe(0, "a disposed view must detach from its old session");

        secondHost.ViewModel.NavigatePlayCommand.Execute(null);
        var secondPlay = secondHost.PlayModel();
        await firstHost.PumpUntilAsync(() => secondHost.ViewModel.IsPlayActive && secondPlay.HasGame);
        await firstHost.PumpAsync();
        var secondIndex = secondPlay.Index;
        window.HandlePad(PadKey.Right);
        await firstHost.PumpAsync();
        secondPlay.Index.Should().NotBe(secondIndex);
        firstPlay.Index.Should().Be(0, "pad routing must follow the current window context");

        window.DataContext = firstHost.ViewModel;
        await firstHost.PumpAsync();
        window.PresentationPage.FindControl<TextBox>("Query")!.Text.Should().Be("Test");
        window.PresentationPage.FindControl<ListBox>("Strip")!.SelectedIndex.Should().Be(0);
    }

    [AvaloniaFact]
    public async Task Closing_window_disposes_the_presentation_view_and_drops_its_subscriptions()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:one");
        await using var host = await UiTestHost.CreateAsync(api);
        var window = (MainWindow)host.Window!;
        host.ViewModel.NavigatePlayCommand.Execute(null);
        var play = host.PlayModel();
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive && play.HasGame);
        play.Choose(1);
        await host.PumpAsync();
        var page = window.PresentationPage!;
        var strip = page.FindControl<ListBox>("Strip")!;
        strip.SelectedIndex.Should().Be(1);

        window.Close();
        Dispatcher.UIThread.RunJobs();

        play.Choose(0);
        Dispatcher.UIThread.RunJobs();
        strip.SelectedIndex.Should().NotBe(0, "closing must release the view's model subscriptions");
    }

    [AvaloniaFact]
    public void Controller_input_before_context_does_not_enter_couch_mode()
    {
        var window = new MainWindow();
        window.Show();
        try
        {
            var initial = window.WindowState;
            window.HandlePad(PadKey.Couch);
            window.WindowState.Should().Be(initial);
            window.FindControl<Control>("Rail")!.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }
}
