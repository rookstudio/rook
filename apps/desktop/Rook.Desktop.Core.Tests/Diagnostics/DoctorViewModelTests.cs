using FluentAssertions;
using Re.Application.Doctor;
using Re.Product.Api;
using Rook.Desktop.Core.Diagnostics;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Tests.Support;
using System.Text.Json;

namespace Rook.Desktop.Core.Tests.Diagnostics;

public sealed class DoctorViewModelTests
{
    private static DoctorReport Report()
    {
        var at = DateTimeOffset.UnixEpoch;
        return new DoctorReport(
            [
                new DoctorDiagnostic(
                    DoctorArea.ProductState,
                    "state password=hunter2",
                    DoctorCodes.ProductStateSchemaUnsupported,
                    DoctorSeverity.Error,
                    "upgrade-to-supported-schema password=hunter2",
                    DoctorRepairDisposition.None)
                {
                    Message = "schema rejected password=hunter2",
                    Details = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["password"] = "hunter2",
                        ["schema"] = "99",
                    },
                },
                new DoctorDiagnostic(
                    DoctorArea.StorageCapacity,
                    "capacity",
                    DoctorCodes.StorageCapacityUnknown,
                    DoctorSeverity.Warning,
                    null,
                    DoctorRepairDisposition.None)
                {
                    Message = "capacity unknown",
                },
                new DoctorDiagnostic(
                    DoctorArea.EffectJournal,
                    "journal",
                    DoctorCodes.EffectJournalOk,
                    DoctorSeverity.Information,
                    null,
                    DoctorRepairDisposition.None),
            ],
            Truncated: true);
    }

    [Fact]
    public async Task Refresh_exposes_report_and_grouped_redacted_diagnostics()
    {
        var report = Report();
        var api = new ScriptedApplicationApi
        {
            GetDoctorReport = _ => Task.FromResult(report),
        };
        using var vm = new DoctorViewModel(api);
        var changes = 0;
        vm.Changed += () => changes++;

        vm.Report.Should().BeNull();
        vm.HasLoaded.Should().BeFalse();
        vm.IsLoading.Should().BeFalse();
        vm.CanRefresh.Should().BeTrue();
        vm.Diagnostics.IsEmpty.Should().BeTrue();

        var result = await vm.RefreshAsync();

        result.Should().NotBeNull();
        result.Should().NotBeSameAs(report, "the exposed report is sanitized before caching");
        vm.Report.Should().BeSameAs(result);
        vm.HasLoaded.Should().BeTrue();
        vm.IsLoading.Should().BeFalse();
        vm.IsHealthy.Should().BeFalse();
        vm.Truncated.Should().BeTrue();
        vm.Error.Should().BeNull();
        vm.HasError.Should().BeFalse();
        changes.Should().BeGreaterThan(0);
        JsonSerializer.Serialize(vm.Report).Should().NotContain("hunter2");
        result!.Diagnostics[0].Probe.Should().NotContain("hunter2").And.Contain("***");
        result.Diagnostics[0].Message.Should().NotContain("hunter2").And.Contain("***");
        result.Diagnostics[0].Remediation.Should().NotContain("hunter2").And.Contain("***");
        result.Diagnostics[0].Details!["password"].Should().Be("***");
        result.Diagnostics[0].Details!["schema"].Should().Be("99");

        vm.Diagnostics.Errors.Should().ContainSingle();
        vm.Diagnostics.Warnings.Should().ContainSingle();
        vm.Diagnostics.Info.Should().ContainSingle();
        vm.Diagnostics.HasIssues.Should().BeTrue();
        var error = vm.Diagnostics.Errors[0];
        error.Code.Should().Be(DoctorCodes.ProductStateSchemaUnsupported);
        error.Severity.Should().Be(ApiSeverity.Error);
        error.Hint.Should().NotContain("hunter2").And.Contain("***");
        error.Message.Should().Contain("***").And.NotContain("hunter2");
        error.Details["password"].Should().Be("***");
        error.Details["schema"].Should().Be("99");
    }

    [Fact]
    public async Task Refresh_failure_presents_redacted_error_and_preserves_last_report()
    {
        var report = Report();
        var fail = false;
        var api = new ScriptedApplicationApi
        {
            GetDoctorReport = _ => fail
                ? Task.FromException<DoctorReport>(new ApiException(new ApiError(
                    "doctor.unavailable",
                    "doctor failed password=hunter2",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["password"] = "hunter2",
                        ["reason"] = "disk",
                    })))
                : Task.FromResult(report),
        };
        using var vm = new DoctorViewModel(api);
        var firstReport = await vm.RefreshAsync();
        fail = true;

        var result = await vm.RefreshAsync();

        result.Should().BeNull();
        vm.Report.Should().BeSameAs(firstReport);
        vm.HasLoaded.Should().BeTrue();
        vm.IsLoading.Should().BeFalse();
        vm.Error!.Code.Should().Be("doctor.unavailable");
        vm.Error.Details["password"].Should().Be("***");
        vm.Error.Details["reason"].Should().Be("disk");
        vm.Error.Message.Should().NotContain("hunter2");
        vm.HasError.Should().BeTrue();
        vm.CanRefresh.Should().BeTrue();
    }

    [Fact]
    public async Task Refresh_cancellation_propagates_and_clears_loading()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            GetDoctorReport = async ct =>
            {
                calls++;
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                throw new InvalidOperationException("unreachable");
            },
        };
        using var vm = new DoctorViewModel(api);
        using var cts = new CancellationTokenSource();
        var refresh = vm.RefreshAsync(cts.Token);
        await started.Task.TimeoutAsync();
        vm.IsLoading.Should().BeTrue();
        vm.CanRefresh.Should().BeFalse();

        cts.Cancel();

        await FluentActions.Awaiting(() => refresh).Should().ThrowAsync<OperationCanceledException>();
        calls.Should().Be(1);
        vm.IsLoading.Should().BeFalse();
        vm.CanRefresh.Should().BeTrue();
        vm.Error.Should().BeNull();
        vm.Report.Should().BeNull();
    }

    [Fact]
    public async Task Refresh_superseded_by_newer_refresh_does_not_overwrite_newer_report()
    {
        var release = new TaskCompletionSource<DoctorReport>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var newer = new DoctorReport(
            [new DoctorDiagnostic(
                DoctorArea.EffectJournal,
                "journal",
                DoctorCodes.EffectJournalOk,
                DoctorSeverity.Information,
                null,
                DoctorRepairDisposition.None)],
            Truncated: false);
        var api = new ScriptedApplicationApi
        {
            GetDoctorReport = async ct =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    started.TrySetResult();
                    return await release.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                return newer;
            },
        };
        using var vm = new DoctorViewModel(api);
        var first = vm.RefreshAsync();
        await started.Task.TimeoutAsync();
        var second = await vm.RefreshAsync();
        second.Should().NotBeNull();
        second!.Truncated.Should().Be(newer.Truncated);
        second.Diagnostics.Should().HaveCount(1);
        release.TrySetResult(Report());
        var firstResult = await first;
        firstResult.Should().BeNull();
        vm.Report.Should().BeSameAs(second);
        vm.IsLoading.Should().BeFalse();
        vm.Diagnostics.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task Concurrent_refresh_supersede_never_throws_or_wedges()
    {
        var api = new ScriptedApplicationApi
        {
            GetDoctorReport = async ct =>
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                return Report();
            },
        };
        for (var round = 0; round < 30; round++)
        {
            using var vm = new DoctorViewModel(api);
            var tasks = Enumerable.Range(0, 12)
                .Select(_ => vm.RefreshAsync())
                .ToArray();

            var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

            results.Should().Contain(item => item != null);
            vm.IsLoading.Should().BeFalse();
            vm.Error.Should().BeNull("a superseded refresh must not surface cancellation as an error");
            vm.Report.Should().NotBeNull();
            vm.HasLoaded.Should().BeTrue();
            vm.CanRefresh.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Concurrent_dispose_and_completion_cancel_is_safe()
    {
        for (var round = 0; round < 50; round++)
        {
            var release = new TaskCompletionSource<DoctorReport>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var api = new ScriptedApplicationApi
            {
                GetDoctorReport = async ct =>
                    await release.Task.WaitAsync(ct).ConfigureAwait(false),
            };
            var vm = new DoctorViewModel(api);
            var refresh = vm.RefreshAsync();
            var dispose = Task.Run(vm.Dispose);
            var complete = Task.Run(() => release.TrySetResult(Report()));

            await Task.WhenAll(refresh, dispose, complete).WaitAsync(TimeSpan.FromSeconds(5));

            vm.IsLoading.Should().BeFalse();
            vm.CanRefresh.Should().BeFalse();
            vm.Dispose();
        }
    }
}
