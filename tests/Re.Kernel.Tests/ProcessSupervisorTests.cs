using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>Process effects obey the same invariants as filesystem and network effects, while
/// remaining irreversible outside effects rather than pretending to have a world fingerprint.</summary>
public sealed class ProcessSupervisorTests
{
    private static readonly string Shell = TestProcess.Executable(
        Path.Combine(Path.GetTempPath(), $"re-proc-fixture-{Guid.NewGuid():N}"),
        "exit 0");

    [Fact]
    public async Task Inv01_AnUngrantedProcessIsRefusedBeforeIntentOrSpawn()
    {
        await using var journal = new RecordingJournal();
        var executor = new RecordingExecutor(journal);
        var supervisor = new ProcessSupervisor(
            journal,
            Broker(proc: Array.Empty<string>(), fs: new[] { "subject" }),
            executor);

        var start = () => supervisor.Bind(new OperationId("run:1"), Step()).StartAsync(
            Spec(), CancellationToken.None);

        await start.Should().ThrowAsync<CapabilityRefusedException>();
        journal.Events.Should().BeEmpty(
            "a request that never acquired a handle has no outside effect to recover");
        executor.Calls.Should().Be(0, "refusal must happen before the spawn seam is reached");
    }

    [Fact]
    public async Task Inv03_IntentIsDurableBeforeTheSpawnSeamAndOneOutcomeClosesIt()
    {
        await using var journal = new RecordingJournal();
        var executor = new RecordingExecutor(journal);
        var supervisor = new ProcessSupervisor(
            journal,
            Broker(proc: new[] { Shell }, fs: new[] { "subject" }),
            executor);

        var outcome = await supervisor.Bind(new OperationId("run:1"), Step()).StartAsync(
            Spec(), CancellationToken.None);

        outcome.Successful.Should().BeTrue();
        journal.Events.Should().Equal("intent", "spawn", "outcome");
        executor.Calls.Should().Be(1);
    }

    [Fact]
    public async Task AProcessAreaResolvesInsideTheDeclaredRealm()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-process-realm-" + Guid.NewGuid().ToString("n"));
        try
        {
            var defaultRealm = Realm(Path.Combine(root, "default"));
            var external = Realm(Path.Combine(root, "external"));
            var externalWork = Path.Combine(root, "external", "world", "subject");
            await using var journal = new RecordingJournal();
            var broker = new CapabilityBroker(
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["proc"] = new[] { "/bin/pwd" },
                    ["fs"] = new[] { "subject" },
                },
                seals: null,
                roots: new[] { "external" });
            var executor = new LocalProcessExecutor(
                new Secrets(),
                defaultRealm,
                new Dictionary<string, LocalRealm>(StringComparer.Ordinal)
                {
                    ["external"] = external,
                });
            var supervisor = new ProcessSupervisor(journal, broker, executor);
            var step = new StepEnvelope(
                new StepId("process:external"),
                new[]
                {
                    new Effect("proc", "/bin/pwd", Write: true),
                    new Effect("fs", "subject", Write: false),
                },
                Reversibility.Irreversible,
                Interruptible: false,
                new Payload("test/process@1", default))
            {
                Root = "external",
            };
            var spec = new ProcessSpec(
                Executable: "/bin/pwd",
                Arguments: Array.Empty<string>(),
                WorkingArea: "subject",
                Areas: new Dictionary<string, string>(),
                Environment: new Dictionary<string, string>(),
                Secrets: new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                Censor: new Dictionary<string, string>(),
                Ownership: ProcessOwnership.Platform);

            var outcome = await supervisor.Bind(new OperationId("run:external"), step)
                .StartAsync(spec, CancellationToken.None);

            outcome.Successful.Should().BeTrue(outcome.Error);
            outcome.StandardOutput.Should().NotBeNull();
            Path.GetFullPath(outcome.StandardOutput!.Trim()).Should().Be(
                Path.GetFullPath(externalWork),
                "the process must start in the named root, not the session default");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ADeclaredRealmRootIsPassedToTheExecutor()
    {
        await using var journal = new RecordingJournal();
        var executor = new RecordingExecutor(journal);
        var broker = new CapabilityBroker(
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["proc"] = new[] { Shell },
                ["fs"] = new[] { "subject" },
            },
            seals: null,
            roots: new[] { "external" });
        var supervisor = new ProcessSupervisor(journal, broker, executor);
        var step = Step() with { Root = "external" };

