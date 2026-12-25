using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;
using Re.Application.Play;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Application.Tests.Launching;

public sealed class LaunchWorkflowTests
{
    [Fact]
    public async Task ApprovalStartsExactlyOneJournalledProcess()
    {
        var runner = new RecordingLaunch();
        var (workflow, workspace) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind),
            Identity: LaunchIdentity.Named("chosen-one"),
            AllowLaunch: true));

        result.Succeeded.Should().BeTrue();
        runner.Starts.Should().Be(1);
        runner.Request.Should().Be(new LaunchRequest(LaunchIdentity.Named("chosen-one")));
        await using var session = new KernelSession(workspace, []);
        var journal = await session.ReadJournalAsync(CancellationToken.None);
        journal.Select(item => item.Kind).Should().Equal(JournalKind.Intent, JournalKind.Outcome);
    }

    [Theory]
    [InlineData("argv")]
    [InlineData("environment")]
    [InlineData("mutation")]
    [InlineData("secret")]
    [InlineData("ownership")]
    [InlineData("inheritance")]
    public async Task ChangesAfterApprovalAreRefusedBeforeTheJournal(string change)
    {
        var runner = new RecordingLaunch { Change = change };
        var (workflow, workspace) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Started.Should().BeFalse();
        result.Error.Should().Be("launch.process-not-approved");
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task NullOrIncompleteLaunchDescriptionsAreTypedRefusals()
    {
        var nullRunner = new RecordingLaunch { ReturnNullDescription = true };
        var (nullWorkflow, _) = await CreateAsync(nullRunner);
        var nullResult = await nullWorkflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));
        nullResult.Refusal!.Code.Should().Be("launch.undescribable");
        nullRunner.Starts.Should().Be(0);

        var incomplete = new LaunchDescription(
            "/bin/sh",
            null!,
            "subject",
            new Dictionary<string, string>(),
            new Dictionary<string, SecretRef>(),
            ProcessOwnership.Platform,
            null);
        var badRunner = new RecordingLaunch { DescribedOverride = incomplete };
        var (badWorkflow, _) = await CreateAsync(badRunner);
        var badResult = await badWorkflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));
        badResult.Refusal!.Code.Should().Be("launch.undescribable");
        badRunner.Starts.Should().Be(0);
    }

    [Fact]
    public async Task LaunchArgumentsReachDescribeAndStartAndInvalidBoundsAreRefused()
    {
        var runner = new RecordingLaunch();
        var (workflow, _) = await CreateAsync(runner);
        var arguments = new[] { "--windowed", "--name=hello world" };

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind),
            AllowLaunch: true,
            Arguments: arguments));

        result.Succeeded.Should().BeTrue();
        runner.DescribeRequest!.Arguments.Should().Equal(arguments);
        runner.Request!.Arguments.Should().Equal(arguments);

        var target = new LaunchTarget("subject", Kind);
        foreach (var invalid in new ApplicationLaunchRequest[]
                 {
                     new(target, Arguments: Enumerable.Range(0, 257).Select(index => $"--{index}").ToArray()),
                     new(target, Arguments: [new string('a', 4097)]),
                     new(target, Arguments: ["bad\u0001arg"]),
                     new(target, Arguments: [null!]),
                 })
        {
            var refused = await workflow.LaunchAsync(invalid);
            refused.Refusal.Should().NotBeNull();
            refused.Refusal!.Code.Should().Be("launch.invalid-request");
        }
        runner.Starts.Should().Be(1);
    }

    [Fact]
    public async Task ApprovedLaunchRecordsThePlaySessionAtTheBoundary()
    {
        var store = new Re.Testing.InMemoryStore();
        var stats = new PlayStatsService(store);
        var runner = new RecordingLaunch
        {
            Play = new PlayDescriptor("eco:test", "Test game", InstanceId: "main", InstanceName: "Main"),
        };
        var (workflow, _) = await CreateAsync(runner, stats);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Succeeded.Should().BeTrue();
        var game = await stats.GetGameAsync("eco:test");
        game.Should().NotBeNull();
        game!.SessionCount.Should().Be(1);
        game.CurrentSession.Should().BeNull();
        (await stats.SessionsAsync(new PlaySessionQuery("eco:test"))).Sessions
            .Should().ContainSingle()
            .Which.State.Should().Be(PlaySessionStates.Exited);
    }


    [Fact]
    public async Task SupervisedFailedLaunchRecordsReadableOutputAndExitCode()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-output-{Guid.NewGuid():N}");
        try
        {
            var store = new LaunchSessionOutputStore(Path.Combine(root, "outputs"));
            var stats = new PlayStatsService(new InMemoryStore());
            var runner = new RecordingLaunch
            {
                Play = new PlayDescriptor(
                    "eco:test", "Test game", InstanceId: "main", InstanceName: "Main"),
                OutcomeOverride = new ProcessOutcome(
                    Started: true,
                    Successful: false,
                    ExitCode: 7,
                    StandardOutput: "game stdout line",
                    StandardError: "game stderr line",
                    Error: "process failed",
                    Duration: TimeSpan.FromSeconds(1)),
            };
            var (workflow, _) = await CreateAsync(
                runner, playTracker: stats, sessionOutputs: store);

            var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            result.Approved.Should().BeTrue();
            result.Started.Should().BeTrue();
            result.Successful.Should().BeFalse();
            result.ExitCode.Should().Be(7);
            var latest = await store.LatestAsync("eco:test", "main");
            latest.Should().NotBeNull();
            latest!.ExitCode.Should().Be(7);
            latest.Error.Should().Be("process failed");
            latest.EndedAt.Should().NotBeNull();
            latest.SessionId.Should().NotBeNullOrWhiteSpace();
            File.Exists(latest.Path).Should().BeTrue();
            var log = await File.ReadAllTextAsync(latest.Path);
            log.Should().Contain("game stdout line")
                .And.Contain("game stderr line")
                .And.Contain("--- stderr ---");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task SupervisedSuccessRecordsSessionMetadataAndOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-output-{Guid.NewGuid():N}");
        try
        {
            var store = new LaunchSessionOutputStore(Path.Combine(root, "outputs"));
            var stats = new PlayStatsService(new InMemoryStore());
            var runner = new RecordingLaunch
            {
                OutcomeOverride = new ProcessOutcome(
                    Started: true,
                    Successful: true,
                    ExitCode: 0,
                    StandardOutput: "started cleanly",
                    StandardError: null,
                    Error: null,
                    Duration: TimeSpan.FromMilliseconds(10)),
            };
            var (workflow, _) = await CreateAsync(
                runner, playTracker: stats, sessionOutputs: store);

            var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            result.Succeeded.Should().BeTrue();
            result.ExitCode.Should().Be(0);
            var latest = await store.LatestAsync("eco:test");
            latest.Should().NotBeNull();
            latest!.GameId.Should().Be("eco:test");
            latest.InstanceId.Should().Be("subject");
            latest.ExitCode.Should().Be(0);
            latest.Error.Should().BeNull();
            latest.EndedAt.Should().NotBeNull();
            (await File.ReadAllTextAsync(latest.Path)).Should().Contain("started cleanly");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task SessionOutputStoreFailureDoesNotAlterTheLaunchResult()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-output-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var blocked = Path.Combine(root, "not-a-directory");
            await File.WriteAllTextAsync(blocked, "file");
            var store = new LaunchSessionOutputStore(blocked);
            var runner = new RecordingLaunch
            {
                OutcomeOverride = new ProcessOutcome(
                    Started: true,
                    Successful: true,
                    ExitCode: 0,
                    StandardOutput: "ok",
                    StandardError: null,
                    Error: null,
                    Duration: TimeSpan.FromMilliseconds(5)),
            };
            var (workflow, _) = await CreateAsync(runner, sessionOutputs: store);

            var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            result.Succeeded.Should().BeTrue();
            result.Started.Should().BeTrue();
            result.Successful.Should().BeTrue();
            result.ExitCode.Should().Be(0);
            result.Error.Should().BeNull();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task DetachedLaunchDoesNotCaptureSessionOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-output-{Guid.NewGuid():N}");
        try
        {
            var store = new LaunchSessionOutputStore(Path.Combine(root, "outputs"));
            var stats = new PlayStatsService(new InMemoryStore());
            var managed = new RecordingManagedHost();
            var runner = new RecordingLaunch();
            var (workflow, _) = await CreateAsync(
                runner, stats, managed, sessionOutputs: store);

            var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true, Detach: true));

            result.Detached.Should().BeTrue();
            (await store.LatestAsync("eco:test")).Should().BeNull();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task Supervised_session_stop_notifies_observer_and_hook_failure_never_changes_launch_result()
    {
        var stops = new List<LaunchSessionStop>();
        var runner = new RecordingLaunch
        {
            Play = new PlayDescriptor(
                "eco:test", "Test game", InstanceId: "main", InstanceName: "Main"),
            OutcomeOverride = new ProcessOutcome(
                Started: true,
                Successful: true,
                ExitCode: 0,
                StandardOutput: "ok",
                StandardError: null,
                Error: null,
                Duration: TimeSpan.FromMilliseconds(1)),
        };
        var (workflow, _) = await CreateAsync(runner);
        workflow.ConfigureSessionStopObserver((stop, _) =>
        {
            stops.Add(stop);
            throw new InvalidOperationException("hook failure");
        });

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Succeeded.Should().BeTrue();
        result.Started.Should().BeTrue();
        result.ExitCode.Should().Be(0);
        var stop = stops.Should().ContainSingle().Subject;
        stop.GameId.Should().Be("eco:test");
        stop.InstanceId.Should().Be("main");
        stop.ExitCode.Should().Be(0);
        stop.SessionId.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Supervised_session_stop_hung_hook_is_bounded_and_does_not_block_post_exit_hooks()
    {
        var runner = new RecordingLaunch
        {
            PostExit = [Hook("Post-exit hook", 5)],
        };
        var (workflow, _) = await CreateAsync(runner);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workflow.ConfigureSessionStopObserver((_, _) => never.Task);
        var chrono = System.Diagnostics.Stopwatch.StartNew();

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        chrono.Stop();
        chrono.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        result.Started.Should().BeTrue();
        result.Successful.Should().BeFalse();
        result.Diagnostics.Should().Contain("Post-exit hook",
            "post-exit hooks still run after the bounded diagnostics hook wait times out");
    }

    [Fact]
    public async Task Session_stop_ordinal_provider_failure_records_zero_sentinel()
    {
        var stops = new List<LaunchSessionStop>();
        var (workflow, _) = await CreateAsync(new RecordingLaunch());
        workflow.ConfigureSessionStopObserver(
            (stop, _) =>
            {
                stops.Add(stop);
                return Task.CompletedTask;
            },
            () => throw new IOException("ordinal store unavailable"));

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Succeeded.Should().BeTrue();
        stops.Should().ContainSingle().Which.CaptureOrdinal.Should().Be(0,
            "a failed stop-time reservation keeps the zero sentinel and is not retried later");
    }

    [Fact]
    public async Task Session_stop_ordinal_provider_hang_is_bounded_falls_back_to_zero_and_post_exit_runs()
    {
        var runner = new RecordingLaunch
        {
            PostExit = [Hook("Post-exit hook", 5)],
        };
        var (workflow, _) = await CreateAsync(runner);
        var stops = new List<LaunchSessionStop>();
        using var release = new ManualResetEventSlim(false);
        workflow.ConfigureSessionStopObserver(
            (stop, _) =>
            {
                stops.Add(stop);
                return Task.CompletedTask;
            },
            () =>
            {
                release.Wait();
                return 42;
            });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        watch.Stop();
        release.Set();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        result.Started.Should().BeTrue();
        result.Successful.Should().BeFalse();
        result.Diagnostics.Should().Contain("Post-exit hook",
            "post-exit hooks still run after the ordinal provider times out");
        stops.Should().ContainSingle().Which.CaptureOrdinal.Should().Be(0);
    }

    [Fact]
    public async Task Shutdown_cancels_hung_session_stop_observer_and_clears_active_tracking()
    {
        var runner = new RecordingLaunch();
        var (workflow, _) = await CreateAsync(runner);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workflow.ConfigureSessionStopObserver(async (_, token) =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
            }
            finally
            {
                completed.TrySetResult();
            }
        });

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Succeeded.Should().BeTrue();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        completed.Task.IsCompleted.Should().BeFalse();
        workflow.ActiveSessionStopObservers.Should().Be(1);

        await workflow.ShutdownSessionStopObserversAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        workflow.ActiveSessionStopObservers.Should().Be(0,
            "the cancelled observer task must complete and release its token source");
    }

    [Fact]
    public async Task Supervised_session_stop_synchronous_blocking_observer_does_not_block_launch_or_discard_capture()
    {
        var runner = new RecordingLaunch
        {
            PostExit = [Hook("Post-exit hook", 5)],
        };
        var (workflow, _) = await CreateAsync(runner);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workflow.ConfigureSessionStopObserver((_, _) =>
        {
            entered.TrySetResult();
            Thread.Sleep(1200);
            completed.TrySetResult();
            return Task.CompletedTask;
        });
        var chrono = System.Diagnostics.Stopwatch.StartNew();

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        chrono.Stop();
        chrono.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1),
            "synchronous work inside the hook must run off the launch thread");
        result.Started.Should().BeTrue();
        result.Successful.Should().BeFalse();
        result.Diagnostics.Should().Contain("Post-exit hook");

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await workflow.ShutdownSessionStopObserversAsync().WaitAsync(TimeSpan.FromSeconds(5));
        workflow.ActiveSessionStopObservers.Should().Be(0);
    }

    [Fact]
    public async Task Detached_launch_never_notifies_session_stop_observer()
    {
        var stops = new List<LaunchSessionStop>();
        var runner = new RecordingLaunch();
        var (workflow, _) = await CreateAsync(runner, defaultDetach: true);
        workflow.ConfigureSessionStopObserver((stop, _) =>
        {
            stops.Add(stop);
            return Task.CompletedTask;
        });

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Detached.Should().BeTrue();
        stops.Should().BeEmpty();
    }

    [Fact]
    public async Task ApprovedLaunchCarriesNativePresenceIntoTheSession()
    {
        var store = new Re.Testing.InMemoryStore();
        var stats = new PlayStatsService(store);
        var runner = new RecordingLaunch
        {
            Play = new PlayDescriptor(
                "eco:test", "Test game", NativeRichPresence: true),
        };
        var (workflow, _) = await CreateAsync(runner, stats);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Succeeded.Should().BeTrue();
        var session = (await stats.SessionsAsync(new PlaySessionQuery("eco:test")))
            .Sessions.Should().ContainSingle().Subject;
        session.NativeRichPresence.Should().BeTrue();
    }

    [Fact]
    public async Task DetachedLaunchReturnsASessionAndKeepsThePlaySessionRunning()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var runner = new RecordingLaunch();
        var managed = new RecordingManagedHost();
        var (workflow, _) = await CreateAsync(runner, stats, managed);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true, Detach: true));

        result.Approved.Should().BeTrue();
        result.Started.Should().BeTrue();
        result.Successful.Should().BeTrue();
        result.ExitCode.Should().BeNull("a detached launch has no exit to report");
        result.Detached.Should().BeTrue();
        result.SessionId.Should().Be("managed-session");
        managed.Calls.Should().Be(1);

        var running = await stats.RunningAsync();
        var play = running.Should().ContainSingle().Subject;
        play.ProcessId.Should().Be(4242);
        play.Tracking.Should().Be(PlayTrackingModes.Detached);
        play.State.Should().NotBe(PlaySessionStates.Exited);
    }

    [Fact]
    public async Task AnExplicitDetachWithPostExitHooksIsRefusedBeforeAnyProcessStarts()
    {
        var runner = new RecordingLaunch
        {
            PostExit = [Hook("Post-exit hook", 0)],
        };
        var managed = new RecordingManagedHost();
        var (workflow, _) = await CreateAsync(runner, playTracker: null, managedHost: managed);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true, Detach: true));

        result.Approved.Should().BeFalse();
        result.Started.Should().BeFalse();
        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be("launch.detach-hooks");
        result.Refusal.Next.Should().Contain("without --detach");
        runner.Starts.Should().Be(0);
        managed.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ADaemonDefaultDetachWithPostExitHooksStaysSupervised()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var runner = new RecordingLaunch
        {
            PostExit = [Hook("Post-exit hook", 0)],
        };
        var managed = new RecordingManagedHost();
        var (workflow, _) = await CreateAsync(
            runner, stats, managedHost: managed, defaultDetach: true);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        result.Detached.Should().BeFalse();
        result.SessionId.Should().BeNull();
        result.Succeeded.Should().BeTrue();
        runner.Starts.Should().Be(1);
        managed.Calls.Should().Be(0, "post-exit hooks make the launch supervised");
        (await stats.RunningAsync()).Should().BeEmpty();
        (await stats.SessionsAsync(new PlaySessionQuery())).Sessions
            .Should().ContainSingle().Which.State.Should().Be(PlaySessionStates.Exited);
    }

    [Fact]
    public async Task MissingApprovalLeavesProcessAndJournalUntouched()
    {
        var runner = new RecordingLaunch();
        var (workflow, workspace) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind),
            Identity: LaunchIdentity.Named("chosen-one")));

        result.Approved.Should().BeFalse();
        result.Succeeded.Should().BeTrue();
        runner.Starts.Should().Be(0);
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task PreviewAndApprovedLaunchShareTheExactDescription()
    {
        var runner = new RecordingLaunch();
        var (workflow, _) = await CreateAsync(runner);

        var preview = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind)));

        preview.Preview.Should().NotBeNull();
        var describedPreview = preview.Preview!;
        describedPreview.Description.Should().BeSameAs(runner.Described);
        describedPreview.Description.Environment.Values.Should().Equal("preview-and-approved");
        describedPreview.Effects.Should().NotBeEmpty();

        var approved = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true));

        approved.Preview.Should().NotBeNull();
        var approvedPreview = approved.Preview!;
        approvedPreview.Description.Should().BeSameAs(runner.Approved);
        runner.Approved.Should().NotBeNull();
        approvedPreview.Description.Should().BeEquivalentTo(runner.Described);
        approvedPreview.Description.Environment.Values.Should().Equal("preview-and-approved");
    }

    [Fact]
    public async Task HandoffLaunchPreviewsOnlyItsProcessAndReadsThenApprovesUnsupervised()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-handoff-{Guid.NewGuid():N}");
        try
        {
            var executable = TestProcess.Executable(Path.Combine(root, "fixture"), "exit 0");
            var runner = new RecordingLaunch
            {
                DescribedOverride = new LaunchDescription(
                    executable,
                    [],
                    "subject",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["{read}"] = "subject/read-area",
                    },
                    new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                    ProcessOwnership.Handoff,
                    Caveat: "the store owns this process"),
            };
            var managed = new RecordingManagedHost();
            var (workflow, _) = await CreateAsync(
                runner,
                managedHost: managed,
                storage: new StorageBoundaryDeclaration(
                    [], [new SealedSubtreeDeclaration("fs", "subject", "store-owned", Custody.Borrowed)]));

            var preview = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind)));

            preview.Approved.Should().BeFalse();
            preview.Refusal.Should().BeNull();
            var planned = preview.Preview.Should().BeOfType<LaunchPreview>().Which;
            planned.Description.Ownership.Should().Be(ProcessOwnership.Handoff);
            planned.Effects.Should().ContainSingle(effect => effect.Write)
                .Which.Should().Be(new Effect("proc", executable, Write: true));
            planned.Effects.Where(effect => !effect.Write).Should().BeEquivalentTo(new[]
            {
                new Effect("fs", "subject", Write: false),
                new Effect("fs", "subject/read-area", Write: false),
            });
            runner.Starts.Should().Be(0);
            managed.Calls.Should().Be(0);

            var approved = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            approved.Refusal.Should().BeNull();
            approved.Approved.Should().BeTrue();
            approved.Started.Should().BeTrue();
            approved.Successful.Should().BeTrue();
            approved.ExitCode.Should().BeNull(
                "a handed-off process is not supervised through exit");
            approved.SessionId.Should().BeNull();
            runner.Starts.Should().Be(1);
            runner.Approved!.Ownership.Should().Be(ProcessOwnership.Handoff);
            runner.Submitted!.Ownership.Should().Be(ProcessOwnership.Handoff);
            runner.Submitted.WaitForExit.Should().BeFalse();
            managed.Calls.Should().Be(0,
                "a handed-off process is owned externally, not supervised by the managed host");
            approved.Preview!.Description.Ownership.Should().Be(ProcessOwnership.Handoff);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task DryRunDoesNotReadVaultOrMintAlias()
    {
        var runner = new RecordingLaunch();
        var source = new RecordingVault();
        var (workflow, _) = await CreateAsync(runner);
        var material = Material(source, placeholder: "");

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind)), material);

        result.Succeeded.Should().BeTrue();
        result.Approved.Should().BeFalse();
        runner.Starts.Should().Be(0);
        source.Uses.Should().Be(0);
    }

    [Fact]
    public async Task ServerAddressCannotIntroduceASecretPlaceholder()
    {
        var runner = new RecordingLaunch { IncludeApprovedSecrets = true };
        var source = new RecordingVault();
        var (workflow, _) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true, ServerAddress: Placeholder), Material(source));

        result.Refusal?.Code.Should().Be("launch.placeholder-in-input");
        runner.Starts.Should().Be(0);
        source.Uses.Should().Be(0);
    }

    [Fact]
    public async Task ApprovedLaunchConsumesOperationAliasOnce()
    {
        var runner = new RecordingLaunch { IncludeApprovedSecrets = true };
        var source = new RecordingVault();
        var (workflow, _) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true), Material(source));

        result.Succeeded.Should().BeTrue();
        source.Uses.Should().Be(1);
        runner.Approved!.Secrets[Placeholder].Should().NotBe(SourceReference);
        runner.Approved.Secrets[Placeholder].Value.Should().StartWith("secret-alias/");
    }

    [Fact]
    public async Task LaunchMaterialSubstitutesPlaceholdersInArgumentsEnvironmentAndCensorsOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-secret-{Guid.NewGuid():N}");
        try
        {
            var fixture = Path.Combine(root, "fixture");
            var executable = TestProcess.Executable(
                fixture,
                "arg 0 ",
                "env TOKEN",
                "out done");
            var described = new LaunchDescription(
                executable,
                [Placeholder],
                "subject",
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                ProcessOwnership.Platform,
                null)
            {
                Environment = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["TOKEN"] = Placeholder,
                },
            };
            var runner = new RecordingLaunch
            {
                DescribedOverride = described,
                IncludeApprovedSecrets = true,
            };
            var store = new LaunchSessionOutputStore(Path.Combine(root, "outputs"));
            var source = new RecordingVault();
            var (workflow, _) = await CreateAsync(runner, sessionOutputs: store);

            var result = await workflow.LaunchAsync(
                new ApplicationLaunchRequest(
                    new LaunchTarget("subject", Kind),
                    AllowLaunch: true),
                Material(source));

            result.Succeeded.Should().BeTrue(result.Error);
            source.Uses.Should().Be(1);
            var latest = await store.LatestAsync("eco:test", "subject");
            latest.Should().NotBeNull();
            var log = await File.ReadAllTextAsync(latest!.Path);
            log.Should().Contain("[secret]");
            log.Should().NotContain("private-token");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ApprovedLaunchCarriesTwoProviderSecrets()
    {
        var runner = new RecordingLaunch { IncludeApprovedSecrets = true };
        var identity = new SecretRef("provider/identity-token");
        var session = new SecretRef("provider/session-token");
        var source = new MultiVault(
            (identity, "identity-token-value"),
            (session, "session-token-value"));
        var (workflow, _) = await CreateAsync(runner);
        var provider = new PluginId("test.credentials");

        var result = await workflow.LaunchAsync(
            new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true),
            [
                new LaunchSecretMaterial(provider, source, identity, "${identity_token}"),
                new LaunchSecretMaterial(provider, source, session, "${session_token}"),
            ]);

        result.Succeeded.Should().BeTrue();
        runner.Approved.Should().NotBeNull();
        runner.Approved!.Secrets.Should().HaveCount(2);
        runner.Approved.Secrets["${identity_token}"].Value.Should().StartWith("secret-alias/");
        runner.Approved.Secrets["${session_token}"].Value.Should().StartWith("secret-alias/");
        runner.Approved.Secrets.Values.Should().OnlyHaveUniqueItems(
            "each lease must issue a distinct alias");
        source.Uses[identity].Should().Be(1);
        source.Uses[session].Should().Be(1);
    }

    [Fact]
    public async Task DuplicateLaunchPlaceholderIsRefusedBeforeVaultRead()
    {
        var runner = new RecordingLaunch();
        var source = new RecordingVault();
        var (workflow, _) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(
            new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true),
            [Material(source), Material(source)]);

        result.Approved.Should().BeFalse();
        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be("launch.credential-invalid");
        result.Refusal.Message.Should().Contain("distinct placeholders");
        runner.Starts.Should().Be(0);
        source.Uses.Should().Be(0);
    }

    [Fact]
    public async Task AnExpiredMaterialRefusesTheWholeSetBeforeAnyVaultRead()
    {
        var runner = new RecordingLaunch();
        var source = new RecordingVault();
        var (workflow, _) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(
            new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true),
            [
                Material(source),
                Material(
                    source,
                    placeholder: "${second_token}",
                    expiryUtc: DateTimeOffset.UtcNow.AddMinutes(-1)),
            ]);

        result.Approved.Should().BeFalse();
        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be("launch.credential-expired");
        runner.Starts.Should().Be(0);
        source.Uses.Should().Be(0,
            "validation runs over the whole set before any provider vault is read");
    }

    [Fact]
    public async Task ExpiredMaterialIsRefusedBeforeVaultRead()
    {
        var runner = new RecordingLaunch();
        var source = new RecordingVault();
        var (workflow, _) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true),
            Material(source, expiryUtc: DateTimeOffset.UtcNow.AddMinutes(-1)));

        result.Approved.Should().BeFalse();
        result.Refusal.Should().NotBeNull();
        var refusal = result.Refusal!;
        refusal.Code.Should().Be("launch.credential-expired");
        refusal.Message.Should().Be("The launch credential has expired.");
        runner.Starts.Should().Be(0);
        source.Uses.Should().Be(0);
    }

    [Fact]
    public async Task InstallingAnotherInstanceRefusesLaunchUntilTheWorkspaceIsReleased()
    {
        var runner = new RecordingLaunch();
        var (workflow, workspace) = await CreateAsync(runner);
        var request = new ApplicationLaunchRequest(new LaunchTarget("subject", Kind), AllowLaunch: true);
        using (ApplyLease.Acquire(workspace))
        {
            var busy = await workflow.LaunchAsync(request);
            busy.Refusal?.Code.Should().Be("launch.workspace-busy");
            busy.Started.Should().BeFalse();
            runner.Starts.Should().Be(0);
        }

        (await workflow.LaunchAsync(request)).Succeeded.Should().BeTrue();
        runner.Starts.Should().Be(1);
    }

    [Theory]
    [InlineData(RecoveryCase.Quarantined, false)]
    [InlineData(RecoveryCase.Quarantined, true)]
    [InlineData(RecoveryCase.Indeterminate, false)]
    [InlineData(RecoveryCase.Indeterminate, true)]
    public async Task UnsafeRecoveryRefusesLaunchBeforeProcessOrSecretUse(
        RecoveryCase recoveryCase,
        bool withCredential)
    {
        var runner = new RecordingLaunch
        {
            IncludeApprovedSecrets = true,
            Caveat = "The ecosystem retains launch ownership.",
        };
        var source = new RecordingVault();
        var (workflow, workspace) = await CreateAsync(runner);
        var interrupted = await WriteInterruptedIntentAsync(workspace, recoveryCase);
        var request = new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true);

        var result = withCredential
            ? await workflow.LaunchAsync(request, Material(source))
            : await workflow.LaunchAsync(request);

        result.Succeeded.Should().BeFalse();
        result.Approved.Should().BeFalse();
        result.Started.Should().BeFalse();
        result.Successful.Should().BeFalse();
        result.ExitCode.Should().BeNull();
        result.Error.Should().BeNull();
        result.Refusal.Should().NotBeNull();
        var refusal = result.Refusal!;
        refusal.Code.Should().Be("launch.recovery-required");
        refusal.Message.Should().Be(
            "Launch is blocked because recovery requires a human decision before another process can start.");
        result.Recovered.Should().Equal($"{interrupted.Id.Value}: {recoveryCase}");
        result.Consent.Should().Contain("IRREVERSIBLE");
        result.Caveat.Should().Be(runner.Caveat);
        runner.Starts.Should().Be(0);
        runner.Approved.Should().BeNull();
        source.Uses.Should().Be(0);

        await using var journal = new SqliteJournal(workspace.Journal);
        var entries = await journal.ReadAllAsync(CancellationToken.None);
        entries.Should().OnlyContain(entry => entry.Step == interrupted.Id);
        entries.Count(entry => entry.Kind == JournalKind.Intent).Should().Be(1);
        entries.Count(entry => entry.Kind == JournalKind.Outcome)
            .Should().Be(recoveryCase == RecoveryCase.Indeterminate ? 1 : 0);
        if (recoveryCase == RecoveryCase.Quarantined)
        {
            File.ReadAllText(Path.Combine(workspace.World, "subject", "interrupted.bin"))
                .Should().Be("unexplained");
            (await journal.UnclosedAsync(CancellationToken.None))
                .Should().ContainSingle().Which.Step.Should().Be(interrupted.Id);
        }
        else
        {
            (await journal.UnclosedAsync(CancellationToken.None)).Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(RecoveryCase.NeverStarted)]
    [InlineData(RecoveryCase.Adopted)]
    public async Task SafeRecoveryKeepsDiagnosticsAndAllowsApprovedLaunch(RecoveryCase recoveryCase)
    {
        var runner = new RecordingLaunch { IncludeApprovedSecrets = true };
        var source = new RecordingVault();
        var (workflow, workspace) = await CreateAsync(runner);
        var interrupted = await WriteInterruptedIntentAsync(workspace, recoveryCase);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true), Material(source));

        result.Succeeded.Should().BeTrue();
        result.Refusal.Should().BeNull();
        result.Recovered.Should().Equal($"{interrupted.Id.Value}: {recoveryCase}");
        runner.Starts.Should().Be(1);
        source.Uses.Should().Be(1);
    }

    [Fact]
    public async Task SeparateApprovedLaunchesUseUniqueInvocationIds()
    {
        var runner = new RecordingLaunch();
        var (workflow, workspace) = await CreateAsync(runner);
        var request = new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true);

        await workflow.LaunchAsync(request);
        await workflow.LaunchAsync(request);

        await using var session = new KernelSession(workspace, []);
        var intents = (await session.ReadJournalAsync(CancellationToken.None))
            .Where(entry => entry.Kind == JournalKind.Intent)
            .ToArray();
        intents.Select(entry => entry.Operation).Should().HaveCount(2).And.OnlyHaveUniqueItems();
        intents.Select(entry => entry.Step).Should().HaveCount(2).And.OnlyHaveUniqueItems();
        intents.Should().OnlyContain(entry => entry.Step.Value == entry.Operation.Value);
    }

    [Fact]
    public async Task CompletedInvocationDoesNotCloseAnotherPendingLaunchIntent()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstIntent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        var runner = new RecordingLaunch
        {
            IncludeApprovedSecrets = true,
            BeforeStartAsync = async token =>
            {
                if (Interlocked.Increment(ref starts) == 1)
                {
                    firstReady.SetResult();
                    await secondReady.Task.WaitAsync(token);
                }
                else
                {
                    secondReady.SetResult();
                    await firstIntent.Task.WaitAsync(token);
                }
            },
        };
        var firstSource = new RecordingVault
        {
            BeforeUseAsync = async token =>
            {
                firstIntent.SetResult();
                await releaseFirst.Task.WaitAsync(token);
            },
        };
        var (workflow, workspace) = await CreateAsync(runner);
        var request = new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), AllowLaunch: true);
        var first = workflow.LaunchAsync(request, Material(firstSource), ct);

        try
        {
            // Both invocations finish recovery before either reaches the process boundary.
            await firstReady.Task.WaitAsync(ct);
            var second = await workflow.LaunchAsync(request, Material(new RecordingVault()), ct);
            second.Succeeded.Should().BeTrue();
            first.IsCompleted.Should().BeFalse();

            await using var journal = new SqliteJournal(workspace.Journal);
            var entries = await journal.ReadAllAsync(ct);
            entries.Select(entry => entry.Kind)
                .Should().Equal(JournalKind.Intent, JournalKind.Intent, JournalKind.Outcome);
            entries[1].Step.Should().Be(entries[2].Step);
            (await journal.UnclosedAsync(ct)).Should().ContainSingle().Which
                .Should().BeEquivalentTo(entries[0]);
        }
        finally
        {
            releaseFirst.TrySetResult();
            await first;
        }

        (await first).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task PreLaunchHookFailureAbortsBeforeGameStarts()
    {
        var runner = new RecordingLaunch
        {
            PreLaunch = [Hook("Pre-launch hook", 3)],
        };
        var (workflow, workspace) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), Identity: LaunchIdentity.Named("chosen-one"), AllowLaunch: true));

        result.Approved.Should().BeTrue();
        result.Started.Should().BeFalse();
        result.Succeeded.Should().BeFalse();
        result.Error.Should().Contain("Pre-launch hook");
        runner.Starts.Should().Be(0);

        // Only the pre-launch hook was journalled; the game step was never bound, so no intent for it.
        await using var session = new KernelSession(workspace, []);
        var journal = await session.ReadJournalAsync(CancellationToken.None);
        journal.Select(item => item.Kind).Should().Equal(JournalKind.Intent, JournalKind.Outcome);
        journal.Select(item => item.Step.Value).Distinct().Should().ContainSingle()
            .Which.Should().EndWith("#pre0");
    }

    [Fact]
    public async Task PreMainAndPostRunInOrderEachJournalled()
    {
        var runner = new RecordingLaunch
        {
            PreLaunch = [Hook("Pre-launch hook", 0)],
            PostExit = [Hook("Post-exit hook", 0)],
        };
        var (workflow, workspace) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), Identity: LaunchIdentity.Named("chosen-one"), AllowLaunch: true));

        result.Succeeded.Should().BeTrue();
        runner.Starts.Should().Be(1);

        // Three steps run in order — pre, game, post — each written intent-then-outcome.
        await using var session = new KernelSession(workspace, []);
        var journal = await session.ReadJournalAsync(CancellationToken.None);
        journal.Select(item => item.Kind).Should().Equal(
            JournalKind.Intent, JournalKind.Outcome,
            JournalKind.Intent, JournalKind.Outcome,
            JournalKind.Intent, JournalKind.Outcome);
        var steps = journal.Where(item => item.Kind == JournalKind.Intent)
            .Select(item => item.Step.Value)
            .ToArray();
        steps.Should().HaveCount(3);
        steps[0].Should().EndWith("#pre0");
        steps[2].Should().EndWith("#post0");
        steps[1].Should().NotContain("#");
    }

    [Fact]
    public async Task PostExitHookFailureLeavesGameStartedButLaunchUnsuccessful()
    {
        var runner = new RecordingLaunch
        {
            PostExit = [Hook("Post-exit hook", 5)],
        };
        var (workflow, _) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind), Identity: LaunchIdentity.Named("chosen-one"), AllowLaunch: true));

        runner.Starts.Should().Be(1);
        result.Started.Should().BeTrue();
        result.Successful.Should().BeFalse();
        result.Succeeded.Should().BeFalse();
        result.Diagnostics.Should().Contain("Post-exit hook");
    }

    [Fact]
    public async Task ConsentEnumeratesEveryHookAsItsOwnStage()
    {
        var runner = new RecordingLaunch
        {
            PreLaunch = [Hook("Pre-launch hook", 0)],
            PostExit = [Hook("Post-exit hook", 0)],
        };
        var (workflow, _) = await CreateAsync(runner);

        var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind)));

        // A dry run: each irreversible step is its own stage, so consent has a line per process.
        result.Approved.Should().BeFalse();
        result.Consent.Split('\n').Should().HaveCount(3);
        result.Consent.Should().Contain("stage 0").And.Contain("stage 1").And.Contain("stage 2");
    }

    private static LaunchHook Hook(string label, int exitCode) => new(
        label,
        Fixture(exitCode),
        [],
        "subject",
        new Dictionary<string, string>(),
        new Dictionary<string, string>());

    /// <summary>A real executable that exits with the chosen code, replacing a POSIX shell on
    /// every platform.</summary>
    private static string Fixture(int exitCode) => TestProcess.Executable(
        Path.Combine(Path.GetTempPath(), $"re-launch-{Guid.NewGuid():N}"),
        $"exit {exitCode}");

    private const string Kind = "eco:test/launch";
    private const string Placeholder = "${access_token}";
    private static readonly SecretRef SourceReference = new("provider/access-token");

    private static async Task<(LaunchWorkflow Workflow, KernelWorkspace Workspace)> CreateAsync(
        RecordingLaunch runner,
        IPlayTracker? playTracker = null,
        IManagedProcessHost? managedHost = null,
        bool defaultDetach = false,
        LaunchSessionOutputStore? sessionOutputs = null,
        StorageBoundaryDeclaration? storage = null)
    {
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(new PluginId("test.vocabulary"), new VocabularyPlugin(), TrustLevel.Trusted);
        host.AddPlugin(new PluginId("test.launch"), new LaunchPlugin(runner, storage), TrustLevel.Signed);
        await host.BuildAsync();
        var workspace = new KernelWorkspace(Path.Combine(
            Path.GetTempPath(), $"re-application-launch-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(Path.Combine(workspace.World, "subject"));
        return (new LaunchWorkflow(
            host,
            workspace,
            playTracker: playTracker,
            managedHost: managedHost,
            defaultDetach: defaultDetach,
            sessionOutputs: sessionOutputs), workspace);
    }

    private static async Task<StepEnvelope> WriteInterruptedIntentAsync(
        KernelWorkspace workspace,
        RecoveryCase recoveryCase)
    {
        const string target = "subject/interrupted.bin";
        var process = recoveryCase == RecoveryCase.Indeterminate;
        var bytes = "expected"u8.ToArray();
        var step = new StepEnvelope(
            new StepId(process ? $"process:{Kind}:subject" : "interrupted:filesystem"),
            [new Effect(process ? "proc" : "fs", process ? "/bin/sh" : target, Write: true)],
            process ? Reversibility.Irreversible : Reversibility.Compensable,
            Interruptible: !process,
            new Payload("test.launch/interrupted@1", bytes));
        IReadOnlyDictionary<string, string> expected = process
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { [target] = Promise.Of(bytes) };
        await using var journal = new SqliteJournal(workspace.Journal);
        await journal.WriteIntentsAsync(
            new OperationId("interrupted:launch"), [(step, expected)], CancellationToken.None);
        if (recoveryCase == RecoveryCase.Quarantined)
            await File.WriteAllTextAsync(Path.Combine(workspace.World, target), "unexplained");
        else if (recoveryCase == RecoveryCase.Adopted)
            await File.WriteAllBytesAsync(Path.Combine(workspace.World, target), bytes);
        return step;
    }

    private static LaunchSecretMaterial Material(
        RecordingVault source,
        string placeholder = Placeholder,
        DateTimeOffset? expiryUtc = null) => new(
        new PluginId("test.credentials"),
        source,
        SourceReference,
        placeholder,
        expiryUtc);

    private sealed class RecordingVault : ISecretVault
    {
        public int Uses { get; private set; }
        public Func<CancellationToken, Task>? BeforeUseAsync { get; init; }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public async Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            Uses++;
            reference.Should().Be(SourceReference);
            if (BeforeUseAsync is not null)
                await BeforeUseAsync(ct);
            return await use("private-token");
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class MultiVault : ISecretVault
    {
        private readonly Dictionary<SecretRef, string> _values;
        public Dictionary<SecretRef, int> Uses { get; } = [];

        public MultiVault(params (SecretRef Reference, string Value)[] values) =>
            _values = values.ToDictionary(item => item.Reference, item => item.Value);

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            Uses[reference] = Uses.GetValueOrDefault(reference) + 1;
            return use(_values[reference]);
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingManagedHost : IManagedProcessHost
    {
        public int Calls { get; private set; }

        public Task<ManagedProcessStatus> StartAsync(
            ManagedProcessSpec spec, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ManagedProcessStatus(
                "managed-session",
                ProcessId: 4242,
                Running: true,
                ExitCode: null,
                OutputPath: "/tmp/managed-session.log",
                StartedAt: DateTimeOffset.UtcNow,
                Error: null,
                ProcessStartedAt: DateTimeOffset.UtcNow));
        }

        public IReadOnlyList<ManagedProcessStatus> List() => [];

        public ManagedProcessStatus? Find(string id) => null;

        public Task StopAsync(string id, CancellationToken ct = default) => Task.CompletedTask;

        public Task<string> ReadOutputAsync(
            string id, int maxChars = 64 * 1024, CancellationToken ct = default) =>
            Task.FromResult(string.Empty);
    }

    private sealed class VocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var policy = new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                TrustLevel.Signed,
                WireMode.Serializable);
            builder.DefineExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds, policy);
            builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, policy);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LaunchPlugin(
        RecordingLaunch runner,
        StorageBoundaryDeclaration? storage = null) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Launchable], "Launch test"));
            builder.Export<ILaunchable>(_ => runner);
            builder.Export<IStorageBoundaryProvider>(_ => new Boundaries(storage));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Boundaries(StorageBoundaryDeclaration? storage = null) : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct) =>
            Task.FromResult(storage ?? new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)], []));
    }

    private sealed class RecordingLaunch : ILaunchable
    {
        private static readonly string LaunchExecutable = Fixture(0);

        public int Starts { get; private set; }
        public LaunchRequest? DescribeRequest { get; private set; }
        public LaunchRequest? Request { get; private set; }
        public LaunchDescription? Described { get; private set; }
        public LaunchDescription? Approved { get; private set; }
        public ProcessSpec? Submitted { get; private set; }
        public bool IncludeApprovedSecrets { get; init; }
        public string? Change { get; init; }
        public string? Caveat { get; init; }
        public IReadOnlyList<LaunchHook>? PreLaunch { get; init; }
        public IReadOnlyList<LaunchHook>? PostExit { get; init; }
        public Func<CancellationToken, Task>? BeforeStartAsync { get; init; }
        public PlayDescriptor? Play { get; init; }
        public LaunchDescription? DescribedOverride { get; init; }
        public ProcessOutcome? OutcomeOverride { get; init; }
        public bool ReturnNullDescription { get; init; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct)
        {
            DescribeRequest = request;
            if (ReturnNullDescription)
                return Task.FromResult<LaunchDescription>(null!);
            if (DescribedOverride is not null)
                return Task.FromResult(DescribedOverride);
            var described = new LaunchDescription(
                LaunchExecutable,
                [],
                subject.Id,
                new Dictionary<string, string>(),
                new Dictionary<string, SecretRef>(),
                ProcessOwnership.Platform,
                Caveat,
                PreLaunch,
                PostExit,
                Play)
            {
                Environment = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RE_LAUNCH_TEST"] = "preview-and-approved",
                },
            };
            Described = described;
            return Task.FromResult(described);
        }

        public async Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            Request = request;
            Approved = approved;
            if (BeforeStartAsync is not null)
                await BeforeStartAsync(ct);
            if (OutcomeOverride is { } outcome)
                return outcome;
            var spec = new ProcessSpec(
                approved.Executable,
                approved.Arguments,
                approved.WorkingArea,
                approved.Areas,
                approved.Environment,
                IncludeApprovedSecrets
                    ? new Dictionary<string, SecretRef>(approved.Secrets)
                    : new Dictionary<string, SecretRef>(),
                WaitForExit: approved.Ownership == ProcessOwnership.Platform,
                new Dictionary<string, string>(),
                approved.Ownership);
            var environment = new Dictionary<string, string> { ["RE_LAUNCH_TEST"] = "changed" };
            if (Change == "mutation")
            {
                var original = (Dictionary<string, string>)Described!.Environment;
                original["RE_LAUNCH_TEST"] = "changed";
                spec = spec with { Environment = original };
            }

            var submitted = Change switch
            {
                "argv" => spec with { Arguments = ["-c", "exit 17"] },
                "environment" => spec with { Environment = environment },
                "secret" => spec with { Secrets = new Dictionary<string, SecretRef> { ["{secret}"] = new("different") } },
                "ownership" => spec with { Ownership = ProcessOwnership.Detached, WaitForExit = false },
                "inheritance" => spec with { ScrubSensitiveEnvironment = false },
                _ => spec,
            };
            Submitted = submitted;
            return await starter.StartAsync(submitted, ct);
        }
    }
}
