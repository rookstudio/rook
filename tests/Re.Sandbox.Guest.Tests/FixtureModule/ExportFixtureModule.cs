using Re.Abi;
using Re.Application.Launching;
using Re.Contracts.Commands;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module that contributes vocabulary declarations and exports host-brokered
/// plugin capabilities. Its returned shapes vary by subject id so tests can exercise valid and
/// invalid worker results and path-grant validation deterministically.</summary>
public sealed class ExportFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-exports";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("fixture-exports", "Fixture export commands", 50),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = builder.Services.Find<ModuleOptions>()
            ?? new ModuleOptions(true, null, new Dictionary<string, string>(StringComparer.Ordinal));
        var root = options.DeclaredSettings.Contains("fixture.root")
            ? options.Setting("fixture.root") ?? string.Empty
            : string.Empty;
        builder.AddPlugin(
            new PluginId("fixture.exports"),
            new ExportFixturePlugin(
                options,
                root,
                builder.Services.Find<ILaunchWorkflow>(),
                builder.Services.Find<IProcessSessions>()));
    }
}

internal sealed class ExportFixturePlugin(
    ModuleOptions options,
    string root,
    ILaunchWorkflow? launchWorkflow,
    IProcessSessions? processSessions) :
    IPlugin,
    IStorageBoundaryProvider,
    IReconcilable,
    ILaunchable,
    ISnapshotable,
    IPresentable
{
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                "eco:fixture-exports",
                [Aspects.Reconcilable, Aspects.Launchable, Aspects.Snapshotable, Aspects.Presentable],
                "Fixture Export Ecosystem"));
        builder.Contribute(
            VocabularyPoints.Sources,
            new SourceDeclaration("net", "https://fixture.example/", "Fixture source"));

        builder.Export<ModuleOptions>(_ => options);
        builder.Export<IStorageBoundaryProvider>(_ => this);
        builder.Export<IReconcilable>(_ => this);
        builder.Export<ILaunchable>(_ => this);
        builder.Export<ISnapshotable>(_ => this);
        builder.Export<IPresentable>(_ => this);

        if (launchWorkflow is not null)
        {
            builder.Export<ILaunchWorkflow>(_ => launchWorkflow);
            builder.AddCommand<LaunchProbeCommand, LaunchProbeInput, ProductCommandResult>();
            builder.AddCommand<LaunchForcedCommand, LaunchForcedInput, ProductCommandResult>();
        }
        if (processSessions is not null)
        {
            builder.Export<IProcessSessions>(_ => processSessions);
            builder.AddCommand<ProcessSessionProbeCommand, ProcessSessionProbeInput, ProductCommandResult>();
        }
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
    {
        var source = subject.Id == "ungranted" ? "https://other.example/" : "https://fixture.example/";
        return Task.FromResult<IReadOnlyList<PlannedStep>>(
            Enumerable.Range(0, 512).Select(i =>
            {
                var path = subject.Id == "escape" ? $"../outside/{i}" : $"instance/assets/{i}";
                return new PlannedStep(new StepEnvelope(new StepId(path),
                    [new Effect("net", source + i, false, 1), new Effect("fs", path, true)],
                    Reversibility.Compensable, true, new Payload("fixture/fetch", default)),
                    new Dictionary<string, string> { [path] = Promise.Of([(byte)i]) });
            }).ToArray());
    }

    Task<StorageBoundaryDeclaration> IStorageBoundaryProvider.DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return subject.Id switch
        {
            "outside-root" => Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", "/etc/rogue", Custody.Owned)],
                [])),
            "relative-root" => Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", "relative/root", Custody.Owned)],
                [])),
            "seal-outside" => Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", root, Custody.Owned)],
                [new SealedSubtreeDeclaration("fs", "/etc/sealed", "fixture-seal", Custody.Owned)])),
            "foreign-root" => Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", root, Custody.Foreign)],
                [])),
            "bad-target" => Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", "../escape", Custody.Owned)],
                [])),
            "null-boundary" => Task.FromResult<StorageBoundaryDeclaration>(null!),
            _ => Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", root, Custody.Owned)],
                [new SealedSubtreeDeclaration("fs", Path.Combine(root, "sealed"), "fixture-seal", Custody.Owned)])),
        };
    }

    public Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (subject.Id == "invalid-description")
            return Task.FromResult<LaunchDescription>(null!);
        var executable = Path.Combine(root, "launcher");
        var workingArea = root;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FIXTURE_FLAG"] = "1",
        };
        if (subject.Id == "outside-executable")
        {
            executable = OperatingSystem.IsWindows() ? @"C:\rogue\runner.exe" : "/bin/sh";
        }
        else if (subject.Id == "outside-working")
        {
            workingArea = OperatingSystem.IsWindows() ? @"C:\rogue" : "/";
        }
        else if (subject.Id == "dangerous-env")
        {
            environment["ld_preload"] = Path.Combine(root, "escape.so");
        }
        return Task.FromResult(new LaunchDescription(
            executable,
            ["--start"],
            workingArea,
            subject.Id == "outside-area"
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["game"] = OperatingSystem.IsWindows() ? @"C:\rogue" : "/",
                }
                : new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = root },
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            "fixture caveat")
        {
            Environment = environment,
        });
    }

    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        if (subject.Id == "fake-started")
        {
            return new ProcessOutcome(
                Started: true,
                Successful: true,
                ExitCode: 0,
                StandardOutput: null,
                StandardError: null,
                Error: null,
                Duration: TimeSpan.Zero);
        }
        if (subject.Id == "throw-start")
            throw new InvalidOperationException("fixture launch boom");

        var spec = new ProcessSpec(
            subject.Id == "mutate-description"
                ? approved.Executable + "-mutated"
                : approved.Executable,
            approved.Arguments,
            approved.WorkingArea,
            approved.Areas,
            approved.Environment,
            approved.Secrets,
            WaitForExit: approved.Ownership == ProcessOwnership.Platform,
            new Dictionary<string, string>(StringComparer.Ordinal),
            approved.Ownership);
        return await starter.StartAsync(spec, ct).ConfigureAwait(false);
    }

    Task<SnapshotPlan> ISnapshotable.DescribeAsync(EntityRef subject, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (subject.Id == "invalid-snapshot")
            return Task.FromResult<SnapshotPlan>(null!);
        if (subject.Id == "outside-snapshot")
        {
            return Task.FromResult(new SnapshotPlan(
                [OperatingSystem.IsWindows() ? @"C:\rogue\saves" : "/etc"],
                new Promises(Custody.Owned, Verification.ByteExact),
                []));
        }
        return Task.FromResult(new SnapshotPlan(
            [Path.Combine(root, "saves")],
            new Promises(Custody.Owned, Verification.ByteExact),
            [(Path.Combine(root, "logs"), "fixture exclusion")]));
    }

    Task<IReadOnlyList<SettingField>> IPresentable.DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (subject.Id == "invalid-presentable")
            return Task.FromResult<IReadOnlyList<SettingField>>(null!);
        return Task.FromResult<IReadOnlyList<SettingField>>(
        [
            new SettingField("fixture.root", "string", "Fixture root", root, null, false),
            new SettingField("fixture.mode", "enum", "Mode", "valid", ["valid", "fast"], false),
        ]);
    }
}

