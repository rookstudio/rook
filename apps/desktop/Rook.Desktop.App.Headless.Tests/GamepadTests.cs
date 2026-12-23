using FluentAssertions;
using Rook.Desktop.App.Input;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class GamepadTests
{
    [Fact]
    public void Only_directions_repeat_and_changing_direction_resets_the_initial_delay()
    {
        var repeat = new PadRepeat();
        repeat.Sample(PadKey.Accept, true, 0).Should().Be(PadKey.Accept);
        repeat.Sample(PadKey.Accept, true, 900).Should().Be(PadKey.None);
        repeat.Sample(PadKey.Left, true, 1000).Should().Be(PadKey.Left);
        repeat.Sample(PadKey.Left, true, 1419).Should().Be(PadKey.None);
        repeat.Sample(PadKey.Left, true, 1420).Should().Be(PadKey.Left);
        repeat.Sample(PadKey.Left, true, 1589).Should().Be(PadKey.None);
        repeat.Sample(PadKey.Left, true, 1590).Should().Be(PadKey.Left);
        repeat.Sample(PadKey.Up, true, 1600).Should().Be(PadKey.Up);
        repeat.Sample(PadKey.Up, true, 1800).Should().Be(PadKey.None);
    }

    [Fact]
    public void A_press_in_another_application_cannot_accept_a_launch_on_return()
    {
        var repeat = new PadRepeat();
        repeat.Sample(PadKey.None, false, 0).Should().Be(PadKey.None);
        repeat.Sample(PadKey.Accept, true, 500).Should().Be(PadKey.None);
        repeat.Sample(PadKey.Right, true, 1000).Should().Be(PadKey.None);
        repeat.Sample(PadKey.None, true, 1040).Should().Be(PadKey.None);
        repeat.Sample(PadKey.Accept, true, 1100).Should().Be(PadKey.Accept);
    }

    [Fact]
    public void Stick_ignores_drift_and_selects_the_strongest_axis()
    {
        Gamepad.Stick(-19660, 19660).Should().Be(PadKey.None);
        Gamepad.Stick(19661, 0).Should().Be(PadKey.Right);
        Gamepad.Stick(short.MinValue, short.MaxValue).Should().Be(PadKey.Left);
        Gamepad.Stick(24000, -24000).Should().Be(PadKey.Up);
        Gamepad.Stick(0, short.MaxValue).Should().Be(PadKey.Down);
    }
}
