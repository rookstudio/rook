using FluentAssertions;
using Re.Cli.App;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Cli.Tests;

/// <summary>The module-management reload adapter maps only "no live compatible daemon to reload"
/// refusals to false; unexpected failures keep their reason for the deferred-reload field.</summary>
public sealed class DaemonReloadNotifierTests
{
    [Fact]
    public async Task Successful_reload_returns_true_and_uses_the_typed_control()
    {
        var control = new FakeDaemonControl();
        var notifier = new DaemonReloadNotifier(control);

        var result = await notifier.RequestReloadAsync(CancellationToken.None);

        result.Should().BeTrue();
        control.Calls.Should().Equal("reload");
    }

    [Theory]
    [InlineData(DaemonErrorCodes.Unavailable)]
    [InlineData(DaemonErrorCodes.ConnectionClosed)]
    [InlineData(DaemonErrorCodes.RestartRequired)]
    [InlineData(ApiErrorCodes.CatalogReloadFailed)]
    public async Task No_live_compatible_daemon_refusals_return_false(string code)
    {
        var control = new FakeDaemonControl
        {
            ReloadException = new ApiException(new ApiError(code, "cannot reload")),
        };
        var notifier = new DaemonReloadNotifier(control);

        var result = await notifier.RequestReloadAsync(CancellationToken.None);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task Unexpected_reload_failure_propagates_its_reason()
    {
        var control = new FakeDaemonControl
        {
            ReloadException = new ApiException(
                new ApiError(DaemonErrorCodes.Overloaded, "daemon is overloaded")),
        };
        var notifier = new DaemonReloadNotifier(control);

        var act = () => notifier.RequestReloadAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(DaemonErrorCodes.Overloaded);
    }
}