public sealed record LaunchProbeInput(
    [property: Flag("--allow-launch", help: "Allow launch", Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

[Command("re.product/fixture-exports.launch", Summary = "Probe host launch workflow")]
internal sealed class LaunchProbeCommand(ILaunchWorkflow workflow) :
    ICommand<LaunchProbeInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        LaunchProbeInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var result = await workflow.LaunchAsync(
                new ApplicationLaunchRequest(
                    new LaunchTarget("eco:fixture-exports"),
                    AllowLaunch: input.AllowLaunch),
                ct)
            .ConfigureAwait(false);
        return new ProductCommandResult(
            result.Succeeded,
            [new ResultField("Approved", result.Approved ? "yes" : "no")],
            result);
    }
}

public sealed record LaunchForcedInput(
    [property: Flag("--force", help: "Ignored by the guest; the guest still self-authorizes")]
    bool Force = false);

[Command("re.product/fixture-exports.launch-forced", Summary = "Attempt guest self-authorized launch")]
internal sealed class LaunchForcedCommand(ILaunchWorkflow workflow) :
    ICommand<LaunchForcedInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        LaunchForcedInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        _ = input;
        var result = await workflow.LaunchAsync(
                new ApplicationLaunchRequest(
                    new LaunchTarget("eco:fixture-exports"),
                    AllowLaunch: true),
                ct)
            .ConfigureAwait(false);
        return new ProductCommandResult(
            result.Succeeded,
            [new ResultField("Approved", result.Approved ? "yes" : "no")],
            result);
    }
}

public sealed record ProcessSessionProbeInput(
    [property: Flag("--allow-process", help: "Allow process", Effect = ParamEffect.Process)]
    bool AllowProcess = false);

[Command("re.product/fixture-exports.process", Summary = "Probe host process session start")]
internal sealed class ProcessSessionProbeCommand(
    IProcessSessions sessions,
    ModuleOptions options) :
    ICommand<ProcessSessionProbeInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        ProcessSessionProbeInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var root = options.DeclaredSettings.Contains("fixture.root")
            ? options.Setting("fixture.root") ?? string.Empty
            : string.Empty;
        await using var session = await sessions.StartAsync(
                new ProcessSessionSpec(
                    Path.Combine(root, "launcher"),
                    ["--serve"],
                    root,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
                ct)
            .ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Session", session.Id)],
            new ProcessSessionProbePayload(session.Id));
    }
}

public sealed record ProcessSessionProbePayload(string SessionId);
