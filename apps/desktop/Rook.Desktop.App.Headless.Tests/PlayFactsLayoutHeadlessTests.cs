using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Re.Product;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Play;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class PlayFactsLayoutHeadlessTests
{
    [AvaloniaFact]
    public async Task Facts_without_play_time_has_one_separator_with_equal_gaps()
    {
        await using var host = await OpenPlayAsync(withPlayTime: false);
        host.PlayModel().HasTime.Should().BeFalse();
        var facts = FactsOf(host);

        var visible = facts.Children.Where(Shown).ToArray();
        var separator = visible.OfType<Border>().Should().ContainSingle().Subject;
        var texts = visible.OfType<TextBlock>().OrderBy(text => text.Bounds.X).ToArray();
        texts.Should().HaveCount(2);
        texts[0].Bounds.Width.Should().BeGreaterThan(0);
        texts[1].Bounds.Width.Should().BeGreaterThan(0);

        var before = separator.Bounds.X - Right(texts[0]);
        var after = texts[1].Bounds.X - Right(separator);
        before.Should().BeGreaterThan(0);
        after.Should().BeApproximately(before, 1.0);
        separator.Bounds.Height.Should().BeApproximately(texts[0].FontSize, 1.0);
    }

    [AvaloniaFact]
    public async Task Facts_with_play_time_shows_both_separators_centered_and_symmetric()
    {
        await using var host = await OpenPlayAsync(withPlayTime: true);
        host.PlayModel().HasTime.Should().BeTrue();
        var facts = FactsOf(host);

        var visible = facts.Children.Where(Shown).ToArray();
        visible.Should().HaveCount(5);
        var separators = visible.OfType<Border>().OrderBy(border => border.Bounds.X).ToArray();
        separators.Should().HaveCount(2);
        var time = visible.OfType<StackPanel>().Single();
        var texts = visible.OfType<TextBlock>().OrderBy(text => text.Bounds.X).ToArray();
        texts.Should().HaveCount(2);
        var ordered = new Control[] { texts[0], separators[0], time, separators[1], texts[1] };
        for (var index = 1; index < ordered.Length; index++)
            Right(ordered[index - 1]).Should().BeLessThan(ordered[index].Bounds.X);

        var gaps = new[]
        {
            separators[0].Bounds.X - Right(texts[0]),
            time.Bounds.X - Right(separators[0]),
            separators[1].Bounds.X - Right(time),
            texts[1].Bounds.X - Right(separators[1]),
        };
        gaps.Should().OnlyContain(gap => gap > 0);
        (gaps.Max() - gaps.Min()).Should().BeLessThanOrEqualTo(1.0);

        var rowCenter = facts.Bounds.Height / 2;
        foreach (var control in ordered)
            CenterY(control).Should().BeApproximately(rowCenter, 1.0);
        separators[0].Bounds.Height.Should().BeApproximately(texts[0].FontSize, 1.0);
        separators[1].Bounds.Height.Should().BeApproximately(texts[0].FontSize, 1.0);
    }

    private static async Task<UiTestHost> OpenPlayAsync(bool withPlayTime)
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        card = card with
        {
            Source = "Steam",
            Stats = withPlayTime
                ? new LauncherPlayGameStatsView(
                    "eco:test",
                    7200,
                    2,
                    WorkspaceTestData.At,
                    WorkspaceTestData.At,
                    3600,
                    3600,
                    [],
                    false,
                    0)
                : null,
        };
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([card]));
        api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
        var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded
            && host.ViewModel.Library.InstalledGames.Count == 1);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        await host.PumpAsync();
        await host.PumpUntilAsync(() =>
            host.Window!.PresentationPage is PlayView { } page
            && page.IsEffectivelyVisible
            && page.FindControl<Grid>("Facts") is { Bounds.Width: > 0 });
        return host;
    }

    private static Grid FactsOf(UiTestHost host) =>
        ((PlayView)host.Window!.PresentationPage!).FindControl<Grid>("Facts")!;

    private static bool Shown(Control control) =>
        control.IsVisible && control.IsEffectivelyVisible;

    private static double Right(Control control) =>
        control.Bounds.X + control.Bounds.Width;

    private static double CenterY(Control control) =>
        control.Bounds.Y + control.Bounds.Height / 2;
}
