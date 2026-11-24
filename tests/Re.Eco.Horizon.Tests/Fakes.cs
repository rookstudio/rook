using Re.Abi;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Horizon.Tests;

internal sealed class VocabularyPlugin : IPlugin
{
    public static readonly PluginId Id = new("re.vocab");

    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FakeLauncher : IHorizonLauncher
{
    public string Executable => "/fake/horizon-launcher";

    public List<HorizonInstance> Instances { get; } =
    [
        new(
            "horizon",
            "Horizon",
            "default",
            "/tmp/horizon",
            null,
            null,
            true,
            null,
            null,
            null,
            0,
            null),
        new(
            "demo",
            "Demo",
            "own",
            "/tmp/horizon/instances/demo",
            "#3fa7d6",
            "friends",
            false,
            "v2026.11.01",
            "Nightly 2026-11-01",
            null,
            3725,
            1_760_000_000_000),
    ];

    public HorizonVersions Versions { get; } = new(
        [new HorizonVersion("v2026.11.01", null, null, true, true, false)],
        "v2026.11.01");

    public HorizonAccounts Accounts { get; } = new(
        [new HorizonAccount("Alex", "uuid-alex", true, "ready", null)],
        true,
        true);

    public List<HorizonMod> Mods { get; } =
    [
        new("Zoom", "1.2.0", "Horizon", "zoom", "zoom.hmod", "sha256:abc", "mod"),
    ];

    public Task<HorizonStatus> StatusAsync(CancellationToken ct) =>
        Task.FromResult(new HorizonStatus(Executable, "horizon-launcher test", Instances, Versions, Accounts));

    public Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<HorizonInstance>>(Instances);

    public Task<HorizonVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
        Task.FromResult(Versions);

    public Task<HorizonAccounts> AccountsAsync(CancellationToken ct) =>
        Task.FromResult(Accounts);

    public Task<IReadOnlyList<HorizonMod>> ModsAsync(string instanceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<HorizonMod>>(Mods);
}

internal sealed class RecordingStarter : IProcessStarter
{
    public ProcessSpec? Spec { get; private set; }

    public ProcessOutcome Outcome { get; init; } = new(
        Started: true,
        Successful: true,
        ExitCode: 0,
        StandardOutput: null,
        StandardError: null,
        Error: null,
        Duration: TimeSpan.Zero);

    public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
    {
        Spec = spec;
        return Task.FromResult(Outcome);
    }
}