        var outcome = await supervisor.Bind(new OperationId("run:external"), step)
            .StartAsync(Spec(), CancellationToken.None);

        outcome.Successful.Should().BeTrue();
        executor.Root.Should().Be("external",
            "the executor must resolve areas and the executable against the named realm, not the default one");
    }

    [Fact]
    public async Task Inv04_CancellationAfterIntentStillClosesItExactlyOnce()
    {
        await using var journal = new RecordingJournal();
        var executor = new RecordingExecutor(journal) { Cancel = true };
        var supervisor = new ProcessSupervisor(
            journal,
            Broker(proc: new[] { Shell }, fs: new[] { "subject" }),
            executor);

        var outcome = await supervisor.Bind(new OperationId("run:1"), Step()).StartAsync(
            Spec(), CancellationToken.None);

        outcome.Successful.Should().BeFalse();
        outcome.Error.Should().Contain("cancelled");
        journal.Events.Should().Equal("intent", "spawn", "outcome");
    }

    [Fact]
    public async Task GenericExecutorFailureReturnsStableDiagnosticWithoutExceptionText()
    {
        const string secret = "executor-error-secret-sentinel";
        await using var journal = new RecordingJournal();
        var supervisor = new ProcessSupervisor(
            journal,
            Broker(proc: new[] { Shell }, fs: new[] { "subject" }),
            new ThrowingExecutor(secret));

        var outcome = await supervisor.Bind(new OperationId("run:error"), Step()).StartAsync(
            Spec(), CancellationToken.None);

        outcome.Successful.Should().BeFalse();
        outcome.Error.Should().Be("process.start-failed").And.NotContain(secret);
        journal.Events.Should().Equal("intent", "outcome");
    }

    [Fact]
    public async Task Inv01_AForgedProcessHandleCannotReachTheOperatingSystem()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-forged-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var executor = new LocalProcessExecutor(new Secrets(), realm);
            var start = () => executor.StartAsync(
                Spec(), new ForgedCapability(), CancellationToken.None);

            await start.Should().ThrowAsync<CapabilityRefusedException>()
                .WithMessage("*not issued by the kernel*");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ABoundProcessBoundaryIsSingleUse()
    {
        await using var journal = new RecordingJournal();
        var supervisor = new ProcessSupervisor(
            journal,
            Broker(proc: new[] { Shell }, fs: new[] { "subject" }),
            new RecordingExecutor(journal));
        var starter = supervisor.Bind(new OperationId("run:1"), Step());

        await starter.StartAsync(Spec(), CancellationToken.None);
        var second = () => starter.StartAsync(Spec(), CancellationToken.None);

        await second.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already reached*");
    }

    [Fact]
    public async Task SecretValuesExistOnlyInsideTheSpawnCallbackAndAreCensored()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-secret-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var shell = TestProcess.Executable(root, "arg 0", "argerr 0");
            var broker = Broker(proc: new[] { shell }, fs: new[] { "subject" });
            var secrets = new Secrets();
            var secret = await secrets.StoreAsync("do-not-leak");
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(journal, broker, secrets, realm);
            var spec = Spec() with
            {
                Executable = shell,
                Arguments = ["{token}"],
                Secrets = new Dictionary<string, SecretRef> { ["{token}"] = secret },
            };

            var outcome = await supervisor.Bind(new OperationId("run:secret"), Step(shell))
                .StartAsync(spec, CancellationToken.None);

            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput!.TrimEnd().Should().Be("[secret]");
            outcome.StandardError!.TrimEnd().Should().Be("[secret]");
            outcome.StandardOutput.Should().NotContain("do-not-leak");
            outcome.StandardError.Should().NotContain("do-not-leak");
            secrets.ActiveCallbacks.Should().Be(0,
                "the value must not survive the callback that supervised the child");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ProcessTemplatesNeverRescanInsertedValues()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-template-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var broker = Broker(proc: [Shell], fs: ["subject"]);
            var secrets = new Secrets();
            var first = await secrets.StoreAsync("literal {second}");
            var second = await secrets.StoreAsync("another literal");
            var host = new RecordingManagedHost();
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(journal, broker, secrets, realm, host);
            var spec = DetachedSpec() with
            {
                Arguments = ["{first}", "{second}"],
                Environment = new Dictionary<string, string> { ["EXAMPLE"] = "value={first}" },
                Secrets = new Dictionary<string, SecretRef> { ["{first}"] = first, ["{second}"] = second },
            };

            var outcome = await supervisor.Bind(new OperationId("run:template"), Step())
                .StartAsync(spec, CancellationToken.None);

            outcome.Started.Should().BeTrue();
            host.Spec!.Arguments.Should().Equal("literal {second}", "another literal");
            host.Spec.Environment["EXAMPLE"].Should().Be("value=literal {second}");
            host.Spec.ToString().Should().NotContain("literal");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TwoSecretValuesAreSubstitutedAndCensoredIndependently()
    {
        // The launch contract grew a multi-secret shape for online game sessions. The kernel is
        // the last place a value can become visible in output, so prove both slots resolve, a
        // repeated placeholder sees the same value, and neither literal reaches the captured
        // streams. This is the guard the platform-level two-material test will lean on.
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-two-secrets-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var shell = TestProcess.Executable(root, "args-join |");
            var broker = Broker(proc: new[] { shell }, fs: new[] { "subject" });
            var secrets = new Secrets();
            var identity = await secrets.StoreAsync("identity-do-not-leak");
            var session = await secrets.StoreAsync("session-do-not-leak");
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(journal, broker, secrets, realm);
            var spec = Spec() with
            {
                Executable = shell,
                Arguments =
                [
                    "{identity}",
                    "{session}",
                ],
                Secrets = new Dictionary<string, SecretRef>
                {
                    ["{identity}"] = identity,
                    ["{session}"] = session,
                },
            };

            var outcome = await supervisor.Bind(new OperationId("run:two-secrets"), Step(shell))
                .StartAsync(spec, CancellationToken.None);

            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput!.TrimEnd().Should().Be("[secret]|[secret]");
            outcome.StandardOutput.Should().NotContain("identity-do-not-leak")
                .And.NotContain("session-do-not-leak");
            secrets.ActiveCallbacks.Should().Be(0,
                "both values must be consumed inside the supervised spawn callback");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task OverlappingCensorLiteralsAreMaskedAsOneSpan()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-overlap-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var shell = TestProcess.Executable(root, "out SECRETALPHABETA");
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { shell }, fs: new[] { "subject" }),
                new Secrets(), realm);
            var spec = Spec() with
            {
                Executable = shell,
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["SECRETALPHA"] = "[one]",
                    ["ALPHABETA"] = "[two]",
                },
            };

            var outcome = await supervisor.Bind(new OperationId("run:overlap"), Step(shell))
                .StartAsync(spec, CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput!.TrimEnd().Should().Be("[one]");
            outcome.StandardOutput.Should().NotContain("SECRETALPHA")
                .And.NotContain("ALPHABETA");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ADescendantHoldingTheOutputPipeDoesNotHangTheOutcome()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-drain-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            await using var journal = new RecordingJournal();
            var shell = "/bin/sh";
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { shell }, fs: new[] { "subject" }),
                new Secrets(), realm);
            var spec = Spec() with
            {
                Executable = shell,
                Arguments = ["-c", "printf 'parent\\n'; (sleep 3) & exit 0"],
            };

            var task = supervisor.Bind(new OperationId("run:drain"), Step(shell))
                .StartAsync(spec, CancellationToken.None);
            var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));

            finished.Should().BeSameAs(task, "a held pipe must not pin the process outcome");
            var outcome = await task;
            outcome.Started.Should().BeTrue();
            outcome.ExitCode.Should().Be(0);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ACensorReplacementIsNotRescannedForOtherLiterals()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-rescan-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var shell = TestProcess.Executable(root, "out ALPHA");
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { shell }, fs: new[] { "subject" }),
                new Secrets(), realm);
            var spec = Spec() with
            {
                Executable = shell,
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ALPHA"] = "REPLACED",
                    ["REPLACED"] = "[double]",
                },
            };

            var outcome = await supervisor.Bind(new OperationId("run:rescan"), Step(shell))
                .StartAsync(spec, CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput!.TrimEnd().Should().Be("REPLACED");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ACensorLiteralSplitAcrossReadsIsStillMasked()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-split-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var filler = new string('a', 4090);
            var shell = TestProcess.Executable(root, $"out {filler}SECRETTOKEN");
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { shell }, fs: new[] { "subject" }),
                new Secrets(), realm);
            var spec = Spec() with
            {
                Executable = shell,
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["SECRETTOKEN"] = "[secret]",
                },
            };

            var outcome = await supervisor.Bind(new OperationId("run:split"), Step(shell))
                .StartAsync(spec, CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput.Should().Contain("[secret]");
            outcome.StandardOutput.Should().NotContain("SECRET").And.NotContain("TOKEN");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SupervisedOutputIsCappedAfterRedaction()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-cap-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            // A one-character literal expands tenfold; the raw 7000 characters fit the 64 KiB raw
            // tail but the masked text does not, so the bound must be applied after masking.
            var filler = new string('X', 7000);
            var shell = TestProcess.Executable(root, $"out {filler}");
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { shell }, fs: new[] { "subject" }),
                new Secrets(), realm);
            var spec = Spec() with
            {
                Executable = shell,
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["X"] = "SECRETSECRET",
                },
            };

            var outcome = await supervisor.Bind(new OperationId("run:cap"), Step(shell))
                .StartAsync(spec, CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput.Should().NotBeNullOrEmpty();
            outcome.StandardOutput!.Length.Should().BeLessOrEqualTo(64 * 1024);
            outcome.StandardOutput.Should().NotContain("X");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AManagedExecutableTargetIsResolvedInsideTheRealmAfterTheProcDemand()
    {
        // A managed runtime is not an absolute path: it lives inside the world at a realm-relative
        // target. The supervisor must resolve it to its concrete on-disk path before Process.Start,
        // exactly the bridge a managed Java generation needs and the one discovered runtimes skip.
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-managed-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var runtimeDir = Path.Combine(root, "world", "subject", "runtime");
            var name = OperatingSystem.IsWindows() ? "java.exe" : "java";
            TestProcess.ExecutableNamed(runtimeDir, name, "out managed");

            var target = $"subject/runtime/{name}";
            var step = new StepEnvelope(
                new StepId("process:subject:managed"),
                new[]
                {
                    new Effect("proc", target, Write: true),
                    new Effect("fs", "subject", Write: false),
                },
                Reversibility.Irreversible,
                Interruptible: false,
                new Payload("test/process@1", default));
            var spec = new ProcessSpec(
                Executable: target,
                Arguments: Array.Empty<string>(),
                WorkingArea: "subject",
                Areas: new Dictionary<string, string>(),
                Environment: new Dictionary<string, string>(),
                Secrets: new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                Censor: new Dictionary<string, string>(),
                Ownership: ProcessOwnership.Platform);
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal, Broker(proc: new[] { target }, fs: new[] { "subject" }),
                new Secrets(), realm);

            var outcome = await supervisor.Bind(new OperationId("run:managed"), step)
                .StartAsync(spec, CancellationToken.None);

            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput!.TrimEnd().Should().Be("managed");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task AnExternalWorkingDirectoryIsPassedThroughOnlyWhenTheStepAuthorizesIt()
    {
        // Sunrise's launcher owns a game folder outside the kernel realm. The working directory is
        // where the child starts, not a realm write; the step still has to declare it as an fs read
        // and the broker still has to grant it before Process.Start.
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-external-{Guid.NewGuid():N}");
        var external = Path.Combine(root, "sunrise-home");
        Directory.CreateDirectory(external);
        try
        {
            var realm = Realm(root);
            var shell = TestProcess.Executable(root, "pwd");
            var step = new StepEnvelope(
                new StepId("process:subject:external"),
                new[]
                {
                    new Effect("proc", shell, Write: true),
                    new Effect("fs", external, Write: false),
                },
                Reversibility.Irreversible,
                Interruptible: false,
                new Payload("test/process@1", default));
            var spec = new ProcessSpec(
                Executable: shell,
                Arguments: [],
                WorkingArea: external,
                Areas: new Dictionary<string, string>(),
                Environment: new Dictionary<string, string>(),
                Secrets: new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                Censor: new Dictionary<string, string>(),
                Ownership: ProcessOwnership.Platform);
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal, Broker(proc: [shell], fs: [external]), new Secrets(), realm);

            var outcome = await supervisor.Bind(new OperationId("run:external"), step)
                .StartAsync(spec, CancellationToken.None);

            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeTrue();
            outcome.StandardOutput!.Trim().Should().Be(external);
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task AnAreaResolvingToAPathWithTheListSeparatorIsRefusedBeforeSpawn()
    {
        // The path-list separator in a materialized area path is the classpath separator on Unix
        // and the path-list separator on Windows: a launch that joined it would split every
        // following entry, so the process must be refused here rather than started with a
        // shattered classpath. The subject kind eco:minecraft carries exactly such a colon on
        // Unix, which is why an area built from it is rejected there.
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-colon-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var colonArea = $"eco{Path.PathSeparator}minecraft/instance/x";
            var step = new StepEnvelope(
                new StepId("process:subject:colon"),
                new[]
                {
                    new Effect("proc", Shell, Write: true),
                    new Effect("fs", "subject", Write: false),
                    new Effect("fs", colonArea, Write: false),
                },
                Reversibility.Irreversible,
                Interruptible: false,
                new Payload("test/process@1", default));
            var spec = new ProcessSpec(
                Executable: Shell,
                Arguments: Array.Empty<string>(),
                WorkingArea: "subject",
                Areas: new Dictionary<string, string> { ["${cp}"] = colonArea },
                Environment: new Dictionary<string, string>(),
                Secrets: new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                Censor: new Dictionary<string, string>(),
                Ownership: ProcessOwnership.Platform);
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal, Broker(proc: new[] { Shell }, fs: new[] { "subject", colonArea }),
                new Secrets(), realm);

            var outcome = await supervisor
                .Bind(new OperationId("run:colon"), step)
                .StartAsync(spec, CancellationToken.None);

            outcome.Started.Should().BeFalse("a colon in a materialized area path is refused");
            outcome.Error.Should().Be("process.area-path-separator");
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RecoveryClosesAnUncertainProcessIntentWithoutReplayingIt()
    {
        await using var journal = new RecordingJournal();
        await journal.WriteIntentsAsync(
            new OperationId("run:lost"),
            new[]
            {
                (Step(), (IReadOnlyDictionary<string, string>)
                    new Dictionary<string, string>()),
            },
            CancellationToken.None);
        var observer = new NeverObserve();

        var report = await new Recovery(journal, observer).RunAsync(CancellationToken.None);

        report.Steps.Should().ContainSingle().Which.Case.Should().Be(RecoveryCase.Indeterminate);
        journal.Events.Should().Equal("intent", "outcome");
        observer.Calls.Should().Be(0,
            "a process has no filesystem fingerprint and must never be interpreted as one");
    }

    [Fact]
    public async Task ADetachedManagedStartReturnsSessionIdAndPidWithoutWaiting()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-managed-host-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var host = new RecordingManagedHost();
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { Shell }, fs: new[] { "subject" }),
                new Secrets(),
                realm,
                host);

            var outcome = await supervisor.Bind(new OperationId("run:managed"), Step())
                .StartAsync(DetachedSpec(), CancellationToken.None);

            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeTrue();
            outcome.SessionId.Should().Be("managed-session");
            outcome.ProcessId.Should().Be(4242);
            outcome.ExitCode.Should().BeNull("a detached start has no exit to report");
            outcome.StandardOutput.Should().BeNull();
            host.Calls.Should().Be(1);
            host.Spec!.Executable.Should().Be(Shell);
            host.Spec.Arguments.Should().BeEmpty();
            journal.Events.Should().Equal("intent", "outcome");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task APlatformProcessStaysSupervisedEvenWhenAManagedHostIsComposed()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-managed-supervised-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            var host = new RecordingManagedHost();
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { Shell }, fs: new[] { "subject" }),
                new Secrets(),
                realm,
                host);

            var outcome = await supervisor.Bind(new OperationId("run:supervised"), Step())
                .StartAsync(Spec(), CancellationToken.None);

            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeTrue();
            outcome.ExitCode.Should().Be(0);
            outcome.SessionId.Should().BeNull();
            host.Calls.Should().Be(0, "platform ownership is supervised here, never handed off");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ADetachedStartWithoutAManagedHostStillStartsTheProcess()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-proc-detached-{Guid.NewGuid():N}");
        try
        {
            var realm = Realm(root);
            await using var journal = new RecordingJournal();
            var supervisor = new ProcessSupervisor(
                journal,
                Broker(proc: new[] { Shell }, fs: new[] { "subject" }),
                new Secrets(),
                realm);

            var outcome = await supervisor.Bind(new OperationId("run:detached"), Step())
                .StartAsync(DetachedSpec(), CancellationToken.None);

            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeTrue();
            outcome.ProcessId.Should().NotBeNull();
            outcome.SessionId.Should().BeNull();
            outcome.ExitCode.Should().BeNull();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static ProcessSpec DetachedSpec() => Spec() with
    {
        WaitForExit = false,
        Ownership = ProcessOwnership.Detached,
    };

    private sealed class RecordingManagedHost : IManagedProcessHost
    {
        public int Calls { get; private set; }
        public ManagedProcessSpec? Spec { get; private set; }

        public Task<ManagedProcessStatus> StartAsync(
            ManagedProcessSpec spec, CancellationToken ct = default)
        {
            Calls++;
            Spec = spec;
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

    private static StepEnvelope Step(string? executable = null) => new(
        new StepId("process:subject"),
        new[]
        {
            new Effect("proc", executable ?? Shell, Write: true),
            new Effect("fs", "subject", Write: false),
        },
        Reversibility.Irreversible,
        Interruptible: false,
        new Payload("test/process@1", default));

    private static ProcessSpec Spec() => new(
        Executable: Shell,
        Arguments: [],
        WorkingArea: "subject",
        Areas: new Dictionary<string, string>(),
        Environment: new Dictionary<string, string>(),
        Secrets: new Dictionary<string, SecretRef>(),
        WaitForExit: true,
        Censor: new Dictionary<string, string>(),
        Ownership: ProcessOwnership.Platform);

    private static CapabilityBroker Broker(string[] proc, string[] fs) => new(
        new Dictionary<string, IReadOnlyList<string>>
        {
            ["proc"] = proc,
            ["fs"] = fs,
        });

    private static LocalRealm Realm(string root)
    {
        var realm = new LocalRealm(
            Path.Combine(root, "world"),
            Path.Combine(root, "stage"),
            Path.Combine(root, "store"));
        Directory.CreateDirectory(Path.Combine(root, "world", "subject"));
        return realm;
    }

    private sealed class RecordingExecutor(RecordingJournal journal) : IProcessExecutor
    {
        public int Calls { get; private set; }
        public bool Cancel { get; init; }
        public string? Root { get; private set; }

        public Task<ProcessOutcome> StartAsync(
            ProcessSpec spec, ICapability capability, string? root, CancellationToken ct)
        {
            Root = root;
            return StartAsync(spec, capability, ct);
        }

        public Task<ProcessOutcome> StartAsync(
            ProcessSpec spec, ICapability capability, CancellationToken ct)
        {
            journal.Events.Add("spawn");
            journal.Events.Should().Contain("intent", "the write-ahead record must already be durable");
            Calls++;
            if (Cancel)
                throw new OperationCanceledException();
            return Task.FromResult(new ProcessOutcome(
                Started: true, Successful: true, ExitCode: 0,
                StandardOutput: string.Empty, StandardError: string.Empty,
                Error: null, Duration: TimeSpan.Zero));
        }
    }

    private sealed class ThrowingExecutor(string message) : IProcessExecutor
    {
        public Task<ProcessOutcome> StartAsync(
            ProcessSpec spec, ICapability capability, CancellationToken ct) =>
            Task.FromException<ProcessOutcome>(new InvalidOperationException(message));
    }

    private sealed class RecordingJournal : IJournal
    {
        private readonly List<JournalEntry> _open = [];
        public List<string> Events { get; } = [];

        public Task WriteIntentsAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step,
                IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            Events.Add("intent");
            foreach (var (step, expected) in steps)
                _open.Add(new JournalEntry(
                    _open.Count + 1, operation, step.Id, JournalKind.Intent,
                    step.Effects, expected));
            return Task.CompletedTask;
        }

        public Task WriteOutcomesAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step,
                IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            Events.Add("outcome");
            foreach (var (step, _) in steps)
                _open.RemoveAll(entry => entry.Step == step.Id);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>(_open.ToList());

        public Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>(_open.ToList());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ForgedCapability : ICapability
    {
        public IReadOnlyList<Effect> Effects { get; } = [];
        public bool IsRevoked => false;
        public ICapability Attenuate(IReadOnlyList<Effect> subset) => this;
        public void Dispose() { }
    }

    private sealed class Secrets : ISecretVault
    {
        private readonly Dictionary<SecretRef, string> _values = [];
        public int ActiveCallbacks { get; private set; }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            var reference = new SecretRef(Guid.NewGuid().ToString("N"));
            _values[reference] = value;
            return Task.FromResult(reference);
        }

        public async Task<T> UseAsync<T>(
            SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default)
        {
            ActiveCallbacks++;
            try
            {
                return await use(_values[reference]);
            }
            finally
            {
                ActiveCallbacks--;
            }
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            _values.Remove(reference);
            return Task.CompletedTask;
        }
    }

    private sealed class NeverObserve : IWorldObserver
    {
        public int Calls { get; private set; }
        public Task<Fingerprint?> ObserveAsync(
            Effect effect, Fingerprint? promised, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<Fingerprint?>(null);
        }
        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            Task.FromResult(false);
        public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
            Task.CompletedTask;
    }
}
